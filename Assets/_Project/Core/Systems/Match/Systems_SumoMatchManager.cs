using Unity.MLAgents;
using UnityEngine;

namespace PoSumo
{
    /// Training referee for the sumo env. Mirrors the deployed game's rules:
    /// falling down is NOT an instant loss — a wrestler loses by dropping off the
    /// dohyo (a foot below footOffMatY, or the torso below fallY as a backstop).
    /// Each round can randomize the starting platform width and surface friction
    /// so policies train across the whole endgame space. Timeout is a draw.
    ///
    /// ONE SOURCE FOR THE SHARED NUMBERS (2026-10-04). Every rule this referee
    /// shares with the game — ring width, opening gap, tawara band, the shrink
    /// schedule, the ring-out rule — is copied from `tuning`
    /// (Assets/_Project/Data/Settings/GameTuning.asset) in Start, exactly as
    /// Systems_GameMatchManager does it. The four SCN_TRAIN_* scenes reference
    /// that asset, and a scene reference is what carries it into a headless env
    /// build.
    ///
    /// Until then each training scene carried its own serialized copy, and that
    /// copy drifted silently: ring 5.5 vs a shipped 3.5, timeout 30 vs 20, spawn
    /// gap 1.2 vs 2.5 (corrected 2026-08-15), and before that a whole generation
    /// of brains trained on a mat 0.5 m wider than the one they fight on.
    ///
    /// The serialized fields below are still there and still matter: they are
    /// the FALLBACK for a scene with no tuning asset assigned, so keep their
    /// defaults equal to the asset. What stays training-only, by design, is
    /// listed on ApplyTuning.
    ///
    /// The one shipped rule not reproduced here is the head-KO count; see the
    /// NOT PORTED note below for why it cannot be.
    public sealed class Systems_SumoMatchManager : MonoBehaviour
    {
        public Agent_Biped wrestlerA;
        public Agent_Biped wrestlerB;
        public Systems_SumoArena arena;
        [Tooltip("Assets/_Project/Data/Settings/GameTuning.asset — the same asset the game referee reads. When assigned, the shared rule numbers below are overwritten from it in Start and the serialized values on this component are only a fallback.")]
        public Systems_GameTuning tuning;
        // Matches Systems_GameMatchManager's ring. These two referees are kept in
        // step on the rules a policy has to learn, and ring width is one of them:
        // it is fed to the agent as a normalised edge-distance observation, so
        // training on 2.75 and fighting on 5.5 hands the brain an input
        // distribution it never saw.
        //
        // 3.5 is the SHIPPED value in Assets/_Project/Data/Settings/GameTuning.asset. This
        // default said 5.5 long after the four SCN_TRAIN_* scenes had been moved
        // to 3.5, so the code and the scenes disagreed by a whole 2 m of mat and
        // only the scenes were ever right. Anyone adding a fifth training scene
        // inherited the wrong arena silently. Keep this equal to GameTuning.
        public float ringHalfWidth = 3.5f;
        // Episode bound for TRAINING ONLY, and deliberately NOT read from the
        // tuning asset even though a field of the same name exists there. The
        // GAME has NO clock any more
        // (GameTuning.roundTimeoutSeconds is 0 and the timeout-decision path was
        // deleted 2026-08-26) — this is a deliberate divergence, see docs/project-notes.md.
        // Copying the asset's 0 here would end every episode on its first step.
        // A training episode still needs a bound so a stalemate is interrupted
        // (a draw, not a terminal) rather than running forever; the shrinking mat
        // below normally ends a round well before it. The four training scenes
        // serialize 20.
        public float roundTimeoutSeconds = 20f;
        [Tooltip("TRAINING ONLY. Reward taken from BOTH fighters when the episode bound expires with nobody down or out. 0 = a stalemate is free, which is what taught the first Sumo01 brain to stand and wait.")]
        public float timeoutPenalty = 1f;   // 0.25 was measured too weak: bouts stayed pinned at the bound. 1 = a stalemate is as bad as losing.
        [Tooltip("Ring-out = ANY body part touches the arena floor below the dohyo (a static contact more than FLOOR_MARGIN under the mat top). Must match GameTuning.ringOutOnFloorContact (true since 2026-08-26). OFF restores the foot-below-footOffMatY rule. The torso backstop is 2 m under the floor.")]
        [UnityEngine.Serialization.FormerlySerializedAs("ringOutOnHeadFloor")]
        public bool ringOutOnFloorContact = true;
        [Tooltip("Real sumo loss: any part but the soles on the clay, or a foot off the edge. Must match GameTuning.touchDownLoses.")]
        public bool touchDownLoses = true;
        [Tooltip("Height of the tawara bale above the clay. Must match GameTuning.tawaraHeight.")]
        public float tawaraHeight = 0.005f;
        [Tooltip("Must match GameTuning.tachiaiGraceSeconds: fists start on the clay, so non-foot contact is not a loss this early.")]
        public float tachiaiGraceSeconds = 0.6f;
        private bool _tachiaiStart = true;
        [Tooltip("Must match GameTuning.diveChancePerSecond / diveSpeed. See Systems_Dive.")]
        public float diveChancePerSecond = 0.35f;
        public float diveSpeed = 3.5f;
        private float _nextDiveCheck;
        /// Strikes carrying extra momentum are not sumo; follows GameTuning.enableStrikeImpulse.
        private bool _strikeImpulse = true;
        private const float FLOOR_MARGIN = 0.3f;   // must match Systems_GameMatchManager
        public float fallY = -0.2f;
        [Tooltip("Game parity: a foot dropping below this height loses the bout (stepping out). Must match Systems_GameMatchManager.footOffMatY.")]
        public float footOffMatY = -0.06f;

        [Header("Game parity rules")]
        // Down-out, knockdown and head-touch were DELETED from both referees on
        // 2026-08-26. The SHRINKING MAT below is what ends a stalemate: a fighter
        // who stays down is squeezed off the edge and loses an honest ring-out.
        // Do not restore a down count without removing the shrink, and do not
        // remove the shrink without restoring one — either alone brings back two
        // motionless bodies on a mat that never closes.
        [Tooltip("Width in metres of the slick band at each rim. Must match GameTuning.tawaraBandWidth. Applied to the arena in Start, so a stale serialized value on Systems_SumoArena is overwritten at runtime exactly like ringHalfWidth is.")]
        public float tawaraBandWidth = 1.2f;
        [Tooltip("Friction inside the tawara band. Must match GameTuning.tawaraFriction.")]
        public float tawaraFriction = 0.18f;

        // NOT PORTED: knockoutsToLoseMatch. The head-KO rule reads
        // Systems_BodyDamage.Knockout, and Systems_BodyDamage is a presentation
        // companion that only Systems_GameMatchManager spawns — a training env
        // has no damage model at all, so there is no event to listen for. Adding
        // one is not a referee change: it would put dismemberment and its mass
        // changes into the training physics, which invalidates every brain for a
        // rule that fires once or twice a match. Left game-only, deliberately.

        [Header("Domain randomization")]
        public bool randomizeRounds = true;
        // Widened to span the new game ring. The upper bound used to be 2.75, the
        // old fighting half-width, so every training round happened on a mat no
        // wider than that — and the game ring is now 5.5. Edge distance reaches the
        // policy normalised by ringHalfWidth, so a brain that only ever saw the
        // narrow end reads the wide ring as a feature range it was never trained
        // on. The upper bound must therefore track ringHalfWidth — it said 5.5
        // while the scenes said 3.5, so this default randomised across half a
        // metre of mat per side that the game does not have.
        public Vector2 startHalfRange = new Vector2(1.7f, 3.5f);
        public Vector2 frictionRange = new Vector2(0.5f, 1.1f);

        [Header("Curriculum dials (overridden by trainer environment_parameters)")]
        [Tooltip("Half the spawn gap between wrestlers. 2.5 is the stand-off the four training scenes serialize and the value the 3.5 ring was tuned around; this default said 1.2, from the old 5.5-metre arena.")]
        public float spawnGapHalf = 2.5f;
        [Tooltip("Random mid-round perturbation shove impulse (N·s). Lessons start heavy (45) and fade to 0.")]
        public float shoveImpulse = 0f;
        [Tooltip("0 = always full stable platform, 1 = full width/friction randomization.")]
        public float platformDifficulty = 1f;
        [Tooltip("Probability (0..1) of shifting both fighters near a tawara rim at round start to train edge defense and reversals (#18).")]
        public float edgeStartChance = 0f;
        [Tooltip("Minimum starting stamina (0..1) randomized per round to train late-bout fatigue composure (#18). 1 = always fresh.")]
        public float staminaStartMin = 1f;

        [Tooltip("Seconds into the round before the mat starts closing in. 0 disables the shrink. Copied from GameTuning.shrinkStartSeconds in Start, then overridable per round by the `shrink_start` environment parameter (see the *Rebuild02 configs).\n\nDeliberately late: the opening exchange should be fought on a full mat, and starting the squeeze at t=0 would make every round a scramble for the middle.")]
        public float shrinkStartSeconds = 8f;
        [Tooltip("Half-width the mat closes to by the bell, at the default ring size. Must match GameTuning.shrinkToHalfWidth.\n\nScaled by the round's randomized start width, so a domain-randomized small ring shrinks by the same PROPORTION rather than to the same absolute number — which would mean no shrink at all on an already-narrow round.")]
        public float shrinkToHalfWidth = 1.8f;
        [Tooltip("Seconds the contraction takes to reach shrinkToHalfWidth. Must match GameTuning.shrinkSeconds. The mat keeps closing past that point at the same rate, exactly as in the game, so with the training scenes' 20 s timeout (8 + 12) nothing changes for an existing scene; a scene that raises the timeout gets a mat that closes to zero.")]
        public float shrinkSeconds = 12f;

        private float _elapsed;
        private float _startHalf;
        private float _appliedHalf;
        private float _nextShoveTime;
        private Agent_BipedBody _bodyA, _bodyB;
        /// TensorBoard keys for the two per-round stats below, built once.
        private string _preShrinkKey, _roundSecondsKey;

        /// Copies every rule this referee SHARES with the game from the tuning
        /// asset. The game is the ground truth: a brain should be fitted to the
        /// arena players actually see.
        ///
        /// Deliberately NOT copied, because they are training-only:
        ///   roundTimeoutSeconds  the episode bound; the game has no clock (0).
        ///   frictionRange        domain randomisation around the game's
        ///                        surfaceFriction (0.55 sits inside 0.5..1.1).
        ///   startHalfRange.x     how narrow a randomised round may open.
        ///   shoveImpulse, platformDifficulty   curriculum dials.
        ///   fallY, footOffMatY   only live with ringOutOnFloorContact off, and
        ///                        the asset does not carry them.
        ///
        /// `startHalfRange.y` IS derived: the widest randomised round is the full
        /// mat by definition, and a stale upper bound is exactly how this
        /// referee once randomised across mat the game does not have.
        private void ApplyTuning()
        {
            if (tuning == null) return;
            ringHalfWidth = tuning.ringHalfWidth;
            startHalfRange.y = ringHalfWidth;
            startHalfRange.x = Mathf.Min(startHalfRange.x, ringHalfWidth);
            // The opening stand-off. Still a curriculum dial — `spawn_gap_half`
            // overrides it per round in ResetRound — but its DEFAULT is the game's.
            spawnGapHalf = tuning.neutralGapHalf;
            tawaraBandWidth = tuning.tawaraBandWidth;
            tawaraFriction = tuning.tawaraFriction;
            shrinkStartSeconds = tuning.shrinkStartSeconds;
            shrinkToHalfWidth = tuning.shrinkToHalfWidth;
            shrinkSeconds = tuning.shrinkSeconds;
            ringOutOnFloorContact = tuning.ringOutOnFloorContact;
            touchDownLoses = tuning.touchDownLoses;
            tawaraHeight = tuning.tawaraHeight;
            _strikeImpulse = tuning.enableStrikeImpulse;
            _tachiaiStart = tuning.tachiaiStart;
            tachiaiGraceSeconds = tuning.tachiaiGraceSeconds;
            diveChancePerSecond = tuning.diveChancePerSecond;
            diveSpeed = tuning.diveSpeed;
        }

        private void Start()
        {
            // First, before anything below reads a rule number.
            ApplyTuning();
            if (wrestlerA == null || wrestlerB == null)
            {
                var agents = FindObjectsByType<Agent_Biped>();
                foreach (var a in agents)
                {
                    if (a.teamId == 0) wrestlerA = a; else wrestlerB = a;
                }
            }
            if (arena == null) arena = FindAnyObjectByType<Systems_SumoArena>();
            // Before ResetRound below, which reaches SetPlatformHalfWidth ->
            // EnsureTawaraBands: the band is rebuilt from these two numbers, so
            // writing them afterwards would leave the first round on whatever the
            // scene happened to serialize (0.7 on both sumo arenas, against the
            // game's 1.2). The slick rim is what turns "almost out" into "out",
            // so a brain trained without it has never felt the edge give way.
            if (arena != null)
            {
                arena.tawaraBandWidth = tawaraBandWidth;
                arena.tawaraFriction = tawaraFriction;
                arena.tawaraHeight = tawaraHeight;
            }
            // Strikes launch in training too, so a policy meets the same physics it
            // will fight under. Sensor_Impact.AnyImpact is a STATIC event, so one
            // instance serves every body in the scene — and a training scene holds
            // several referees, hence the scene-wide check rather than one each.
            if (_strikeImpulse && FindAnyObjectByType<Systems_StrikeImpulse>() == null)
            {
                new GameObject("StrikeImpulse").AddComponent<Systems_StrikeImpulse>();
            }

            wrestlerA.opponent = wrestlerB;
            wrestlerB.opponent = wrestlerA;
            wrestlerA.ringHalfWidth = ringHalfWidth;
            wrestlerB.ringHalfWidth = ringHalfWidth;
            // Must match Systems_GameMatchManager: the sumo stance shaping measures
            // foot height against this plane, and training is where that reward is
            // actually earned. Left unset it would read every foot as planted.
            wrestlerA.arenaGroundY = transform.position.y;
            wrestlerB.arenaGroundY = transform.position.y;
            wrestlerA.arenaCenterX = transform.position.x;
            wrestlerB.arenaCenterX = transform.position.x;
            _bodyA = wrestlerA.GetComponent<Agent_BipedBody>();
            _bodyB = wrestlerB.GetComponent<Agent_BipedBody>();
            // Every ResetPose from here on (EndEpisode -> OnEpisodeBegin) is the crouch.
            _bodyA.startCrouched = _tachiaiStart;
            _bodyB.startCrouched = _tachiaiStart;
            _bodyA.beltGrips = tuning == null || tuning.beltGrips;
            _bodyB.beltGrips = tuning == null || tuning.beltGrips;
            _preShrinkKey = "Referee/" + wrestlerA.behaviorName + "/PreShrinkFinish";
            _roundSecondsKey = "Referee/" + wrestlerA.behaviorName + "/RoundSeconds";
            if (arena != null)
            {
                wrestlerA.BindArenaFloor(transform.position.y - FLOOR_MARGIN);
                wrestlerB.BindArenaFloor(transform.position.y - FLOOR_MARGIN);
            }
            _startHalf = ringHalfWidth;
            ResetRound();
        }

        private void FixedUpdate()
        {
            if (wrestlerA == null || wrestlerB == null) return;
            _elapsed += Time.fixedDeltaTime;

            // Curriculum perturbation shoves: random balance attacks keep the
            // recovery skill exercised in context; lessons fade them out.
            if (shoveImpulse > 0.5f && _elapsed >= _nextShoveTime)
            {
                var body = Random.value < 0.5f ? _bodyA : _bodyB;
                if (body != null)
                {
                    var dir = new Vector2(Random.Range(-1f, 1f), Random.Range(-0.1f, 0.35f)).normalized;
                    body.Chest.AddForce(dir * shoveImpulse, ForceMode2D.Impulse);
                }
                _nextShoveTime = _elapsed + Random.Range(3f, 7f);
            }

            TickShrinkingRing();
            Systems_Dive.Tick(ref _nextDiveCheck, _elapsed, wrestlerA, _bodyA, wrestlerB, _bodyB,
                              transform.position.x, _appliedHalf, diveChancePerSecond, diveSpeed);

            // Ring-out is the ONLY losing condition, in both referees (2026-08-26).
            bool aOut = Loses(wrestlerA);
            bool bOut = Loses(wrestlerB);

            if (aOut || bOut)
            {
                if (aOut && !bOut) EndRound(winner: wrestlerB, loser: wrestlerA);
                else if (bOut && !aOut) EndRound(winner: wrestlerA, loser: wrestlerB);
                else Draw(); // genuinely simultaneous — call it a draw
            }
            else if (_elapsed >= roundTimeoutSeconds)
            {
                Draw(timedOut: true);
            }
        }

        /// Hands both fighters the half-width of the mat they are ACTUALLY standing on.
        ///
        /// `Agent_Biped.ringHalfWidth` feeds the three mat observations, and it used to
        /// be written exactly once, in Start, to the configured 3.5. Everything that
        /// moved the real mat after that — the per-round randomisation in ResetRound
        /// (1.7..3.5) and the contraction in TickShrinkingRing (3.5 -> 1.8 and on
        /// toward zero) — moved the platform collider and left the agents' copy alone.
        ///
        /// Two independent consequences, and both are the same class of defect as the
        /// world-absolute observation 0 that this project already paid five failed
        /// retrains for:
        ///
        ///   The policy could not perceive the shrink, which decides the fight. A
        ///   measured bracket ended 17 of 17 rounds by ring-out with 16 of them past
        ///   shrinkStartSeconds, so a fighter was choosing its footing against 3.5 m
        ///   of mat while standing on a fraction of it.
        ///
        ///   The `platform_difficulty` curriculum was inert. Its stated purpose is to
        ///   teach edge distance "across SCALES instead of letting the policy memorise
        ///   one mat width", and the one thing it varies is the number the observation
        ///   was NOT reading.
        ///
        /// Called from both places that move the mat, so there is no path that resizes
        /// the platform without telling the fighters. `Systems_GameMatchManager` does
        /// the same thing through its own TickShrinkingRing — a losing condition has to
        /// look identical in both referees, and the mat edge is now the only one.
        private void PublishRingHalfWidth(float halfWidth)
        {
            if (wrestlerA != null) wrestlerA.ringHalfWidth = halfWidth;
            if (wrestlerB != null) wrestlerB.ringHalfWidth = halfWidth;
        }

        /// Closes the mat in as the round clock runs down, mirroring
        /// Systems_GameMatchManager.TickShrinkingRing so a policy trains against the
        /// arena it will actually fight on.
        ///
        /// Nothing here detects anything: Loses() is purely vertical (a foot below
        /// the mat surface) and SetPlatformHalfWidth moves the real platform
        /// collider, so withdrawing the floor produces an ordinary ring-out through
        /// the path that already exists. That is why this is a dozen lines and not
        /// a new losing condition.
        ///
        /// The one difference from the game referee is the proportional target: a
        /// training round randomizes its start width, so shrinking to a FIXED 1.8
        /// would be a no-op on any round that already started near it.
        private void TickShrinkingRing()
        {
            if (arena == null || shrinkStartSeconds <= 0f) return;

            float endHalf = ringHalfWidth > 0f
                ? shrinkToHalfWidth * (_startHalf / ringHalfWidth)
                : shrinkToHalfWidth;
            // Same curve as the game referee, by construction: one shared helper.
            float target = Systems_RingShrink.ShrinkTarget(_startHalf, endHalf, _elapsed,
                                                          shrinkStartSeconds, shrinkSeconds);

            // 1 cm of hysteresis: below that the contraction is invisible and only
            // costs a collider rebuild, every physics step, on every arena in a
            // scene that holds several.
            if (Mathf.Abs(target - _appliedHalf) < 0.01f) return;
            _appliedHalf = target;
            PublishRingHalfWidth(target);
            arena.SetPlatformHalfWidth(target);
            // The slick rim travels with the edge, or the bales stay out at the
            // original radius and the contracted mat has full grip up to a cliff.
            arena.EnsureTawaraBands(target);
        }

        private bool Loses(Agent_Biped w)
        {
            // Real sumo, mirrored in Systems_GameMatchManager: anything but a sole
            // on the clay, or a foot over the edge, and the bout is lost.
            if (touchDownLoses)
            {
                if (w.IsDown && _elapsed >= tachiaiGraceSeconds) return true;
                Agent_BipedBody feet = w == wrestlerA ? _bodyA : _bodyB;
                float edge = transform.position.y + footOffMatY;
                if (feet != null && (feet.FootNear.position.y < edge || feet.FootFar.position.y < edge)) return true;
            }
            // Stepping out, matching the deployed game exactly: a foot below the
            // mat surface has gone over the edge. Training previously used only
            // the torso test, so policies never learned that a stray foot is
            // fatal — the rules had silently diverged.
            if (ringOutOnFloorContact)
            {
                // Mirrors Systems_GameMatchManager: any part on the floor below, with
                // a torso backstop 2 m under that floor. fallY would trip on a body
                // merely lying on the floor, so it is not used in this mode.
                if (w.OnFloor) return true;
                float floorTop = arena != null && arena.FloorCollider != null
                    ? arena.FloorCollider.bounds.max.y
                    : transform.position.y - 1f;
                if (w.Torso.position.y < floorTop - 2f) return true;
            }
            else
            {
                Agent_BipedBody body = w == wrestlerA ? _bodyA : _bodyB;
                if (body != null)
                {
                    float limit = transform.position.y + footOffMatY;
                    if (body.FootNear != null && body.FootNear.position.y < limit) return true;
                    if (body.FootFar != null && body.FootFar.position.y < limit) return true;
                }
                if (w.Torso.position.y < fallY) return true;   // backstop: thrown clear
            }
            return false;
        }

        /// Two per-ROUND scalars for TensorBoard, so the `shrink_start` curriculum
        /// can be judged on what it is for.
        ///
        /// PreShrinkFinish is 1 when a round was won before the mat began to
        /// close and 0 otherwise (a draw counts as 0), so its windowed mean is
        /// the fraction of rounds the FIGHTERS decided rather than the floor. The
        /// same quantity measured 6% in the game (1 round in 17). ELO says whether
        /// a policy got better; this says whether it got better at the thing the
        /// curriculum is staging.
        ///
        /// Once per round, off the physics path, and two cached keys — nothing
        /// here allocates. It reads nothing back, so it cannot change a simulation.
        private void RecordRoundStats(bool decided)
        {
            if (!Academy.IsInitialized || _preShrinkKey == null) return;
            StatsRecorder stats = Academy.Instance.StatsRecorder;
            bool preShrink = decided && (shrinkStartSeconds <= 0f || _elapsed < shrinkStartSeconds);
            stats.Add(_preShrinkKey, preShrink ? 1f : 0f);
            stats.Add(_roundSecondsKey, _elapsed);
        }

        private void EndRound(Agent_Biped winner, Agent_Biped loser)
        {
            RecordRoundStats(decided: true);
            // For the graduation gate: only a WIN is a successful sumo episode.
            winner.NoteEpisodeOutcome(true);
            float bonus = 0f;
            if (winner.character != null && winner.character.signatureKimariteBonus > 0f && !string.IsNullOrWhiteSpace(winner.character.signatureKimarite))
            {
                Agent_BipedBody winBody = winner == wrestlerA ? _bodyA : _bodyB;
                float winnerHeight = winBody != null && winBody.Torso != null ? winBody.Torso.position.y - transform.position.y : 0.9f;
                float loserEdgeDist = Mathf.Abs(loser.TorsoX - transform.position.x);
                float towardLoser = Mathf.Sign(loser.TorsoX - winner.TorsoX);
                bool loserFellInward = loser.Torso != null && (loser.Torso.linearVelocity.x * towardLoser) < -0.25f;
                var outcome = loser.IsDown
                    ? Systems_GameMatchManager.RoundOutcome.Knockdown
                    : Systems_GameMatchManager.RoundOutcome.RingOut;
                var input = new Systems_Kimarite.Input(
                    outcome,
                    loserEdgeDist,
                    Mathf.Max(0.5f, _appliedHalf),
                    loser.IsDown,
                    secondsSinceContact: 0.1f,
                    lastContactWasArms: false,
                    lastContactSpeed: loser.Torso != null ? Mathf.Abs(loser.Torso.linearVelocity.x) : 0f,
                    winnerTorsoHeight: winnerHeight,
                    loserFellInward: loserFellInward);
                Systems_Kimarite.Result kim = Systems_Kimarite.Classify(in input);
                bonus = Reward_SumoObjective.ComputeKimariteBonus(winner.character.signatureKimarite, kim, winner.character.signatureKimariteBonus);
            }
            winner.AddReward(1f + bonus);
            loser.AddReward(-1f);
            winner.EndEpisode();
            loser.EndEpisode();
            ResetRound();
        }

        private void Draw(bool timedOut = false)
        {
            RecordRoundStats(decided: false);
            // With no shrinking mat, standing apart until the bell was free: measured
            // 2026-10-05, the 1.75M-step Matt brain stood 1.2 m from its mirror for
            // 55 s without engaging. A stalemate now costs both fighters.
            if (timedOut)
            {
                wrestlerA.AddReward(-timeoutPenalty);
                wrestlerB.AddReward(-timeoutPenalty);
            }
            // Interrupted (not terminal) so value bootstrapping stays correct.
            wrestlerA.EpisodeInterrupted();
            wrestlerB.EpisodeInterrupted();
            ResetRound();
        }

        private void ResetRound()
        {
            _elapsed = 0f;
            _nextDiveCheck = tachiaiGraceSeconds;
            _nextShoveTime = Random.Range(2f, 5f);

            // Curriculum lessons override the dials each round.
            if (Academy.IsInitialized)
            {
                var ep = Academy.Instance.EnvironmentParameters;
                spawnGapHalf = ep.GetWithDefault("spawn_gap_half", spawnGapHalf);
                shoveImpulse = ep.GetWithDefault("shove_impulse", shoveImpulse);
                platformDifficulty = ep.GetWithDefault("platform_difficulty", platformDifficulty);
                // When the mat starts closing, in seconds. Absent from a config,
                // this returns the value already here — GameTuning's, via
                // ApplyTuning — so every existing config trains exactly what it
                // always did. Read per ROUND, never mid-round: TickShrinkingRing
                // compares against it every step, and a schedule that moved under
                // a round in progress would jump the mat.
                shrinkStartSeconds = ep.GetWithDefault("shrink_start", shrinkStartSeconds);
                edgeStartChance = Mathf.Clamp01(ep.GetWithDefault("edge_start_chance", edgeStartChance));
                staminaStartMin = Mathf.Clamp01(ep.GetWithDefault("stamina_start_min", staminaStartMin));
            }

            float cx = transform.position.x;
            float offset = 0f;
            if (edgeStartChance > 0f && Random.value < edgeStartChance)
            {
                float sign = Random.value < 0.5f ? -1f : 1f;
                float safeShift = Mathf.Max(0f, Mathf.Max(0.5f, _startHalf) - spawnGapHalf - 0.35f);
                offset = sign * safeShift;
            }
            if (wrestlerA != null)
                wrestlerA.transform.position = new Vector3(cx + offset - spawnGapHalf, 0f, 0f);
            if (wrestlerB != null)
                wrestlerB.transform.position = new Vector3(cx + offset + spawnGapHalf, 0f, 0f);

            float d = Mathf.Clamp01(platformDifficulty);
            if (randomizeRounds && d > 0f)
            {
                float minStart = Mathf.Lerp(ringHalfWidth, startHalfRange.x, d);
                _startHalf = Random.Range(minStart, startHalfRange.y);
                float frLo = Mathf.Lerp(0.9f, frictionRange.x, d);
                float frHi = Mathf.Lerp(0.9f, frictionRange.y, d);
                if (arena != null) arena.SetSurfaceFriction(Random.Range(frLo, frHi));
            }
            else
            {
                _startHalf = ringHalfWidth;
                if (arena != null) arena.SetSurfaceFriction(0.9f);
            }
            if (arena != null) arena.SetPlatformHalfWidth(_startHalf);
            // Reset AFTER the width is applied, so the first TickShrinkingRing of
            // the new round compares against the width the round actually opens on.
            // Left stale, a round following a fully-shrunk one sees its target as
            // already applied and the mat never re-opens.
            _appliedHalf = _startHalf;
            // The agents have to be told the round opened on a different mat, or the
            // randomisation above is invisible to them and `platform_difficulty`
            // teaches nothing. See PublishRingHalfWidth.
            PublishRingHalfWidth(_startHalf);

            // Optional late-bout fatigue curriculum (#18). Default 1.0 leaves both fresh.
            if (staminaStartMin < 0.999f)
            {
                float startStamina = Random.Range(staminaStartMin, 1f);
                if (_bodyA != null) _bodyA.SetStartingStamina(startStamina);
                if (_bodyB != null) _bodyB.SetStartingStamina(startStamina);
            }
        }
    }
}
