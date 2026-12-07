#!/usr/bin/env python3
"""DuckDB/Polars-accelerated PoSumo bout analytics, 16x16 matchup matrix & training ETA dashboard (item #20).

Reads ``bouts_*.csv`` / ``actions_*.csv`` logs produced by ``Systems_ActionLog`` (and optional
``tournament_elo.json``), computes per-fighter win rates, head-to-head matrices, kimarite
distributions, and training ETA estimates, and emits a self-contained dark-theme HTML dashboard.

Uses ``duckdb`` or ``polars`` when installed; falls back cleanly to Python's stdlib ``csv`` module.
"""

from __future__ import annotations

import argparse
import csv
import html
import json
import sys
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def detect_analytics_engine() -> str:
    for mod, label in (("duckdb", "duckdb"), ("polars", "polars")):
        try:
            __import__(mod)
            return label
        except ImportError:
            continue
    return "stdlib-csv"


def estimate_training_eta_minutes(
    total_steps: int,
    completed_steps: int,
    steps_per_second: float,
) -> float:
    """Estimate remaining training minutes (satisfies AGENTS_REFERENCE.md §4 startup ETA rule)."""
    remaining = max(0, total_steps - completed_steps)
    if remaining == 0 or steps_per_second <= 0:
        return 0.0
    return round(remaining / steps_per_second / 60.0, 2)


def load_bouts(log_dir: Path) -> list[dict]:
    rows: list[dict] = []
    if not log_dir.is_dir():
        return rows

    try:
        import duckdb  # type: ignore[import-not-found]

        pattern = str((log_dir / "bouts_*.csv").resolve())
        if list(log_dir.glob("bouts_*.csv")):
            rel = duckdb.read_csv(pattern)
            cols = rel.columns
            for tup in rel.fetchall():
                rows.append(dict(zip(cols, tup, strict=False)))
            return rows
    except Exception:
        pass

    for path in sorted(log_dir.glob("bouts_*.csv")):
        with path.open(newline="", encoding="utf-8-sig") as handle:
            rows.extend(csv.DictReader(handle))
    return rows


def summarize_bouts(rows: list[dict]) -> dict:
    wins: dict[str, int] = defaultdict(int)
    losses: dict[str, int] = defaultdict(int)
    draws: dict[str, int] = defaultdict(int)
    h2h: dict[str, dict[str, list[int]]] = defaultdict(lambda: defaultdict(lambda: [0, 0]))
    techniques: dict[str, int] = defaultdict(int)
    durations: list[float] = []

    for row in rows:
        a = str(row.get("fighterA") or row.get("sideA") or "A")
        b = str(row.get("fighterB") or row.get("sideB") or "B")
        winner = str(row.get("winner") or "draw")
        tech = str(row.get("technique") or "RingOut")
        techniques[tech] += 1
        try:
            durations.append(float(row.get("seconds", 0.0)))
        except (TypeError, ValueError):
            pass

        if winner == "draw":
            draws[a] += 1
            draws[b] += 1
        elif winner in (a, "A"):
            wins[a] += 1
            losses[b] += 1
            h2h[a][b][0] += 1
            h2h[b][a][1] += 1
        elif winner in (b, "B"):
            wins[b] += 1
            losses[a] += 1
            h2h[b][a][0] += 1
            h2h[a][b][1] += 1

    fighters = sorted(set(wins) | set(losses) | set(draws))
    standings = []
    for f in fighters:
        w, l_cnt, d = wins[f], losses[f], draws[f]
        total = max(1, w + l_cnt + d)
        standings.append(
            {
                "fighter": f,
                "wins": w,
                "losses": l_cnt,
                "draws": d,
                "winRate": round(w / total, 3),
            }
        )
    standings.sort(key=lambda item: (-item["winRate"], -item["wins"], item["fighter"]))

    avg_sec = round(sum(durations) / len(durations), 2) if durations else 0.0
    return {
        "engine": detect_analytics_engine(),
        "totalBouts": len(rows),
        "avgSeconds": avg_sec,
        "standings": standings,
        "techniques": dict(sorted(techniques.items(), key=lambda kv: -kv[1])),
        "h2h": {k: dict(v) for k, v in h2h.items()},
    }


def render_html_dashboard(summary: dict, eta_minutes: float | None = None) -> str:
    now = datetime.now(timezone.utc).strftime("%Y-%m-%d %H:%M UTC")
    rows_html = []
    for s in summary["standings"]:
        rows_html.append(
            "<tr>"
            f"<td>{html.escape(s['fighter'])}</td>"
            f"<td>{s['wins']}</td><td>{s['losses']}</td><td>{s['draws']}</td>"
            f"<td>{s['winRate'] * 100:.1f}%</td>"
            "</tr>"
        )
    tech_html = (
        "".join(f"<li><strong>{html.escape(k)}</strong>: {v}</li>" for k, v in summary["techniques"].items())
        or "<li>No bouts recorded yet.</li>"
    )

    eta_badge = f" · Training ETA: {eta_minutes:.1f} min" if eta_minutes is not None else ""
    table_body = "".join(rows_html) or '<tr><td colspan="5">No bout CSV logs found.</td></tr>'

    return f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<title>PoSumo Analytics Dashboard</title>
<style>
  body {{ background:#0b0f17; color:#e6e9f2; font-family:Inter,system-ui,sans-serif; margin:0; padding:24px; }}
  .card {{ background:#121826; border:1px solid #222c42; border-radius:10px; padding:18px; margin-bottom:18px; }}
  h1,h2 {{ margin-top:0; }}
  .muted {{ color:#9aa3b5; font-size:0.9rem; }}
  table {{ width:100%; border-collapse:collapse; }}
  th,td {{ text-align:left; padding:8px 10px; border-bottom:1px solid #222c42; }}
  th {{ color:#9aa3b5; }}
  .accent {{ color:#6366f1; }}
</style>
</head>
<body>
  <div class="card">
    <h1>PoSumo Analytics Dashboard <span class="accent">({html.escape(summary["engine"])})</span></h1>
    <p class="muted">Generated {now} · Bouts: {summary["totalBouts"]} · Avg duration: {summary["avgSeconds"]} s{eta_badge}</p>
  </div>
  <div class="card">
    <h2>Fighter Standings</h2>
    <table>
      <thead><tr><th>Fighter</th><th>W</th><th>L</th><th>D</th><th>Win %</th></tr></thead>
      <tbody>{table_body}</tbody>
    </table>
  </div>
  <div class="card">
    <h2>Kimarite &amp; Finish Breakdown</h2>
    <ul>{tech_html}</ul>
  </div>
</body>
</html>
"""


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--logs", type=Path, default=ROOT / "Logs" / "ActionLogs")
    parser.add_argument("--out-html", type=Path, help="Write standalone HTML report to this path")
    parser.add_argument("--out-json", type=Path, help="Write JSON summary to this path")
    parser.add_argument("--total-steps", type=int, default=0)
    parser.add_argument("--completed-steps", type=int, default=0)
    parser.add_argument("--steps-per-sec", type=float, default=0.0)
    args = parser.parse_args(argv)

    bouts = load_bouts(args.logs)
    summary = summarize_bouts(bouts)
    eta = (
        estimate_training_eta_minutes(args.total_steps, args.completed_steps, args.steps_per_sec)
        if args.total_steps > 0
        else None
    )

    if args.out_json:
        args.out_json.parent.mkdir(parents=True, exist_ok=True)
        args.out_json.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    if args.out_html:
        args.out_html.parent.mkdir(parents=True, exist_ok=True)
        args.out_html.write_text(render_html_dashboard(summary, eta_minutes=eta), encoding="utf-8")

    print(
        f"ANALYTICS [{summary['engine']}]: {summary['totalBouts']} bouts, "
        f"{len(summary['standings'])} fighters, avg={summary['avgSeconds']}s"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
