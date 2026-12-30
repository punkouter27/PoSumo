# AGENTS.md — PoSumo

PoSumo is a Unity 6000.6.9f1 2D side-view active-ragdoll sumo game driven by Unity ML-Agents (ONNX runtime inference, shipped as WebGL on Azure Static Web Apps `posumo` and Android). `PoChopAudio/` is this repo's standalone WinUI 3 desktop tool (.NET 10) for slicing voice lines and cutting fighter headshots.

## Read First
- `docs/AGENTS_REFERENCE.md` — full Po Game Standard, biomechanical/RL rules, deviations, concurrency rules, and Unity batch commands.
- `docs/project-notes.md`, `docs/design.md`, and `PoChopAudio/AGENT.md`.

## Standing Rules
- **No UNITE framework:** Unity apps keep their own RL pipeline under `Training/` (vendored ML-Agents 4.1.0 at `Training/ml-agents`). Do not author or consume UNITE brains or reference `PoPunkouterSoftware`.
- **Git hygiene:** Work on `master` only; never push without explicit request; do not commit accidental Unity `ProjectSettings.asset` churn.
- **Concurrency:** Run only one Unity instance per project at a time (close the editor before batch tests or `scripts/publish_webgl.ps1`). Never edit during active training.
- **WebGL & `/diag`:** Build locally via `pwsh -File scripts/publish_webgl.ps1 -NoPublish`; `scripts/webgl_diag.py` generates `/diag` (`System status`).
- **Fast loop & agent rules:** Skip tests and `dotnet format`/formatters completely after code changes; restart Unity or PoChopAudio to review changes. Always ask 3 follow-up questions. Any answer >100 words must include a TL;DR ≤20 words.
