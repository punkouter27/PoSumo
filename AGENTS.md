# AGENTS.md — PoSumo

PoSumo is a Unity 6000.6.9f1 2D side-view active-ragdoll sumo game driven by Unity ML-Agents (ONNX runtime inference, shipped as WebGL on Azure Static Web Apps `posumo` and Android). `PoChopAudio/` is this repo's standalone WinUI 3 desktop tool (.NET 10) for slicing voice lines and cutting fighter headshots.

## Read First
- `docs/AGENTS_REFERENCE.md` — full Po Game Standard, biomechanical/RL rules, deliberate deviations, concurrency rules, and Unity batch commands.
- `docs/project-notes.md` — project history and standing agreements (code wins where docs disagree).
- `docs/design.md` — game design notes.
- `PoChopAudio/AGENT.md` and `PoChopAudio/docs/DEV_NOTES.md` — PoChopAudio architecture, DSP, and WinUI build notes.

## Standing Rules
- **No UNITE framework:** Unity apps keep their own RL pipeline under `Training/` (vendored ML-Agents 4.1.0 at `Training/ml-agents`). Do not author or consume UNITE brains or reference `PoPunkouterSoftware`.
- **Git hygiene:** Work on `master` only; never push without explicit request; do not commit accidental Unity `ProjectSettings.asset` churn.
- **Concurrency:** Run only one Unity instance per project at a time (close the editor before batch tests or `scripts/publish_webgl.ps1`). Never edit during active training.
- **WebGL & `/diag`:** Build locally via `pwsh -File scripts/publish_webgl.ps1 -NoPublish`; `scripts/webgl_diag.py` generates `/diag` (`System status`).
- **Agent rules:** Only run tests related to recently changed functionality — never run ALL tests. Always ask 3 follow-up questions on the work just done. Any answer over 100 words must include a simple TL;DR of 20 words or less.

## Quick Verification
```powershell
ruff format --check . ; ruff check . ; pytest
python scripts/naming_audit.py ; python scripts/integrity.py
dotnet format PoChopAudio/PoChopAudio.slnx --verify-no-changes
dotnet build PoChopAudio/PoChopAudio.slnx -c Release
dotnet test PoChopAudio/PoChopAudio.slnx -c Release --no-build
```
