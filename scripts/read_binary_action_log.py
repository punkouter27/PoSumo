"""Reader & summarizer for Systems_BinaryActionLogger POSB chunks (#16).

Parses compact 32-byte binary action records written by Unity (`POSB` magic +
version 1 + `<iffffffhH` rows), slashing disk footprint ~75% vs flat CSV logs.
"""

from __future__ import annotations

import argparse
import json
import struct
import sys
from dataclasses import asdict, dataclass
from pathlib import Path

MAGIC_POSB = 0x42534F50  # "POSB" little-endian
HEADER_STRUCT = struct.Struct("<IHH")
RECORD_STRUCT = struct.Struct("<iffffffhH")


@dataclass(frozen=True)
class BinaryActionRecord:
    step: int
    time_sec: float
    pos_x: float
    vel_x: float
    stamina: float
    rim_margin: float
    opp_dist: float
    lunge_q: int
    flags: int

    @property
    def fighter_slot(self) -> int:
        return self.flags & 0x1


def read_posb_file(path: Path) -> list[BinaryActionRecord]:
    raw = path.read_bytes()
    if len(raw) < HEADER_STRUCT.size:
        raise ValueError(f"POSB file too short ({len(raw)} bytes): {path}")

    magic, version, rec_size = HEADER_STRUCT.unpack_from(raw, 0)
    if magic != MAGIC_POSB:
        raise ValueError(f"Invalid POSB magic 0x{magic:08x} in {path}")
    if version != 1 or rec_size != RECORD_STRUCT.size:
        raise ValueError(f"Unsupported POSB version={version} record_size={rec_size}")

    records: list[BinaryActionRecord] = []
    offset = HEADER_STRUCT.size
    while offset + rec_size <= len(raw):
        vals = RECORD_STRUCT.unpack_from(raw, offset)
        records.append(BinaryActionRecord(*vals))
        offset += rec_size
    return records


def summarize_records(records: list[BinaryActionRecord]) -> dict[str, object]:
    summary: dict[str, object] = {"total_records": len(records), "slots": {}}
    slots_out: dict[str, dict[str, float | int]] = {}
    for slot in (0, 1):
        rows = [r for r in records if r.fighter_slot == slot]
        if not rows:
            continue
        slots_out[str(slot)] = {
            "count": len(rows),
            "avg_abs_vel_x": round(sum(abs(r.vel_x) for r in rows) / len(rows), 4),
            "min_rim_margin": round(min(r.rim_margin for r in rows), 4),
            "min_stamina": round(min(r.stamina for r in rows), 4),
            "peak_lunge_q": max(abs(r.lunge_q) for r in rows),
        }
    summary["slots"] = slots_out
    return summary


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Inspect and summarize POSB binary action logs.")
    parser.add_argument("path", help="Path to a .posb binary log file.")
    parser.add_argument("--dump-rows", type=int, default=0, help="Include first N raw rows in JSON.")
    args = parser.parse_args(argv)

    records = read_posb_file(Path(args.path))
    out = summarize_records(records)
    if args.dump_rows > 0:
        out["rows"] = [asdict(r) for r in records[: args.dump_rows]]
    print(json.dumps(out, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
