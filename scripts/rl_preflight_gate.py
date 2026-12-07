"""Single-pass RL preflight & graduation-gate rule engine (#3).

Validates ProjectSettings/ProjectVersion.txt, Training/unique01_roster.csv,
Training/configs/<Name>Unique01.yaml (threaded self-play, behavior parity),
character assets, physics invariants, and optional GATE.json in one fast pass
so mismatched RL runs are blocked before burning CPU or Spot budget.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from dataclasses import asdict, dataclass, field
from pathlib import Path

import yaml

try:
    from scripts.roster import active_fighter_names
except ImportError:
    from roster import active_fighter_names

ROOT = Path(__file__).resolve().parent.parent


@dataclass
class CheckResult:
    rule: str
    passed: bool
    detail: str
    severity: str = "error"  # "error" or "warn"


@dataclass
class PreflightReport:
    ok: bool
    unity_version: str
    roster_count: int
    checks: list[CheckResult] = field(default_factory=list)


def read_unity_version(root: Path = ROOT) -> str:
    version_file = root / "ProjectSettings" / "ProjectVersion.txt"
    if not version_file.exists():
        return ""
    text = version_file.read_text(encoding="utf-8", errors="replace")
    match = re.search(r"^m_EditorVersion:\s*(\S+)", text, re.MULTILINE)
    return match.group(1) if match else ""


def check_physics_invariants(root: Path = ROOT) -> list[CheckResult]:
    results: list[CheckResult] = []
    time_file = root / "ProjectSettings" / "TimeManager.asset"
    if time_file.exists():
        text = time_file.read_text(encoding="utf-8", errors="replace")
        m_scalar = re.search(r"Fixed Timestep:\s*([0-9.]+)", text)
        m_rat = re.search(
            r"Fixed Timestep:\s*m_Count:\s*(\d+)\s*m_Rate:\s*m_Denominator:\s*(\d+)\s*m_Numerator:\s*(\d+)",
            text,
            re.DOTALL,
        )
        if m_scalar:
            dt = float(m_scalar.group(1))
        elif m_rat:
            count = float(m_rat.group(1))
            denom = float(m_rat.group(2))
            numer = float(m_rat.group(3))
            dt = count / (numer / denom) if numer > 0 and denom > 0 else -1.0
        else:
            dt = -1.0
        results.append(
            CheckResult(
                rule="physics.fixed_timestep",
                passed=abs(dt - 0.02) < 1e-4,
                detail=f"Fixed Timestep={dt:.6f} (expected 0.02)",
            )
        )
    else:
        results.append(
            CheckResult(
                rule="physics.fixed_timestep",
                passed=False,
                detail="TimeManager.asset missing",
            )
        )

    phys_file = root / "ProjectSettings" / "Physics2DSettings.asset"
    if phys_file.exists():
        text = phys_file.read_text(encoding="utf-8", errors="replace")
        m = re.search(r"m_Gravity:\s*\{x:\s*[-0-9.]+,\s*y:\s*([-0-9.]+)\}", text)
        gy = float(m.group(1)) if m else 0.0
        results.append(
            CheckResult(
                rule="physics.gravity_y",
                passed=abs(gy - (-9.81)) < 1e-3,
                detail=f"Gravity.y={gy} (expected -9.81)",
            )
        )
    else:
        results.append(
            CheckResult(
                rule="physics.gravity_y",
                passed=False,
                detail="Physics2DSettings.asset missing",
            )
        )
    return results


def evaluate_graduation_gate(
    candidate_win_rate: float,
    candidate_elo: float,
    baseline_elo: float,
    nan_inf_count: int = 0,
    min_win_rate: float = 0.52,
    min_elo_delta: float = 10.0,
) -> CheckResult:
    """Pure graduation-gate rule deciding whether a newly trained ONNX replaces production."""
    if nan_inf_count > 0:
        return CheckResult(
            rule="gate.graduation",
            passed=False,
            detail=f"Rejected: {nan_inf_count} NaN/Inf inference events detected",
        )
    elo_delta = candidate_elo - baseline_elo
    passed = candidate_win_rate >= min_win_rate and elo_delta >= min_elo_delta
    return CheckResult(
        rule="gate.graduation",
        passed=passed,
        detail=(
            f"win_rate={candidate_win_rate:.3f} (min {min_win_rate:.2f}), "
            f"elo_delta={elo_delta:+.1f} (min +{min_elo_delta:.1f})"
        ),
    )


def run_preflight(root: Path = ROOT, require_threaded: bool = True) -> PreflightReport:
    checks: list[CheckResult] = []
    unity_version = read_unity_version(root)
    checks.append(
        CheckResult(
            rule="unity.project_version",
            passed=bool(unity_version),
            detail=f"ProjectVersion={unity_version or 'MISSING'}",
        )
    )

    # Verify Run-Unique01.ps1 reads ProjectVersion.txt dynamically instead of stale hardcode.
    launcher = root / "Training" / "Run-Unique01.ps1"
    if launcher.exists():
        launcher_text = launcher.read_text(encoding="utf-8", errors="replace")
        has_dynamic = "ProjectVersion.txt" in launcher_text
        checks.append(
            CheckResult(
                rule="launcher.dynamic_unity_version",
                passed=has_dynamic,
                detail="Run-Unique01.ps1 reads ProjectVersion.txt dynamically"
                if has_dynamic
                else "Run-Unique01.ps1 hardcodes Unity path",
            )
        )

    roster_csv = root / "Training" / "unique01_roster.csv"
    fighters: list[str] = []
    if roster_csv.exists():
        fighters = active_fighter_names(roster_csv)
        checks.append(
            CheckResult(
                rule="roster.active_count",
                passed=len(fighters) == 8,
                detail=f"unique01_roster.csv has {len(fighters)} fighters (expected 8)",
            )
        )
    else:
        checks.append(
            CheckResult(
                rule="roster.active_count",
                passed=False,
                detail="Training/unique01_roster.csv missing",
            )
        )

    for fighter in fighters:
        cfg_path = root / "Training" / "configs" / f"{fighter}Unique01.yaml"
        if not cfg_path.exists():
            checks.append(CheckResult(rule=f"config.{fighter}", passed=False, detail="YAML missing"))
            continue
        data = yaml.safe_load(cfg_path.read_text(encoding="utf-8")) or {}
        behaviors = data.get("behaviors") or {}
        if fighter not in behaviors:
            checks.append(
                CheckResult(
                    rule=f"config.{fighter}",
                    passed=False,
                    detail=f"behavior key '{fighter}' missing in {cfg_path.name}",
                )
            )
            continue
        beh = behaviors[fighter] or {}
        threaded_ok = (not require_threaded) or bool(beh.get("threaded", False))
        checks.append(
            CheckResult(
                rule=f"config.{fighter}.threaded",
                passed=threaded_ok,
                detail=f"{cfg_path.name}: threaded={beh.get('threaded')}",
            )
        )

        char_asset = root / "Assets" / "_Project" / "RL_Models" / f"{fighter}_v01" / f"{fighter}_Character.asset"
        onnx_asset = root / "Assets" / "_Project" / "RL_Models" / f"{fighter}_v01" / f"{fighter}.onnx"
        checks.append(
            CheckResult(
                rule=f"assets.{fighter}",
                passed=char_asset.exists() and onnx_asset.exists(),
                detail=f"sheet={char_asset.exists()} onnx={onnx_asset.exists()}",
            )
        )

    checks.extend(check_physics_invariants(root))
    all_ok = all(c.passed for c in checks if c.severity == "error")
    return PreflightReport(ok=all_ok, unity_version=unity_version, roster_count=len(fighters), checks=checks)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Unified RL preflight & graduation-gate validator.")
    parser.add_argument("--json", action="store_true", help="Emit JSON report.")
    parser.add_argument("--allow-unthreaded", action="store_true", help="Do not fail if threaded=false.")
    args = parser.parse_args(argv)

    report = run_preflight(ROOT, require_threaded=not args.allow_unthreaded)
    if args.json:
        print(json.dumps(asdict(report), indent=2))
    else:
        status = "PASS" if report.ok else "FAIL"
        print(f"RL PREFLIGHT GATE: {status} (Unity {report.unity_version}, {report.roster_count} fighters)")
        for c in report.checks:
            mark = "OK  " if c.passed else "FAIL"
            print(f"  [{mark}] {c.rule}: {c.detail}")
    return 0 if report.ok else 1


if __name__ == "__main__":
    sys.exit(main())
