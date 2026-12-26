# PoSumo Realism Upgrades — Policy-Touch Log (2026-12-26)

Per `docs/AGENTS_REFERENCE.md` §3 ("Before any change: list the policies it touches and log that in `/docs`").

## Shipped Baseline
- 8 deployed ONNX brains under `Assets/_Project/RL_Models/<Name>_v01/` (`Matt`, `Grandma`, `Nick`, `Kim`, `Porto`, `Josh`, `Sokol`, `Dupee`), all running the `53/55`-observation / `14`-action contract.

## Policy-Touch Matrix

| Item | Upgrade | Layer | Policies Touched | Activation / Gating |
|---|---|---|---|---|
| #1 | Unified 2D skinned torso/limb/neck mesh (`Systems_SkinnedBodyVisual`) | Visual | **None** | Always on (`enableSkinnedBody`) |
| #2 | Lit XPBD soft-body deformation fed into skinned torso (`Systems_SoftBodyDeformer`, `PoSumo_BodyLit.shader`) | Visual | **None** | Always on (`enableSoftBody` + High/Auto tier) |
| #3 | 2.5D foreshortened dohyo top deck, directional grounded shadows, subtle key beam (`Systems_SumoArena.Build`, `Systems_BlobShadow`, `Systems_ArenaLighting`) | Visual | **None** | Always on (zero collider changes) |
| #4 | Lit *mawashi*/*tsuriyane* cloth ribbons with body-capsule collision (`Systems_ClothSim2D`) | Visual | **None** | Always on (`enableClothSim`) |
| #5 | Head photo lighting blend, micro-expressions, and visual neck bridge (`Systems_FaceMood`, `Systems_SkinnedBodyVisual`) | Visual | **None** | Always on (`enableFaceMood`) |
| #6 | Per-limb exertion flush shader term and flung sweat droplets (`PoSumo_BodyLit.shader`, `Systems_BodySurface`) | Visual | **None** | Always on (`enableLighting`) |
| #7 | Enhanced normal-mapped clay heightfield bevels & sand grit particles (`PoSumo_ClayField.shader`, `Systems_GpuArenaFields`) | Visual | **None** | Always on (`enableClayWear` + `enableGpuArenaFields`) |
| #8 | Lit *nobori* banners with trim/*kamon*, tension-reactive crowd & *zabuton* toss (`Systems_ProceduralVenue`, `Systems_ArenaAtmosphere`) | Visual | **None** | Always on (`enableAtmosphere` + `enableProceduralVenue`) |
| #9 | Background *gyoji* referee with *gunbai* tracking & *shio-maki* salt throw (`Systems_TachiaiCeremony`) | Visual | **None** | Always on (`enableTachiaiCeremony`) |
| #10 | Handheld broadcast camera drift, lens breathing, venue color grading (`Systems_CameraFollow`, `Systems_PostFx`) | Visual | **None** | Always on (`enablePostFx`) |
| #11 | Next-gen `75`-obs / `17`-action training pipeline & penalty verification (`Training/configs/nextgen/`) | Training | Next-gen roster only | Opt-in (`-posumoNextGenAll`) |
| #12 | Arcade impulse launches disabled by default (`Systems_GameTuning`, `GameTuning.asset`) | Game Rules | Shipped brains unaffected (trained without `Systems_StrikeImpulse`) | `enableStrikeImpulse = false`, `diveChancePerSecond = 0` |
| #13 | Raised *tawara* rim defaults & stalemate fatigue boost (`Systems_GameTuning`, `GameTuning.asset`, `Systems_GameMatchManager.Referee`) | Game Rules | Shipped brains valid (`staminaObservation` already observed) | `shrinkStartSeconds = 0`, `tawaraHeight = 0.05`, `stalemateFatigueBoost = 0.35` |
| #14 | Articulated passive neck joint (`Agent_BipedBody.enablePassiveNeck`) | Physics | Opt-in for next-gen retrain | Default `false`; `-posumoPassiveNeck` / `-posumoRealismPhysics` |
| #15 | Extended forearm-vs-leg self-collision (`Agent_BipedBody.enableExtendedSelfCollision`) | Physics | Opt-in for next-gen retrain | Default `false`; `-posumoExtendedSelfCollision` / `-posumoRealismPhysics` |
| #16 | Specialist policy preload/assignment API & 3 specialist YAMLs (`Systems_PolicyDirector`, `Training/configs/nextgen/Specialist_*.yaml`) | AI / Training | Next-gen specialists only | `enableSpecialistHandover = false` until trained |
| #17 | Static-vs-kinetic foot friction & aerobic unloaded recovery (`Agent_BipedBody.Motors`) | Physics | Opt-in for next-gen retrain | Default `false`; `-posumoStaticKineticFriction` / `-posumoRealismPhysics` |
| #18 | Fatigue-scaled *morozashi* inside/outside belt & arm-control grips (`Sensor_BeltGrip`) | Physics / Game | Opt-in (`enableEnhancedGrappling`) | Component default `false`; `GameTuning.enableEnhancedGrappling = true`; `-posumoEnhancedGrappling` |
| #19 | Cross-round stamina carry & optional *matta* false-start check (`Systems_GameTuning`, `GameTuning.asset`, `Systems_GameMatchManager`) | Game Rules | Shipped brains valid (observe stamina) | `roundFatigueCarry = 0.30`, `enableMattaFalseStart = false` |
| #20 | Realistic Mode default (no dismemberment) & expanded *kimarite* (`Systems_RealisticMode`, `Systems_Kimarite`, `Systems_KimariteCaller`) | Game Rules / UI | **None** | Default ON (`PlayerPrefs` default `1`; `allowDetach/allowGib/gibLosesRound = false`) |

## Compatibility Guarantees
- `Agent_Biped.ObservationCount` remains `43` (base), `53/55` (shipped), `75` (next-gen opt-in).
- `Agent_Biped.ActionCount` remains `14` (shipped), `17` (next-gen opt-in).
- `PART_DEFS` indices and `TotalMass` are unchanged (even when `enablePassiveNeck` splits `HEAD_MASS` off `Chest`).
- All three passes of `PoSumo_BodyLit.shader` maintain identical `UnityPerMaterial` CBUFFER layouts for SRP Batcher compatibility.
