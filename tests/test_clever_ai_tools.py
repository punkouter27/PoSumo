"""Focused tests for next-gen league scheduler, offline lookahead harvester, and YAMLs."""

from __future__ import annotations

import pathlib
import re
import struct

import pytest

from scripts.league_train import (
    EXPLOITERS,
    FIGHTER_PROFILES,
    build_league_plan,
    default_standings,
    format_launch_command,
)
from scripts.offline_lookahead_distill import build_distillation_manifest, harvest_best_windows
from scripts.read_binary_action_log import HEADER_STRUCT, MAGIC_POSB, RECORD_STRUCT, BinaryActionRecord

yaml = pytest.importorskip("yaml")

ROOT = pathlib.Path(__file__).resolve().parents[1]
NEXTGEN_DIR = ROOT / "Training" / "configs" / "nextgen"


def _write_posb(path: pathlib.Path, records: list[BinaryActionRecord]) -> None:
    chunks = [HEADER_STRUCT.pack(MAGIC_POSB, 1, RECORD_STRUCT.size)]
    for r in records:
        chunks.append(
            RECORD_STRUCT.pack(
                r.step,
                r.time_sec,
                r.pos_x,
                r.vel_x,
                r.stamina,
                r.rim_margin,
                r.opp_dist,
                r.lunge_q,
                r.flags,
            )
        )
    path.write_bytes(b"".join(chunks))


def test_league_plan_normalizes_and_includes_roster_and_exploiters():
    standings = default_standings()
    plan = build_league_plan(standings, "Grandma", self_play_share=0.35, exploiter_share=0.20)
    assert plan.focal == "Grandma"
    assert "-posumoNextGenAll" in plan.env_args
    assert plan.signature_kimarite == "HATAKIKOMI"
    total = sum(float(row["weight"]) for row in plan.opponent_mix)
    assert pytest.approx(total, abs=0.005) == 1.0
    kinds = {row["kind"] for row in plan.opponent_mix}
    assert kinds == {"self_play", "roster", "exploiter"}
    cmd = format_launch_command(plan, "grandma_ng01")
    assert "GrandmaNextGen.yaml" in cmd
    assert "-posumoNextGenAll" in cmd


def test_offline_lookahead_distill_ranks_edge_escape_highest(tmp_path: pathlib.Path):
    records: list[BinaryActionRecord] = []
    # Slot 0: starts near rim and escapes inward (should rank highest).
    for i in range(30):
        records.append(
            BinaryActionRecord(
                step=i,
                time_sec=i * 0.02,
                pos_x=-1.8 + i * 0.03,
                vel_x=1.5,
                stamina=0.8,
                rim_margin=0.4 + i * 0.04,
                opp_dist=0.9,
                lunge_q=0,
                flags=0,
            )
        )
    # Slot 1: drifts out toward rim.
    for i in range(30):
        records.append(
            BinaryActionRecord(
                step=i,
                time_sec=i * 0.02,
                pos_x=1.2 + i * 0.03,
                vel_x=1.5,
                stamina=0.6,
                rim_margin=1.2 - i * 0.03,
                opp_dist=0.9,
                lunge_q=0,
                flags=1,
            )
        )

    posb = tmp_path / "sample.posb"
    _write_posb(posb, records)
    best = harvest_best_windows(records, horizon=15, stride=5, top_k=5)
    assert best
    assert best[0].slot == 0
    assert best[0].tag == "edge_escape_reversal"
    manifest = build_distillation_manifest(records, "sample.posb", horizon=15, stride=5, top_k=5)
    assert manifest["selected_windows"] == 5
    assert manifest["tag_counts"]["edge_escape_reversal"] >= 1


def test_nextgen_and_exploiter_configs_match_csharp_parameters():
    expected_files = {f"{name}NextGen.yaml" for name in FIGHTER_PROFILES} | {
        pathlib.Path(str(e["config"])).name for e in EXPLOITERS
    }
    actual_files = {p.name for p in NEXTGEN_DIR.glob("*.yaml")}
    assert expected_files.issubset(actual_files)

    agent_src = (ROOT / "Assets" / "_Project" / "Agents" / "Agent" / "Agent_Biped.cs").read_text(encoding="utf-8")
    ref_src = (ROOT / "Assets" / "_Project" / "Core" / "Systems" / "Match" / "Systems_SumoMatchManager.cs").read_text(
        encoding="utf-8"
    )
    known_params = set(re.findall(r'GetWithDefault\("([a-z0-9_]+)"', agent_src + ref_src))

    for fname in sorted(expected_files):
        data = yaml.safe_load((NEXTGEN_DIR / fname).read_text(encoding="utf-8"))
        behavior = next(iter(data["behaviors"].values()))
        assert behavior["hyperparameters"]["learning_rate_schedule"] == "linear"
        assert "memory" in behavior["network_settings"]
        assert "curiosity" in behavior["reward_signals"]
        params = data["environment_parameters"]
        unknown = set(params.keys()) - known_params
        assert not unknown, f"{fname} specifies unknown env params: {sorted(unknown)}"
