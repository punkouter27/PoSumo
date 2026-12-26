# PoSumo Next-Gen Realism Training Report (2026-12-26)

## Run Configuration
- **Started:** 2026-12-26T12:25:53 local | **Budget:** 45 min | **Concurrent:** 2 × 2 envs (`PoSumoTrainEnv.exe`)
- **Flags:** `-posumoNextGenAll -posumoRealismPhysics` (`75`-obs / `17`-action / LSTM 128×32 / curiosity / passive neck / extended self-collision / static-kinetic foot friction / enhanced grappling)
- **Target:** `2,500,000` steps each (`grandma_nextgen01`, `matt_nextgen01`) — stopped at 45-min budget (~46% complete, **not deployed**)
- **Shipped baseline untouched:** `-Deploy` OFF; all 8 `Assets/_Project/RL_Models/*/*.onnx` brains remain unchanged until the graduation gate passes (100 straight episodes, 0 NaN gradients).
- **TensorBoard:** `http://localhost:6006` (`Training/results`)

## Metrics & Comparison vs Legacy `unique01` Baselines

| Metric | `grandma_nextgen01` | `matt_nextgen01` | `grandma_unique01` (legacy) | `matt_unique01` (legacy) |
|---|---|---|---|---|
| Steps reached | 1,149,833 | 1,149,716 | 1,699,580 | 1,599,698 |
| Throughput (steps/min) | ~25,552 | ~25,549 | — | — |
| NaN / Inf scalars | 0 | 0 | 0 | 0 |
| Checkpoints (.onnx / .pt) | 5 / 6 | 5 / 6 | 1 / 2 | 1 / 2 |
| Latest .onnx | Grandma-999999.onnx | Matt-999847.onnx | Grandma-1699580.onnx | Matt-1599698.onnx |
| Cumulative Reward | 0.187@10k → 0.757@1150k (max 0.832@1050k) | 0.265@10k → 0.402@1150k (max 0.927@970k) | 5.196@10k → 5.789@1700k (max 5.789@1700k) | 6.447@10k → 5.358@1600k (max 6.857@800k) |
| Episode Length | 34.5@10k → 199.0@1150k (max 226.4@1050k) | 33.7@10k → 227.4@1150k (max 262.5@1050k) | 277.9@10k → 358.8@1700k (max 415.9@1120k) | 320.5@10k → 403.8@1600k (max 430.1@1540k) |
| Self-play ELO | 1195.8@10k → 1364.3@1150k (max 1398.4@860k) | 1201.9@10k → 1312.4@1150k (max 1345.7@770k) | 1205.0@10k → 1205.0@1700k (max 1339.8@370k) | 1205.2@10k → 1202.2@1600k (max 1381.8@450k) |
| Value Loss | 0.2535@10k → 0.0198@1150k (max 0.2535@10k) | 0.2106@10k → 0.0275@1150k (max 0.2106@10k) | 0.0210@20k → 0.0607@1690k (max 0.0607@1690k) | 0.0116@20k → 0.0159@1590k (max 0.0562@600k) |
| Policy Loss | 0.2828@10k → 0.0938@1150k (max 0.2828@10k) | 0.1951@10k → 0.1176@1150k (max 0.1999@20k) | 0.0183@20k → 0.0205@1690k (max 0.0329@170k) | 0.0287@20k → 0.0278@1590k (max 0.0315@1540k) |
| Policy Entropy | 1.419@10k → 1.422@1150k (max 1.423@860k) | 1.419@10k → 1.426@1150k (max 1.427@1140k) | 1.358@10k → 1.361@1700k (max 1.364@1290k) | 1.314@10k → 1.315@1600k (max 1.317@1480k) |
| Penalty/Effort | -0.00016@10k → -0.00025@1150k (max -0.00016@10k) | -0.00016@10k → -0.00023@1150k (max -0.00016@10k) | — | — |
| Penalty/Jerk | -0.00004@10k → -0.00004@1150k (max -0.00004@480k) | -0.00004@10k → -0.00004@1150k (max -0.00004@210k) | — | — |
| Penalty/Jerk2 | -0.00005@10k → -0.00005@1150k (max -0.00005@80k) | -0.00005@10k → -0.00005@1150k (max -0.00005@210k) | — | — |
| Penalty/FootSlip | -0.00012@10k → -0.00012@1150k (max -0.00008@320k) | -0.00012@10k → -0.00012@1150k (max -0.00009@1030k) | — | — |
| Penalty/JointTorque2 | -0.00003@10k → -0.00007@1150k (max -0.00003@160k) | -0.00003@10k → -0.00007@1150k (max -0.00003@50k) | — | — |
| Penalty/JointVelocity2 | -0.00000@10k → -0.00000@1150k (max -0.00000@550k) | -0.00000@10k → -0.00000@1150k (max -0.00000@1030k) | — | — |
| Penalty/ActionRate2 | -0.00001@10k → -0.00001@1150k (max -0.00001@990k) | -0.00001@10k → -0.00001@1150k (max -0.00001@210k) | — | — |

> **Note on reward scale:** `unique01` baselines ran the older `53/55`-obs / `14`-action contract without the 4 Po Game Standard smoothness penalties, without `touchDownLoses`/`realismPhysics`, and under an older reward scale (`~5–7`). Direct reward totals cannot be compared across contracts; compare **ELO gain**, **episode-length growth**, **value-loss convergence**, and **NaN count (`0`)**.

## Key Findings
- Both trainers reached **~1.15M steps in 45 min** (~25.5k steps/min per fighter, ~51.1k steps/min combined) with **0 NaN/Inf scalars** across all 49 logged tags.
- **Grandma (`grandma_nextgen01`):** Cumulative reward rose `+0.187 → +0.757` (peak `+0.832` @ 1.05M), episode length grew `34.5 → 199.0` steps (5.8× longer bouts), self-play ELO climbed `+168.6` (`1195.8 → 1364.3`, peak `1398.4` @ 860k — **+58.5 above `grandma_unique01` peak `1339.8`**), value loss dropped `0.253 → 0.020`.
- **Matt (`matt_nextgen01`):** Cumulative reward peaked at `+0.927` @ 970k (`+0.402` @ 1.15M), episode length grew `33.7 → 227.4` steps (6.7× longer bouts), self-play ELO climbed `+110.5` (`1201.9 → 1312.4`, peak `1345.7` @ 770k), value loss dropped `0.211 → 0.027`.
- All 7 Po Game Standard penalty keys (`Effort`, `Jerk`, `Jerk2`, `FootSlip`, `JointTorque2`, `JointVelocity2`, `ActionRate2`) are actively logged with bounded magnitudes.
- **Shutdown note:** `Run-NextGen.ps1` sent graceful stop at the 45-min mark and killed both processes cleanly (`exit=-1`, 0 stray processes left). Both run dirs hold 5 `.onnx` and 6 `.pt` checkpoints (latest exported `.onnx` at ~1.0M steps: `Grandma-999999.onnx`, `Matt-999847.onnx`).

## Visual Capture & Commit
- Local commit on `master`: `ec10edc` (20 realism upgrades, `enableMattaFalseStart = true`, visual tuning, specialist YAMLs, tests).
- Live 1600×900 & 450×800 tuning report: `SCREENSHOTS/20261226_realism_capture/report.html`.

## Resume Commands (Next 60-Min Wave)
```powershell
# Resume Grandma & Matt from ~1.15M toward 2.5M steps (~55 min):
pwsh -Command "& ./Training/Run-NextGen.ps1 -Fighters 'Grandma','Matt' -RealismPhysics -Resume -Minutes 55 -Concurrent 2 -NumEnvs 2 -TensorBoardPort 6006"

# Or start Nick & Kim next:
pwsh -Command "& ./Training/Run-NextGen.ps1 -Fighters 'Nick','Kim' -RealismPhysics -Minutes 45 -Concurrent 2 -NumEnvs 2 -TensorBoardPort 6006"
```
