"""Single source of truth for PoSumo's active 8-fighter roster (#19).

Reads an optional CSV or discovers active fighters directly from
`Assets/_Project/RL_Models/*_v01` so Python automation, RL preflight,
and recap generators stay locked to the exact same roster.
"""

from __future__ import annotations

import csv
from dataclasses import dataclass
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MODELS_DIR = ROOT / "Assets" / "_Project" / "RL_Models"
ROSTER_CSV = ROOT / "Training" / "unique01_roster.csv"


@dataclass(frozen=True)
class RosterEntry:
    fighter: str
    donor: str
    style: str


def load_roster(csv_path: Path | None = None) -> list[RosterEntry]:
    if csv_path is not None and csv_path.exists():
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

    if not MODELS_DIR.is_dir():
        return []
    return [
        RosterEntry(fighter=d.name[:-4], donor=d.name[:-4], style="nextgen")
        for d in sorted(MODELS_DIR.iterdir())
        if d.is_dir() and d.name.endswith("_v01")
    ]


def active_fighter_names(csv_path: Path | None = None) -> list[str]:
    return [entry.fighter for entry in load_roster(csv_path)]
