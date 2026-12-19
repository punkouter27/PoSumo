"""Offline lookahead trajectory harvester & distillation dataset builder (#20).

Parses compact `POSB` binary action logs written by `Systems_BinaryActionLogger`,
scores short lookahead windows around critical tactical moments (edge-pinned
saves, high-momentum lunges, stamina-depleted scrambles, reversals), and exports
a ranked JSON manifest for behavior-cloning warm-starts / policy distillation
with zero runtime inference overhead.
"""

from __future__ import annotations

import argparse
import json
import sys
from dataclasses import asdict, dataclass
from pathlib import Path

try:
    from scripts.read_binary_action_log import BinaryActionRecord, read_posb_file
except ImportError:
    from read_binary_action_log import BinaryActionRecord, read_posb_file


@dataclass(frozen=True)
class CriticalWindow:
    slot: int
    start_step: int
    end_step: int
    tag: str
    score: float
    min_rim_margin: float
    rim_gain: float
    min_stamina: float
    peak_lunge: int
    sample_count: int


def classify_and_score_window(window: list[BinaryActionRecord], slot: int) -> CriticalWindow | None:
    """Evaluates a short lookahead trajectory window using survival & positional delta."""
    if len(window) < 2:
        return None
    first = window[0]
    last = window[-1]
    min_rim = min(r.rim_margin for r in window)
    rim_gain = last.rim_margin - first.rim_margin
    min_stamina = min(r.stamina for r in window)
    peak_lunge = max(abs(r.lunge_q) for r in window)
    peak_speed = max(abs(r.vel_x) for r in window)

    tag = "exchange"
    if min_rim < 0.85 and rim_gain > 0.10:
        tag = "edge_escape_reversal"
    elif min_rim < 0.85:
        tag = "edge_pinned"
    elif peak_lunge > 500 and peak_speed > 2.2:
        tag = "lunge_commitment"
    elif min_stamina < 0.45 and rim_gain >= 0.0:
        tag = "low_stamina_clutch"

    # Reward gaining mat margin, preserving balance/speed efficiency, and surviving tight spots.
    score = (
        rim_gain * 3.0
        + (1.5 if tag == "edge_escape_reversal" else 0.0)
        + (0.8 if tag == "low_stamina_clutch" else 0.0)
        + (min_stamina * 0.5)
        + (0.25 if last.rim_margin > 0.5 else -1.0)
    )

    return CriticalWindow(
        slot=slot,
        start_step=first.step,
        end_step=last.step,
        tag=tag,
        score=round(score, 4),
        min_rim_margin=round(min_rim, 4),
        rim_gain=round(rim_gain, 4),
        min_stamina=round(min_stamina, 4),
        peak_lunge=peak_lunge,
        sample_count=len(window),
    )


def harvest_best_windows(
    records: list[BinaryActionRecord],
    *,
    horizon: int = 25,
    stride: int = 10,
    top_k: int = 16,
) -> list[CriticalWindow]:
    """Extracts the top-K highest-value lookahead windows across both fighter slots."""
    if horizon < 2 or stride < 1 or top_k < 1:
        raise ValueError("horizon must be >= 2, stride >= 1, top_k >= 1")

    scored: list[CriticalWindow] = []
    for slot in (0, 1):
        slot_rows = [r for r in records if r.fighter_slot == slot]
        for start in range(0, max(0, len(slot_rows) - horizon + 1), stride):
            cand = classify_and_score_window(slot_rows[start : start + horizon], slot)
            if cand is not None:
                scored.append(cand)

    scored.sort(key=lambda w: (-w.score, w.slot, w.start_step))
    return scored[:top_k]


def build_distillation_manifest(
    records: list[BinaryActionRecord],
    source_path: str,
    *,
    horizon: int = 25,
    stride: int = 10,
    top_k: int = 16,
) -> dict[str, object]:
    best = harvest_best_windows(records, horizon=horizon, stride=stride, top_k=top_k)
    tag_counts: dict[str, int] = {}
    for w in best:
        tag_counts[w.tag] = tag_counts.get(w.tag, 0) + 1

    return {
        "schema_version": 1,
        "source": source_path,
        "total_records": len(records),
        "horizon_steps": horizon,
        "stride_steps": stride,
        "selected_windows": len(best),
        "tag_counts": tag_counts,
        "windows": [asdict(w) for w in best],
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Harvest top lookahead windows from POSB logs for BC distillation.")
    parser.add_argument("posb_path", help="Path to a .posb binary log file.")
    parser.add_argument("--horizon", type=int, default=25, help="Lookahead window length in decision samples.")
    parser.add_argument("--stride", type=int, default=10, help="Sliding stride in samples.")
    parser.add_argument("--top-k", type=int, default=16, help="Number of highest-scored windows to export.")
    parser.add_argument("--out", default="", help="Optional output JSON path.")
    args = parser.parse_args(argv)

    src = Path(args.posb_path)
    records = read_posb_file(src)
    manifest = build_distillation_manifest(
        records,
        str(src.name),
        horizon=args.horizon,
        stride=args.stride,
        top_k=args.top_k,
    )
    rendered = json.dumps(manifest, indent=2)
    if args.out:
        out_path = Path(args.out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(rendered + "\n", encoding="utf-8")
    else:
        print(rendered)
    return 0


if __name__ == "__main__":
    sys.exit(main())
