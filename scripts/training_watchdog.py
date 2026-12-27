#!/usr/bin/env python3
"""Training watchdog & Population-Based Training (PBT) perturbation advisor (#18).

Evaluates scalar series (reward, episode length, ELO, entropy, NaN counts) and emits
actionable JSON verdicts (HEALTHY, STALLED, NAN_DETECTED, GRADUATION_READY) plus
hyperparameter perturbation hints to prune dead runs early and save compute.
"""

from __future__ import annotations

import argparse
import glob
import json
import math
import os
from pathlib import Path


def evaluate_metrics(
    rewards: list[float],
    steps: list[int],
    elo_values: list[float] | None = None,
    entropy_values: list[float] | None = None,
    nan_count: int = 0,
    target_reward: float = 0.85,
) -> dict:
    """Pure decision engine for early-stop pruning and PBT perturbation suggestions."""
    if nan_count > 0 or any(math.isnan(v) or math.isinf(v) for v in rewards):
        return {
            "verdict": "NAN_DETECTED",
            "reason": f"Found {nan_count} NaN/Inf scalar(s)",
            "pbt_suggestion": {"learning_rate_mult": 0.5, "beta_mult": 1.0, "curiosity_mult": 0.8},
        }

    if not rewards or not steps:
        return {
            "verdict": "HEALTHY",
            "reason": "Waiting for initial TensorBoard scalars",
            "pbt_suggestion": {"learning_rate_mult": 1.0, "beta_mult": 1.0, "curiosity_mult": 1.0},
        }

    last_step = steps[-1]
    recent = rewards[-12:]
    mean_recent = sum(recent) / len(recent)

    # Graduation check: sustained recent reward >= target over >= 10 checkpoints.
    if len(rewards) >= 10 and all(v >= target_reward for v in rewards[-10:]):
        return {
            "verdict": "GRADUATION_READY",
            "reason": f"Sustained reward >= {target_reward:.2f} over last 10 summaries (last={mean_recent:.3f})",
            "pbt_suggestion": {"learning_rate_mult": 0.7, "beta_mult": 0.8, "curiosity_mult": 0.5},
        }

    # Early stall detection past 150k steps.
    if last_step >= 150_000 and len(rewards) >= 16:
        spread = max(recent) - min(recent)
        if spread < 0.015 and mean_recent < 0.05:
            return {
                "verdict": "STALLED",
                "reason": f"Flatlined reward (spread={spread:.4f}, mean={mean_recent:.4f}) past {last_step} steps",
                "pbt_suggestion": {"learning_rate_mult": 1.25, "beta_mult": 1.4, "curiosity_mult": 1.5},
            }

    lr_mult = 1.0
    beta_mult = 1.0
    cur_mult = 1.0
    if entropy_values and len(entropy_values) >= 6:
        if entropy_values[-1] < 0.85:
            beta_mult = 1.35
            cur_mult = 1.25
        elif entropy_values[-1] > 1.45 and last_step > 500_000:
            beta_mult = 0.80
    if elo_values and len(elo_values) >= 8 and (elo_values[-1] - elo_values[-8]) < -25.0:
        lr_mult = 0.80

    return {
        "verdict": "HEALTHY",
        "reason": f"step={last_step}, recent_reward={mean_recent:.3f}",
        "pbt_suggestion": {"learning_rate_mult": lr_mult, "beta_mult": beta_mult, "curiosity_mult": cur_mult},
    }


def scan_run_dir(run_dir: Path) -> dict:
    from tensorboard.backend.event_processing.event_accumulator import EventAccumulator

    evts = sorted(glob.glob(str(run_dir / "**" / "events.out.tfevents.*"), recursive=True))
    if not evts:
        return {"run": run_dir.name, **evaluate_metrics([], [])}

    ea = EventAccumulator(os.path.dirname(evts[0]), size_guidance={"scalars": 0})
    ea.Reload()
    tags = ea.Tags().get("scalars", [])
    nan_count = 0
    for t in tags:
        for s in ea.Scalars(t):
            if math.isnan(s.value) or math.isinf(s.value):
                nan_count += 1

    rew_pts = ea.Scalars("Environment/Cumulative Reward") if "Environment/Cumulative Reward" in tags else []
    elo_pts = ea.Scalars("Self-play/ELO") if "Self-play/ELO" in tags else []
    ent_pts = ea.Scalars("Policy/Entropy") if "Policy/Entropy" in tags else []

    res = evaluate_metrics(
        rewards=[float(p.value) for p in rew_pts],
        steps=[int(p.step) for p in rew_pts],
        elo_values=[float(p.value) for p in elo_pts],
        entropy_values=[float(p.value) for p in ent_pts],
        nan_count=nan_count,
    )
    return {"run": run_dir.name, **res}


def main() -> int:
    parser = argparse.ArgumentParser(description="PoSumo training watchdog & PBT advisor.")
    parser.add_argument("--results-dir", type=Path, default=Path("Training/results"))
    parser.add_argument("--run", action="append", help="Specific run-id(s) to scan")
    parser.add_argument("--suggest-pbt", action="store_true", help="Include PBT suggestion table")
    args = parser.parse_args()

    targets = (
        [args.results_dir / r for r in args.run]
        if args.run
        else sorted(p for p in args.results_dir.iterdir() if p.is_dir())
    )
    report = [scan_run_dir(t) for t in targets]
    print(json.dumps(report, indent=2))
    return 1 if any(r["verdict"] == "NAN_DETECTED" for r in report) else 0


if __name__ == "__main__":
    raise SystemExit(main())
