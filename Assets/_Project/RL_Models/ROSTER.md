# PoSumo Fighter Roster (8 trained fighters)

> **Update 2026-12-07 (8-fighter roster trim).** Consolidated from 16 down to the **best 8 RL-trained fighters** matching the 8-slot tournament bracket (`Systems_TournamentState.SEED_COUNT = 8`, 0 BYEs): the 4 flagship fighters with 7-mood HD face art and recorded voice banks (**Matt**, **Grandma**, **Nick**, **Kim**) plus the top 4 Unique01 fighters ranked by face texture sharpness and training/bracket performance (**Porto**, **Josh**, **Sokol**, **Dupee**). Removed `Alan`, `Baily`, `Brendan`, `Decoy`, `Manzi`, `Maya`, `Tong`, `Velez`.
>
> **Update 2026-12-28 (Next-Gen LSTM Roster Deployed).** All 8 fighters below run their own trained **2.5M-step next-gen LSTM** brains (`75` obs / `17` actions / Curiosity), deployed in commit `8c6f3e3`. Three optional phase-specialist brains (`Tachiai`, `EdgeDefense`, `Recovery`) also ship under `Assets/_Project/Data/Resources/Specialists/` (opt-in via `Systems_PolicyDirector.SpecialistHandoverOverride`, OFF by default so each fighter keeps its own LSTM hidden state and identity).

| # | Fighter | Behavior | Folder | Brain | Face Art & Highlights |
|---|---|---|---|---|---|
| 1 | MATT | `Matt` | `Matt_v01` | own (`Matt.onnx`, 2.5M NextGen LSTM) | 7 real HD multi-mood faces + real voices |
| 2 | GRANDMA | `Grandma` | `Grandma_v01` | own (`Grandma.onnx`, 2.5M NextGen LSTM) | 7 real HD multi-mood faces + real voices (reference) |
| 3 | NICK | `Nick` | `Nick_v01` | own (`Nick.onnx`, 2.5M NextGen LSTM) | 7 real HD multi-mood faces + real voices |
| 4 | KIM | `Kim` | `Kim_v01` | own (`Kim.onnx`, 2.5M NextGen LSTM) | 7 real HD multi-mood faces + real voices (heavyweight) |
| 5 | PORTO | `Porto` | `Porto_v01` | own (`Porto.onnx`, 2.5M NextGen LSTM) | Crisp portrait (68 KB); Unique01 Bracket Champion |
| 6 | JOSH | `Josh` | `Josh_v01` | own (`Josh.onnx`, 2.5M NextGen LSTM) | Sharpest portrait (73 KB); opportunist R16 winner |
| 7 | SOKOL | `Sokol` | `Sokol_v01` | own (`Sokol.onnx`, 2.5M NextGen LSTM) | Crisp bearded portrait (62 KB); scrambler |
| 8 | DUPEE | `Dupee` | `Dupee_v01` | own (`Dupee.onnx`, 2.5M NextGen LSTM) | Sharp portrait (62 KB); bulldozer Quarterfinalist |

## Faces and voices (2026-11-10)

Both use four moods — **Happy, Angry, Hurt, Insult** — at levels **1-5** (1 mildest), plus a
Neutral face. *(2026-11-22: a fifth, **Celebrate**, completes the standard 5 x 5 matrix; it fires
on winning a round (2-4) or the match (5). Standard voice files are
`Resources/Audio/Voice/<id>/<emotion>-<level>.wav` (id = lower-case name); `voices.json` in that
folder lists which file every fighter uses for every cell and holds each voice profile — see
README "Voices". A fighter with no celebrate face art shows its Happy art.)* `Systems_FighterVoice` decides every emotional moment and announces it on
`Expressed`; `Systems_FaceMood` draws the same mood and level.

| | Real asset (wins when present) | Fallback |
|---|---|---|
| Face | `Assets/_Project/Environments/Art/Faces/<Name>_<Mood>_<1-5>.png` | nearest level of that mood, else `<Name>_Neutral` + procedural tint/squash/tilt |
| Voice | `Resources/Audio/Voice/<Name>_<Mood>_L<1-5>_<1-5>.wav` (5 variants per level) | synthesised at runtime by `Systems_VoiceSynth` |

- Trained four: real face photos at Happy 1/3/5 and Hurt 1/3/5 (the old Happy 1-3 / Sad 1-3);
  real voice lines as variant 1 of Happy / Hurt (was Sad) / Insult at every level. Angry is
  fully procedural.
- Placeholders: removed in the 2026-12-07 8-fighter trim (the 4 Unique01 fighters `Porto`, `Josh`, `Sokol`, `Dupee` each have their own trained `.onnx` brain).

## Clothing (visual only)

Each `<Name>_Character.asset` carries a `clothing` block — garment plus colour per
body region. The fabric pattern itself is generated in code by `Agent_Fabric`
(denim twill, fleece, wool, canvas…) so no fighter ships a texture asset, and
`Agent_BipedBody.PartColor` decides which part each garment covers. Clothing
touches no mass, no collider and no observation, so it cannot invalidate a brain.

| Fighter | Legs | Torso | Arms | Feet |
|---|---|---|---|---|
| Matt | jeans (indigo) | white tee | — | white sneakers |
| Grandma (formerly Standard) | grey sweatpants | beige knit sweater | long sleeves | cream socks |
| Nick | navy shorts | light tank | — | light sneakers |
| Kim | dark mawashi | — (bare chest) | — | — (barefoot) |

Physique is mass / width / torque scale. Each folder's `MANIFEST.md` holds the
full spec and the exact retrain command.

Colour names above are descriptions of `teamColor` on the character asset, which is
the authority — this table said "teal" for Kim while her asset has been purple
(0.62, 0.32, 0.62). Read the asset, not this column, if the two ever disagree again.

## Adding a fighter

1. Duplicate a `*_Character.asset`, rename it `<Name>_Character.asset` in a new
   `Assets/_Project/RL_Models/<Name>_v01/` folder, and set `behaviorName` to `<Name>`.
2. Tune the build scales and reward shaping on the asset — style lives in data,
   never in `Agent_Biped`.
3. Copy a config to `Training/configs/<Name>Unified01.yaml`, change the
   `behaviors:` key to `<Name>`, and record *why* its hyperparameters differ in
   the header comment (that comment is the project's training log).
4. Duplicate a training scene as `SCN_TRAIN_<NAME>`, point its
   `Systems_MatchRoster` at the new character, add a `PoSumo/Build <Name>
   Training Env` entry building to `Builds/<Name>Env/<Name>Env.exe`, build, train.
   **Verify the assignment by reading the saved `.unity` file**, not the wiring
   script's log — a pass once reported success while the scene on disk still held
   `character: {fileID: 0}`, and the env trained the wrong policy for 1.5M steps.
5. Deploy with a `PoSumo/Deploy <Name> Brain` entry, then add the character to
   `Systems_TournamentBracket._roster` in `SCN_TOURNAMENT`.

The **75**-observation / **17**-action next-gen contract (base `Agent_Biped.ObservationCount` + enabled flags) must stay identical across all
fighters so any pair can share an arena.
`Agent_Biped.ResolvedObservationCount` and `Agent_Biped.ResolvedActionCount` are the authority, not prose.
