"""Local-first + Azure ML Spot (preferred) / Google Vertex AI Spot burst orchestrator (#19).

Enforces a strict cost-control policy:
  1. Local-first: runs under `local_budget_hours` stay on the local workstation ($0 cloud cost).
  2. Azure ML Low-Priority/Spot CPU (`Standard_F16s_v2`) + Azure Blob Storage checkpoint sync
     is the PREFERRED burst backend (~80% Spot savings vs on-demand).
  3. Google Cloud Vertex AI Spot (`c2-standard-16`) is the ONLY secondary fallback.
  4. Hard budget cap (`max_budget_usd`) and wall-clock kill timer (`max_minutes`) are baked
     into every generated job manifest.
"""

from __future__ import annotations

import argparse
import json
import sys
from dataclasses import asdict, dataclass
from pathlib import Path

import yaml

PROVIDER_PROFILES = {
    "azure": {
        "name": "Azure ML Low-Priority Spot CPU",
        "vm_size": "Standard_F16s_v2",
        "spot_hourly_usd": 0.14,
        "checkpoint_uri_template": "azureml://datastores/posumo_checkpoints/paths/{run_id}/",
    },
    "google": {
        "name": "Google Vertex AI Spot CPU",
        "vm_size": "c2-standard-16",
        "spot_hourly_usd": 0.17,
        "checkpoint_uri_template": "gs://posumo-checkpoints/{run_id}/",
    },
}


@dataclass(frozen=True)
class BurstPlan:
    fighter: str
    run_id: str
    execution_target: str  # "local" | "azure" | "google"
    provider_label: str
    vm_size: str
    estimated_hours: float
    estimated_cost_usd: float
    max_budget_usd: float
    max_minutes: int
    checkpoint_uri: str
    within_budget: bool


def plan_training_burst(
    fighter: str,
    run_id: str,
    target_steps: int,
    steps_per_hour_local: int = 600_000,
    steps_per_hour_spot: int = 1_500_000,
    local_budget_hours: float = 2.0,
    max_budget_usd: float = 1.50,
    provider: str = "azure",
) -> BurstPlan:
    """Decides local vs Spot cloud burst and enforces hard dollar/time caps."""
    if provider not in PROVIDER_PROFILES:
        raise ValueError(f"Unsupported provider '{provider}'. Only 'azure' (preferred) and 'google' are allowed.")

    local_hours = target_steps / max(1, steps_per_hour_local)
    if local_hours <= local_budget_hours:
        return BurstPlan(
            fighter=fighter,
            run_id=run_id,
            execution_target="local",
            provider_label="Local Workstation (Free)",
            vm_size="local-cpu",
            estimated_hours=round(local_hours, 2),
            estimated_cost_usd=0.0,
            max_budget_usd=max_budget_usd,
            max_minutes=max(5, int(round(local_hours * 60))),
            checkpoint_uri=f"Training/results/{run_id}/",
            within_budget=True,
        )

    prof = PROVIDER_PROFILES[provider]
    spot_hours = target_steps / max(1, steps_per_hour_spot)
    est_cost = round(spot_hours * float(prof["spot_hourly_usd"]), 3)
    max_affordable_minutes = max(10, int((max_budget_usd / float(prof["spot_hourly_usd"])) * 60))
    planned_minutes = min(max_affordable_minutes, max(15, int(round(spot_hours * 60))))

    return BurstPlan(
        fighter=fighter,
        run_id=run_id,
        execution_target=provider,
        provider_label=str(prof["name"]),
        vm_size=str(prof["vm_size"]),
        estimated_hours=round(spot_hours, 2),
        estimated_cost_usd=est_cost,
        max_budget_usd=max_budget_usd,
        max_minutes=planned_minutes,
        checkpoint_uri=str(prof["checkpoint_uri_template"]).format(run_id=run_id),
        within_budget=est_cost <= max_budget_usd,
    )


def build_spot_job_spec(plan: BurstPlan, config_path: str) -> dict:
    """Builds an Azure ML CLI v2 command job YAML (preferred) or Vertex AI CustomJob spec."""
    cmd = (
        f"mlagents-learn {config_path} --run-id={plan.run_id} "
        f"--env=Builds/PoSumoTrainEnv-linux/PoSumoTrainEnv.x86_64 "
        f"--num-envs=8 --no-graphics --env-args -posumoFighter {plan.fighter}"
    )
    if plan.execution_target == "google":
        return {
            "displayName": f"posumo-{plan.run_id}",
            "jobSpec": {
                "scheduling": {
                    "strategy": "SPOT",
                    "timeout": f"{plan.max_minutes * 60}s",
                },
                "workerPoolSpecs": [
                    {
                        "machineSpec": {"machineType": plan.vm_size},
                        "replicaCount": 1,
                        "containerSpec": {
                            "imageUri": "gcr.io/posumo/mlagents-runner:4.1.0",
                            "command": ["bash", "-lc", cmd],
                        },
                    }
                ],
                "baseOutputDirectory": {"outputUriPrefix": plan.checkpoint_uri},
            },
        }

    # Preferred default: Azure ML v2 LowPriority/Spot command job
    return {
        "$schema": "https://azuremlschemas.azureedge.net/latest/commandJob.schema.json",
        "type": "command",
        "display_name": f"posumo-{plan.run_id}",
        "experiment_name": "posumo-rl-spot",
        "compute": "azureml:posumo-spot-f16",
        "resources": {
            "instance_count": 1,
            "instance_type": plan.vm_size,
            "properties": {"compute_tier": "low_priority"},
        },
        "limits": {"timeout": plan.max_minutes * 60},
        "outputs": {"checkpoints": {"type": "uri_folder", "path": plan.checkpoint_uri}},
        "command": cmd,
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Local-first + Azure ML Spot (preferred) / Vertex AI Spot planner.")
    parser.add_argument("--fighter", default="Matt")
    parser.add_argument("--run-id", default="matt_spot01")
    parser.add_argument("--steps", type=int, default=5_000_000)
    parser.add_argument("--provider", choices=["azure", "google"], default="azure")
    parser.add_argument("--max-budget-usd", type=float, default=1.50)
    parser.add_argument("--emit-yaml", default="", help="Optional path to write the cloud job YAML.")
    parser.add_argument("--json", action="store_true")
    args = parser.parse_args(argv)

    plan = plan_training_burst(
        fighter=args.fighter,
        run_id=args.run_id,
        target_steps=args.steps,
        max_budget_usd=args.max_budget_usd,
        provider=args.provider,
    )
    if args.emit_yaml:
        spec = build_spot_job_spec(plan, f"Training/configs/{args.fighter}Unique01.yaml")
        out = Path(args.emit_yaml)
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(yaml.safe_dump(spec, sort_keys=False), encoding="utf-8")

    if args.json:
        print(json.dumps(asdict(plan), indent=2))
    else:
        print(
            f"BURST PLAN [{plan.execution_target.upper()}]: {plan.fighter} ({plan.run_id}) -> "
            f"{plan.provider_label} ({plan.vm_size}), est={plan.estimated_hours}h / "
            f"${plan.estimated_cost_usd:.3f} (cap ${plan.max_budget_usd:.2f}, max {plan.max_minutes} min)"
        )
    return 0


if __name__ == "__main__":
    sys.exit(main())
