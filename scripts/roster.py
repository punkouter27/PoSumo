"""Single source of truth for PoSumo's active 8-fighter roster (#19).

Reads `Training/unique01_roster.csv` so all Python automation, RL preflight,
self-play planners, and recap generators stay locked to the exact same roster.
"""

from __future__ import annotations

import csv
from dataclasses import dataclass
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ROSTER_CSV = ROOT / "Training" / "unique01_roster.csv"


@dataclass(frozen=True)
class RosterEntry:
    fighter: str
    donor: str
    style: str


def load_roster(csv_path: Path = ROSTER_CSV) -> list[RosterEntry]:
    if not csv_path.exists():
        return []
    entries: list[RosterEntry] = []
    with csv_path.open(encoding="utf-8", newline="") as fh:
        for row in csv.DictReader(fh):
            name = (row.get("fighter") or "").strip()
            if not name:
                continue
            entries.append(
                RosterEntry(
                    fighter=name,
                    donor=(row.get("donor") or name).strip(),
                    style=(row.get("style") or "contender").strip(),
                )
            )
    return entries


def active_fighter_names(csv_path: Path = ROSTER_CSV) -> list[str]:
    return [entry.fighter for entry in load_roster(csv_path)]
