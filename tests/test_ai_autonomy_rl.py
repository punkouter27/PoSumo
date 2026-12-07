"""Unit tests for the 20 AI, Autonomy, and RL Systems Python tooling."""

from __future__ import annotations

import struct
from pathlib import Path

from scripts import (
    azure_spot_train,
    generate_match_recaps,
    optimize_onnx_policy,
    prioritized_selfplay,
    read_binary_action_log,
    rl_preflight_gate,
)

ROOT = Path(__file__).resolve().parent.parent


def test_rl_preflight_gate_passes_on_active_8_fighter_repo():
    report = rl_preflight_gate.run_preflight(ROOT, require_threaded=True)
    assert report.ok, [c for c in report.checks if not c.passed]
    assert report.roster_count == 8
    assert report.unity_version.startswith("6000.6.")

    good_gate = rl_preflight_gate.evaluate_graduation_gate(0.58, 1235.0, 1200.0, nan_inf_count=0)
    assert good_gate.passed
    bad_nan = rl_preflight_gate.evaluate_graduation_gate(0.75, 1300.0, 1200.0, nan_inf_count=1)
    assert not bad_nan.passed


def test_prioritized_selfplay_weights_and_swiss_round():
    standings = [
        prioritized_selfplay.FighterStanding(name, 1200.0 + i * 20.0, i, 7 - i)
        for i, name in enumerate(prioritized_selfplay.DEFAULT_ROSTER)
    ]
    weights = prioritized_selfplay.compute_selfplay_weights(standings, "Matt")
    assert len(weights) == 7
    assert abs(sum(w for _, w in weights) - 1.0) < 1e-6

    r1 = prioritized_selfplay.plan_swiss_round(standings)
    assert len(r1) == 4
    played = {prioritized_selfplay.canonical_pair(str(b["fighter_a"]), str(b["fighter_b"])) for b in r1}
    r2 = prioritized_selfplay.plan_swiss_round(standings, played)
    assert len(r2) == 4
    for bout in r2:
        assert not bout["rematch"]


def test_optimize_onnx_policy_counts_and_distills():
    teacher = optimize_onnx_policy.count_mlp_params(53, 512, 3, 14)
    student = optimize_onnx_policy.count_mlp_params(53, 192, 2, 14)
    assert student < teacher * 0.15

    matt_onnx = ROOT / "Assets" / "_Project" / "RL_Models" / "Matt_v01" / "Matt.onnx"
    rep = optimize_onnx_policy.audit_policy_file(matt_onnx)
    assert rep.current_bytes > 0
    assert rep.estimated_savings_pct > 75.0

    student_yaml = optimize_onnx_policy.build_distilled_student_yaml(
        ROOT / "Training" / "configs" / "MattUnique01.yaml"
    )
    net = student_yaml["behaviors"]["Matt"]["network_settings"]
    assert net["hidden_units"] == 192
    assert net["num_layers"] == 2
    assert student_yaml["behaviors"]["Matt"]["threaded"] is True


def test_read_binary_action_log_roundtrip(tmp_path: Path):
    posb = tmp_path / "sample.posb"
    header = read_binary_action_log.HEADER_STRUCT.pack(read_binary_action_log.MAGIC_POSB, 1, 32)
    r0 = read_binary_action_log.RECORD_STRUCT.pack(3, 0.06, -0.4, 1.5, 0.9, 2.5, 1.2, 300, 0)
    r1 = read_binary_action_log.RECORD_STRUCT.pack(3, 0.06, 0.8, -1.1, 0.85, 2.1, 1.2, -220, 1)
    posb.write_bytes(header + r0 + r1)

    rows = read_binary_action_log.read_posb_file(posb)
    assert len(rows) == 2
    assert rows[0].fighter_slot == 0
    assert rows[1].fighter_slot == 1

    summary = read_binary_action_log.summarize_records(rows)
    assert summary["total_records"] == 2
    assert "0" in summary["slots"]
    assert "1" in summary["slots"]

    # Corrupt magic must fail cleanly
    bad = tmp_path / "bad.posb"
    bad.write_bytes(struct.pack("<IHH", 0xDEADBEEF, 1, 32))
    try:
        read_binary_action_log.read_posb_file(bad)
        raise AssertionError("Expected ValueError for invalid magic")
    except ValueError:
        pass


def test_azure_spot_train_prefers_local_then_azure_spot_with_budget_cap():
    local_plan = azure_spot_train.plan_training_burst("Matt", "matt_local", target_steps=500_000)
    assert local_plan.execution_target == "local"
    assert local_plan.estimated_cost_usd == 0.0

    azure_plan = azure_spot_train.plan_training_burst("Matt", "matt_burst", target_steps=5_000_000, provider="azure")
    assert azure_plan.execution_target == "azure"
    assert azure_plan.within_budget
    spec = azure_spot_train.build_spot_job_spec(azure_plan, "Training/configs/MattUnique01.yaml")
    assert spec["resources"]["properties"]["compute_tier"] == "low_priority"

    google_plan = azure_spot_train.plan_training_burst("Matt", "matt_gcp", target_steps=5_000_000, provider="google")
    assert google_plan.execution_target == "google"
    g_spec = azure_spot_train.build_spot_job_spec(google_plan, "Training/configs/MattUnique01.yaml")
    assert g_spec["jobSpec"]["scheduling"]["strategy"] == "SPOT"


def test_generate_match_recaps_caches_locally_at_zero_runtime_cost(tmp_path: Path):
    cache_file = tmp_path / "recaps.json"
    roster_csv = ROOT / "Training" / "unique01_roster.csv"

    first = generate_match_recaps.generate_cached_recaps(roster_csv, cache_file, provider_preference="local")
    assert len(first["fighters"]) == 8
    assert first["runtime_api_cost_usd"] == 0.0
    assert first["cache_hits"] == 0

    second = generate_match_recaps.generate_cached_recaps(roster_csv, cache_file, provider_preference="local")
    assert second["cache_hits"] == 8
