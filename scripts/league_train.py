"""Cross-fighter league & adversarial exploiter training scheduler (#16, #17, #19).

Builds Prioritized Fictitious Self-Play (PFSP) training schedules that mix each
fighter's own snapshots with the other 7 roster fighters and 3 adversarial
exploiter policies (LungeSpammer, AnkleDiver, EdgeCamper), while assigning
archetype-differentiated reaction cadences (`decision_period` / `obs_delay_max`)
and next-gen feature flags (`-posumoNextGenAll`).
"""

from __future__ import annotations

import argparse
import json
import sys
from dataclasses import asdict, dataclass
from pathlib import Path

try:
    from scripts.prioritized_selfplay import FighterStanding, compute_selfplay_weights
except ImportError:
    from prioritized_selfplay import FighterStanding, compute_selfplay_weights

REPO_ROOT = Path(__file__).resolve().parent.parent

EXPLOITERS: tuple[dict[str, object], ...] = (
    {
        "name": "Exploiter_LungeSpammer",
        "config": "Training/configs/nextgen/Exploiter_LungeSpammer.yaml",
        "role": "Relentless tachiai & cooldown lunge pressure",
        "decision_period": 2,
    },
    {
        "name": "Exploiter_AnkleDiver",
        "config": "Training/configs/nextgen/Exploiter_AnkleDiver.yaml",
        "role": "Ultra-low center-of-gravity underhook diver",
        "decision_period": 3,
    },
    {
        "name": "Exploiter_EdgeCamper",
        "config": "Training/configs/nextgen/Exploiter_EdgeCamper.yaml",
        "role": "Tawara rim-bracing reversal specialist",
        "decision_period": 3,
    },
)

FIGHTER_PROFILES: dict[str, dict[str, object]] = {
    "Matt": {"style": "All-rounder", "kimarite": "OSHIDASHI", "decision_period": 3, "obs_delay_max": 1},
    "Grandma": {"style": "Patient Pull-Down", "kimarite": "HATAKIKOMI", "decision_period": 3, "obs_delay_max": 1},
    "Nick": {"style": "Mobile Explorer", "kimarite": "TSUKIDASHI", "decision_period": 2, "obs_delay_max": 0},
    "Kim": {"style": "Rooted Anchor", "kimarite": "YORIKIRI", "decision_period": 4, "obs_delay_max": 2},
    "Porto": {"style": "Home-Mat Champion", "kimarite": "YORIKIRI", "decision_period": 3, "obs_delay_max": 1},
    "Josh": {"style": "Opportunist", "kimarite": "HIKIOTOSHI", "decision_period": 2, "obs_delay_max": 1},
    "Sokol": {"style": "Scrambler", "kimarite": "TSUKITAOSHI", "decision_period": 2, "obs_delay_max": 0},
    "Dupee": {"style": "Bulldozer", "kimarite": "OSHIDASHI", "decision_period": 3, "obs_delay_max": 1},
}


@dataclass(frozen=True)
class LeagueBoutPlan:
    focal: str
    config_path: str
    env_args: list[str]
    decision_period: int
    obs_delay_max: int
    signature_kimarite: str
    opponent_mix: list[dict[str, object]]


def build_league_plan(
    standings: list[FighterStanding],
    focal_fighter: str,
    *,
    self_play_share: float = 0.35,
    exploiter_share: float = 0.20,
    next_gen_flags: bool = True,
) -> LeagueBoutPlan:
    """Computes a normalized PFSP opponent mixture for one fighter."""
    if not (0.0 <= self_play_share <= 1.0 and 0.0 <= exploiter_share <= 1.0):
        raise ValueError("self_play_share and exploiter_share must be in [0, 1]")
    if self_play_share + exploiter_share > 1.0:
        raise ValueError("self_play_share + exploiter_share cannot exceed 1.0")

    roster_share = max(0.0, 1.0 - self_play_share - exploiter_share)
    roster_weights = compute_selfplay_weights(standings, focal_fighter)

    mix: list[dict[str, object]] = [
        {"opponent": f"{focal_fighter}_self", "kind": "self_play", "weight": round(self_play_share, 4)}
    ]
    for opp_id, w in roster_weights:
        mix.append({"opponent": opp_id, "kind": "roster", "weight": round(w * roster_share, 4)})

    per_exploiter = exploiter_share / len(EXPLOITERS) if EXPLOITERS else 0.0
    for exp in EXPLOITERS:
        mix.append({"opponent": str(exp["name"]), "kind": "exploiter", "weight": round(per_exploiter, 4)})

    profile = FIGHTER_PROFILES.get(
        focal_fighter,
        {"style": "Balanced", "kimarite": "OSHIDASHI", "decision_period": 3, "obs_delay_max": 1},
    )
    env_args = ["-posumoFighter", focal_fighter]
    if next_gen_flags:
        env_args.append("-posumoNextGenAll")

    return LeagueBoutPlan(
        focal=focal_fighter,
        config_path=f"Training/configs/nextgen/{focal_fighter}NextGen.yaml",
        env_args=env_args,
        decision_period=int(profile["decision_period"]),
        obs_delay_max=int(profile["obs_delay_max"]),
        signature_kimarite=str(profile["kimarite"]),
        opponent_mix=mix,
    )


def format_launch_command(plan: LeagueBoutPlan, run_id: str, env_path: str = "Builds/UnifiedEnv/PoSumoEnv.exe") -> str:
    env_arg_str = " ".join(plan.env_args)
    return (
        f"mlagents-learn {plan.config_path} --run-id={run_id} "
        f"--env={env_path} --env-args {env_arg_str} --num-envs=2"
    )


def default_standings() -> list[FighterStanding]:
    names = list(FIGHTER_PROFILES.keys())
    return [FighterStanding(name, 1000.0 + idx * 12.0, idx + 1, max(1, 8 - idx)) for idx, name in enumerate(names)]


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="PFSP cross-fighter league & exploiter training planner.")
    parser.add_argument("--focal", default="all", help="Fighter name or 'all'.")
    parser.add_argument("--self-play-share", type=float, default=0.35)
    parser.add_argument("--exploiter-share", type=float, default=0.20)
    parser.add_argument("--no-nextgen-flags", action="store_true", help="Omit -posumoNextGenAll for 53/55-obs runs.")
    parser.add_argument("--json", action="store_true")
    args = parser.parse_args(argv)

    standings = default_standings()
    targets = list(FIGHTER_PROFILES.keys()) if args.focal.lower() == "all" else [args.focal]
    plans = [
        build_league_plan(
            standings,
            name,
            self_play_share=args.self_play_share,
            exploiter_share=args.exploiter_share,
            next_gen_flags=not args.no_nextgen_flags,
        )
        for name in targets
    ]

    if args.json:
        print(
            json.dumps(
                {
                    "exploiters": list(EXPLOITERS),
                    "plans": [asdict(p) for p in plans],
                },
                indent=2,
            )
        )
    else:
        for p in plans:
            print(f"=== {p.focal} ({p.signature_kimarite}, dp={p.decision_period}, delay={p.obs_delay_max}) ===")
            print("  " + format_launch_command(p, f"{p.focal.lower()}_nextgen01"))
            top = sorted(p.opponent_mix, key=lambda r: -float(r["weight"]))[:5]
            for row in top:
                print(f"    {row['kind']:<10s} {row['opponent']:<24s} {float(row['weight']):.3f}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
