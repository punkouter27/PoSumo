using UnityEngine;

namespace PoSumo
{
    /// Sumo-school objective and penalty provider: everything that shapes a fighter
    /// inside a refereed bout.
    ///
    /// SHAPING ONLY. The ±1 for winning or losing a round is assigned by
    /// `Systems_SumoMatchManager`, and no terminal is decided here — this class
    /// returns a number and cannot end an episode.
    ///
    /// Every coefficient comes from the character sheet, which is what lets Nick be
    /// a light mobile fighter and Kim a planted anchor without a line of per-fighter
    /// code. The defaults below are the constants this branch used before the
    /// coefficients became per-character, so an unassigned character trains exactly
    /// what it always did.
    public sealed class Reward_SumoObjective
    {
        /// Stance saturates here, roughly a shoulder-and-a-half. Past this, wider is
        /// not better.
        private const float SUMO_STANCE_WIDTH = 0.55f;
        /// Height below which a foot counts as planted, measured from the mat.
        private const float PLANTED_HEIGHT = 0.12f;
        /// Torso height at which the hips-low term saturates, and the span over
        /// which it ramps.
        private const float HIPS_HIGH_Y = 0.95f, HIPS_SPAN = 0.3f;
        /// Uprightness above which a fighter counts as still on its feet.
        private const float ON_FEET_UPRIGHT = 0.6f;
        /// Reward per m/s of upward torso velocity while down. Not per-character:
        /// it is a nudge out of a failure state, not a style.
        private const float RISE_VELOCITY_REWARD = 0.0005f;

        private float _rUpright = 0.0005f, _rClosing = 0.0006f, _rLunge = 0.001f;
        private float _lungeThresh = 1.5f;
        private float _rImpact = 0.01f, _impactCap = 8f, _rKnee = 0.0004f, _rHips = 0.0003f;
        private float _rCadence = 0.0015f, _rRise = 0.02f, _pJerk = 0.0003f;
        private float _bendFloor = 0.3f;
        private float _pEffort = 0.0015f, _rStance = 0.0009f;
        private float _rDrive = 0f;
        private float _rEdgeBrace = 0f;
        private float _pSlip = 0f, _pJerk2 = 0f;
        private float _pJointTorque = 0f, _pJointVelocity = 0f, _pActionRate = 0f;
        private float _rReversal = 0f, _rRimReversal = 0f, _rLeverage = 0f;

        /// Rim window for territorial reversal shaping (matches PolicyDirector.EDGE_ENTER_METRES).
        private const float RIM_REVERSAL_RANGE = 0.85f;
        /// Maximum vertical height advantage (m) that saturates the leverage reward.
        private const float LEVERAGE_SPAN = 0.25f;

        /// Edge-brace window: within this many metres of the rim behind, metres.
        /// Checked against the quantity's range — it runs 2.275 -> 0 on every bout
        /// that reaches the rim, so the ramp is occupied by every ring-out finish
        /// (shaping trap 1: a term saturated outside the observed range is absent).
        private const float EDGE_BRACE_RANGE = 0.4f;
        /// Foot slide, m/s, at which a planted foot stops counting as braced.
        private const float EDGE_SLIP_LIMIT = 0.2f;
        /// Backward torso speed, m/s, above which the fighter is yielding, not bracing.
        private const float EDGE_YIELD_SPEED = 0.05f;

        public void Configure(Agent_CharacterDefinition character)
        {
            if (character == null) return;
            _rUpright = character.uprightReward;
            _rClosing = character.closingReward;
            _rLunge = character.lungeBonus;
            _lungeThresh = character.lungeThreshold;
            _rImpact = character.impactReward;
            _impactCap = character.impactCap;
            _rKnee = character.kneeBendReward;
            _rHips = character.hipsLowReward;
            _rCadence = character.cadenceReward;
            _rRise = character.riseReward;
            _pJerk = character.jerkPenalty;
            _pEffort = character.effortPenalty;
            _rStance = character.stanceReward;
            _rDrive = character.driveReward;
            _rEdgeBrace = SheetEdgeBraceReward = character.edgeBraceReward;
            _bendFloor = character.straightLegEarnFraction;
            _pSlip = character.slipPenalty;
            _pJerk2 = character.jerk2Penalty;
            SheetSlipPenalty = _pSlip;
            SheetJerk2Penalty = _pJerk2;
            _pJointTorque = SheetJointTorquePenalty = character.jointTorquePenalty;
            _pJointVelocity = SheetJointVelocityPenalty = character.jointVelocityPenalty;
            _pActionRate = SheetActionRatePenalty = character.actionRatePenalty;
            _rReversal = SheetReversalReward = character.reversalReward;
            _rRimReversal = SheetRimReversalReward = character.rimReversalReward;
            _rLeverage = SheetLeverageReward = character.leverageReward;
        }

        /// Training-run overrides for the three next-gen cleverness rewards.
        public void OverrideCleverRewards(float reversal, float rimReversal, float leverage)
        {
            _rReversal = reversal;
            _rRimReversal = rimReversal;
            _rLeverage = leverage;
        }

        public float SheetReversalReward { get; private set; }
        public float SheetRimReversalReward { get; private set; }
        public float SheetLeverageReward { get; private set; }
        public float SheetEdgeBraceReward { get; private set; }

        public void OverrideEdgeBrace(float edgeBrace)
        {
            _rEdgeBrace = edgeBrace;
        }

        /// Pure terminal bonus evaluator for winning via a fighter's signature kimarite.
        public static float ComputeKimariteBonus(string signatureName, Systems_Kimarite.Result result, float bonus)
        {
            if (bonus <= 0f || !result.IsTechnique || string.IsNullOrWhiteSpace(signatureName)) return 0f;
            return string.Equals(signatureName.Trim(), result.Name, System.StringComparison.OrdinalIgnoreCase)
                ? bonus
                : 0f;
        }

        /// Training-run overrides for the three Po Game Standard penalties, read per
        /// episode by Agent_Biped from the joint_torque_penalty /
        /// joint_velocity_penalty / action_rate_penalty environment parameters.
        public void OverridePenalties(float jointTorque, float jointVelocity, float actionRate)
        {
            _pJointTorque = jointTorque;
            _pJointVelocity = jointVelocity;
            _pActionRate = actionRate;
        }

        public float SheetJointTorquePenalty { get; private set; }
        public float SheetJointVelocityPenalty { get; private set; }
        public float SheetActionRatePenalty { get; private set; }

        /// Training-run overrides for the two smoothness costs, read per episode
        /// by Agent_Biped from the slip_penalty / jerk2_penalty environment
        /// parameters. The character sheet value is the default, so a config that
        /// does not name them trains exactly what it always did.
        public void OverrideSmoothness(float slipPenalty, float jerk2Penalty)
        {
            _pSlip = slipPenalty;
            _pJerk2 = jerk2Penalty;
        }

        public float SheetSlipPenalty { get; private set; }

        /// Running sums of what each penalty term charged (each a negative reward, its
        /// own weight already applied) since the last ResetPenaltyTotals: the four Po
        /// Game Standard terms plus the older effort (command^2), jerk (L1 command
        /// change) and jerk2 (second difference). A plain struct field: no allocation
        /// in the hot path.
        public struct PenaltyTotals
        {
            public float JointTorque, JointVelocity, ActionRate, Slip;
            public float Effort, Jerk, Jerk2;
            public int Steps;
        }

        public PenaltyTotals Penalties;

        /// The TensorBoard key of every penalty term, one per term.
        public static readonly string[] PenaltyStatKeys =
        {
            "Penalty/Effort", "Penalty/Jerk", "Penalty/Jerk2", "Penalty/FootSlip",
            "Penalty/JointTorque2", "Penalty/JointVelocity2", "Penalty/ActionRate2",
        };

        /// Hands each penalty term's mean per-step charge between two snapshots of
        /// Penalties (an episode's start and end) to `log`, each under its own key
        /// (PenaltyStatKeys). Returns how many terms it logged: 0 when no reward step
        /// ran in between. Agent_Biped sends these to the trainer's StatsRecorder.
        public static int PenaltyStats(in PenaltyTotals start, in PenaltyTotals end, System.Action<string, float> log)
        {
            int steps = end.Steps - start.Steps;
            if (steps <= 0) return 0;
            float n = steps;
            log(PenaltyStatKeys[0], (end.Effort - start.Effort) / n);
            log(PenaltyStatKeys[1], (end.Jerk - start.Jerk) / n);
            log(PenaltyStatKeys[2], (end.Jerk2 - start.Jerk2) / n);
            log(PenaltyStatKeys[3], (end.Slip - start.Slip) / n);
            log(PenaltyStatKeys[4], (end.JointTorque - start.JointTorque) / n);
            log(PenaltyStatKeys[5], (end.JointVelocity - start.JointVelocity) / n);
            log(PenaltyStatKeys[6], (end.ActionRate - start.ActionRate) / n);
            return PenaltyStatKeys.Length;
        }

        public void ResetPenaltyTotals() => Penalties = default;
        public float SheetJerk2Penalty { get; private set; }

        /// Torso-to-torso distance inside which a fighter is wrestling, metres.
        private const float ENGAGE_RANGE = 0.7f;
        /// Per-step reward at zero gap. Not on the character sheet: it is the
        /// floor of what sumo IS, not a style.
        private const float ENGAGE_REWARD = 0.001f;

        /// Summed shaping for one step. Term order is preserved exactly as it was
        /// when it lived inline in `Agent_Biped.OnActionReceived` — these are small
        /// floats accumulated at 50 Hz, and reordering them changes the arithmetic.
        public float Evaluate(Agent_BipedBody body, Reward_StepCadence cadence,
                              in Reward_Context ctx)
        {
            float total = 0f;
            // Straight legs earn only the floor fraction of the closing terms.
            float bendGate = _bendFloor + (1f - _bendFloor) * ctx.KneeBend;
            Vector2 tv = ctx.TorsoVelocity;

            total += ctx.Upright * _rUpright;

            if (ctx.HasOpponent)
            {
                float toward = Mathf.Sign(ctx.OpponentX - ctx.TorsoPosition.x);
                float closing = Reward_Context.San(tv.x) * toward;
                total += closing * _rClosing * bendGate;
                // CHEST TO CHEST. Closing above is a velocity, so it pays nothing to
                // two fighters already stopped a stride apart — which is where the
                // first Sumo01 brains parked, feet touching and torsos 1.2 m apart.
                // This pays for BEING inside wrestling range, rising as the gap
                // closes; at most ENGAGE_REWARD a step, about 1.0 over a 20 s bout.
                float gap = Mathf.Abs(ctx.OpponentX - ctx.TorsoPosition.x);
                total += Mathf.Clamp01(1f - gap / ENGAGE_RANGE) * ENGAGE_REWARD;
                // Lunge: explosive bursts toward the opponent pay extra.
                if (closing > _lungeThresh)
                {
                    total += (closing - _lungeThresh) * _rLunge * bendGate;
                }
            }

            // Impact reward: momentum actually delivered into the opponent. The
            // caller clears the accumulator after this returns.
            float impact = Mathf.Min(ctx.PendingImpact, _impactCap);
            if (impact > 0f)
            {
                total += impact * _rImpact;
            }

            if (!ctx.IsDown && ctx.Upright > ON_FEET_UPRIGHT)
            {
                total += ctx.KneeBend * _rKnee;
                total += HipsLowFactor(ctx) * _rHips;
                total += cadence.Evaluate(body, ctx.ArenaGroundY, _rCadence);
            }
            else if (ctx.IsDown)
            {
                // Getting back up mid-round pays (falls are not losses).
                total += Mathf.Max(0f, tv.y) * RISE_VELOCITY_REWARD;
                total += (Reward_Context.San(ctx.TorsoPosition.y) - ctx.LastTorsoY) * _rRise;
            }

            // SUSTAINED DRIVE. Every other term here pays for a collision — closing
            // speed, lunge, impact momentum — so the policy learned to hit rather
            // than to push, and measured push in contact was 71-500 N against a
            // human's sustained 350-700 N. Sumo is not a striking sport: it is won by
            // holding a load through the feet and walking the opponent backwards.
            //
            // Paid only when BOTH feet are carrying weight and the fighter is actually
            // moving toward the opponent, which is the one posture that cannot be
            // farmed by flailing.
            if (ctx.HasOpponent && body.FootDownNear && body.FootDownFar)
            {
                float toward = Mathf.Sign(ctx.OpponentX - ctx.TorsoPosition.x);
                float drive = Reward_Context.San(tv.x) * toward;
                if (drive > 0f)
                {
                    float grip = Mathf.Min(body.FootLoadNear, body.FootLoadFar);
                    // LIVE AS OF THE REBUILD01 GENERATION. `driveReward` was 0 on all
                    // five character sheets for the whole life of the project, so this
                    // line — the only term in the provider that pays for sumo's actual
                    // winning mechanic — had never contributed to any brain.
                    //
                    // It stayed at 0 because enabling it would have confounded a run
                    // that was also changing the observation vector. That reasoning
                    // held while there were warm-start trunks to protect; there are
                    // none now (Training/results is absent), so the vector change is a
                    // cold retrain regardless and the two are no longer separable by
                    // waiting. It is still worth isolating: the intended sequence is
                    // Rebuild01 with drive at 0, then a warm follow-up that turns it
                    // on ALONE, so a moved ELO attributes cleanly. See the per-fighter
                    // config headers.
                    total += drive * grip * _rDrive;
                }
            }

            // Sumo base: a wide, low, two-footed stance. Nothing rewarded this before,
            // and it showed — the fighters were measured mid-bout with the chest
            // 0.87 m above the mat at a 61-degree lean, and in another sample standing
            // on one foot with the other 0.48 m in the air. That is a collapse, not a
            // stance.
            total += StanceFactor(body, ctx) * _rStance;

            float jerkCost = -ctx.Jerk * _pJerk;
            Penalties.Jerk += jerkCost;
            total += jerkCost;

            // ONE torque cost, not two. There used to be an L1 term on top of this:
            //
            //     float useful = Clamp01(|tv.x| / USEFUL_SPEED);
            //     total += -ctx.Energy * _pEnergy * (1f - useful);
            //
            // charging the same quantity a second time on a different norm, and
            // gated so that it vanished whenever the fighter was moving fast. That
            // gate is the exact mechanism the quadratic term below was added to
            // undo — drive hard and the torque bill disappears — so the pair pulled
            // against each other, and tuning either one moved a net cost that was
            // the sum of both. Keeping the L1 term meant every fighter carried two
            // coefficients (`energyPenalty`, `effortPenalty`) for one effect.
            //
            // The quadratic is the one worth keeping, and it is not a coin toss:
            // an L1 cost has a constant gradient, so it shifts every action down
            // uniformly and a policy pays it off by being slightly less lazy
            // everywhere. A squared cost rises steeply toward the rails, which is
            // what actually discourages slamming a motor to full torque — and
            // slamming is what was measured, 7 to 12 of the 13 motors above |0.9|
            // with a mean magnitude of 0.75-0.91. It is also ungated, so full-power
            // flailing costs something even mid-charge.
            //
            // `energyPenalty` stays on the character sheet: Reward_WalkObjective
            // still uses it, ungated, where there is no second term to overlap with.
            float effortCost = -ctx.Effort * _pEffort;
            Penalties.Effort += effortCost;
            total += effortCost;

            // EDGE BRACE (2026-11-10). Appended LAST so no existing term's
            // accumulation order moves. 0 on every sheet that does not set it.
            total += EdgeBraceFactor(body, in ctx) * _rEdgeBrace;

            // SMOOTHNESS (2026-11-10), appended after everything else for the same
            // reason: 0 on every sheet, so no existing term's accumulation moves.
            // Slip charges a loaded foot that skates; Jerk2 charges the command's
            // second difference (a buzzing, alternating command).
            float slipCost = -ctx.Slip * _pSlip;
            Penalties.Slip += slipCost;
            total += slipCost;
            float jerk2Cost = -ctx.Jerk2 * _pJerk2;
            Penalties.Jerk2 += jerk2Cost;
            total += jerk2Cost;

            // PO GAME STANDARD PENALTIES (2026-11-20), appended last for the same
            // reason: 0 on every sheet, so a brain trained before them sees the same
            // reward. Joint torque^2 is the torque the solver ACTUALLY applied (not
            // the command), joint angular velocity^2 charges spinning limbs, and the
            // action rate is the SQUARED command change (Jerk above is its L1 cousin).
            // Each term is also summed on its own into Penalties, so a test (and the
            // diagnostics) can prove every one of them is actually charged.
            float torqueCost = -ctx.JointTorque2 * _pJointTorque;
            float velocityCost = -ctx.JointVelocity2 * _pJointVelocity;
            float actionRateCost = -ctx.ActionRate2 * _pActionRate;
            Penalties.JointTorque += torqueCost;
            Penalties.JointVelocity += velocityCost;
            Penalties.ActionRate += actionRateCost;
            Penalties.Steps++;
            total += torqueCost;
            total += velocityCost;
            total += actionRateCost;

            // NEXT-GEN CLEVERNESS SHAPING (appended last; 0 on every shipped sheet).
            if (_rReversal > 0f)
            {
                total += ReversalFactor(in ctx) * _rReversal;
            }
            if (_rRimReversal > 0f)
            {
                total += RimReversalFactor(in ctx) * _rRimReversal;
            }
            if (_rLeverage > 0f)
            {
                total += LeverageFactor(body, in ctx) * _rLeverage;
            }

            return total;
        }

        /// 0..1: rewards redirecting an opponent's forward momentum past or down while
        /// remaining upright inside wrestling range (hatakikomi / hikiotoshi intuition).
        public static float ReversalFactor(in Reward_Context ctx)
        {
            if (!ctx.HasOpponent || ctx.IsDown || ctx.Upright < ON_FEET_UPRIGHT) return 0f;
            float gap = Mathf.Abs(ctx.OpponentX - ctx.TorsoPosition.x);
            if (gap > ENGAGE_RANGE * 2f) return 0f;

            // Opponent moving toward us (positive) while losing posture (low uprightness or down).
            float towardSelf = Mathf.Sign(ctx.TorsoPosition.x - ctx.OpponentX);
            float oppChargeIn = Mathf.Clamp01(Reward_Context.San(ctx.OpponentVelX) * towardSelf / 2.5f);
            float oppVulnerability = ctx.OpponentIsDown ? 1f : Mathf.Clamp01(1f - Reward_Context.San(ctx.OpponentUpright));
            float selfControl = Mathf.Clamp01((ctx.Upright - ON_FEET_UPRIGHT) / (1f - ON_FEET_UPRIGHT));
            return selfControl * Mathf.Clamp01(oppVulnerability * (0.4f + 0.6f * oppChargeIn));
        }

        /// 0..1: rewards flipping territorial push advantage while pinned near the tawara rim.
        public static float RimReversalFactor(in Reward_Context ctx)
        {
            if (!ctx.HasOpponent || ctx.IsDown || ctx.EdgeBehind >= RIM_REVERSAL_RANGE) return 0f;
            float delta = Reward_Context.San(ctx.PushAdvantageDelta);
            if (delta <= 0f) return 0f;
            float nearRim = Mathf.Clamp01(1f - Mathf.Max(0f, ctx.EdgeBehind) / RIM_REVERSAL_RANGE);
            return nearRim * Mathf.Clamp01(delta * 20f);
        }

        /// 0..1: rewards staying lower than the opponent inside clinch range with both feet planted.
        public static float LeverageFactor(Agent_BipedBody body, in Reward_Context ctx)
        {
            if (!ctx.HasOpponent || ctx.IsDown || ctx.Upright < ON_FEET_UPRIGHT) return 0f;
            if (body != null && (!body.FootDownNear || !body.FootDownFar)) return 0f;
            float gap = Mathf.Abs(ctx.OpponentX - ctx.TorsoPosition.x);
            if (gap >= ENGAGE_RANGE) return 0f;
            float heightAdv = Reward_Context.San(ctx.OpponentY) - Reward_Context.San(ctx.TorsoPosition.y);
            if (heightAdv <= 0f) return 0f;
            return Mathf.Clamp01(heightAdv / LEVERAGE_SPAN);
        }

        /// 0..1: how well this fighter is holding his ground at the rim while being
        /// wrestled there. Rising toward the rim, but ONLY while (a) the opponent is
        /// in wrestling range, (b) both feet are planted and not sliding, and
        /// (c) the torso is not giving ground. Without (c) backing to the rim in a
        /// clinch would farm it; with it, the only way to earn it is to stop moving
        /// backwards — the bale stand real rikishi make. Bounded well under the
        /// ring-out terminal: at a 0.0006 coefficient a full 10 s stand is 0.3.
        private static float EdgeBraceFactor(Agent_BipedBody body, in Reward_Context ctx)
        {
            if (!ctx.HasOpponent || ctx.IsDown || ctx.EdgeBehind >= EDGE_BRACE_RANGE) return 0f;
            if (!body.FootDownNear || !body.FootDownFar) return 0f;
            float gap = Mathf.Abs(ctx.OpponentX - ctx.TorsoPosition.x);
            if (gap >= ENGAGE_RANGE) return 0f;

            float toward = Mathf.Sign(ctx.OpponentX - ctx.TorsoPosition.x);
            float backward = -Reward_Context.San(ctx.TorsoVelocity.x) * toward;
            if (backward > EDGE_YIELD_SPEED) return 0f;

            float slip = Mathf.Max(Mathf.Abs(Reward_Context.San(body.FootNear.linearVelocity.x)),
                                   Mathf.Abs(Reward_Context.San(body.FootFar.linearVelocity.x)));
            float still = Mathf.Clamp01(1f - slip / EDGE_SLIP_LIMIT);
            float nearRim = Mathf.Clamp01(1f - Mathf.Max(0f, ctx.EdgeBehind) / EDGE_BRACE_RANGE);
            return nearRim * still;
        }

        /// ARENA-RELATIVE, matching the planted-feet terms below.
        ///
        /// This read raw world `TorsoPosition.y` while `StanceFactor` ten lines down
        /// already subtracted `ArenaGroundY` — two height tests in one provider, in
        /// two different frames. It was not an active bug, because the sumo referees
        /// sit at y = 0 in every scene and the walk population uses the other
        /// provider entirely, so the subtraction was a no-op everywhere it ran.
        ///
        /// It is corrected anyway: `Systems_SumoMatchManager` writes `arenaGroundY`
        /// from its own transform, so the no-op holds only as long as nobody offsets
        /// a sumo arena — and the walk lane in these very scenes proves offsetting is
        /// something this project does. Silent, total (Clamp01 pins it at 1) and
        /// invisible in a log is the worst failure shape available here.
        private static float HipsLowFactor(in Reward_Context ctx) =>
            Mathf.Clamp01((HIPS_HIGH_Y - (Reward_Context.San(ctx.TorsoPosition.y) - ctx.ArenaGroundY))
                          / HIPS_SPAN);

        /// How much this looks like a sumo stance, 0..1: both feet planted, and
        /// planted APART. Multiplied by knee bend so it cannot be farmed by standing
        /// straight-legged with the feet spread.
        ///
        /// Ground contact is judged against the mat plane rather than a collision
        /// query so it costs nothing per step; a foot within ankle height of the
        /// surface is planted.
        private static float StanceFactor(Agent_BipedBody body, in Reward_Context ctx)
        {
            float nearY = Reward_Context.San(body.FootNear.position.y) - ctx.ArenaGroundY;
            float farY = Reward_Context.San(body.FootFar.position.y) - ctx.ArenaGroundY;
            float nearDown = Mathf.Clamp01(1f - nearY / PLANTED_HEIGHT);
            float farDown = Mathf.Clamp01(1f - farY / PLANTED_HEIGHT);
            // Product, not average: one foot planted is standing, not a stance.
            float grounded = nearDown * farDown;

            float spread = Mathf.Abs(Reward_Context.San(body.FootNear.position.x)
                                     - Reward_Context.San(body.FootFar.position.x));
            float wide = Mathf.Clamp01(spread / SUMO_STANCE_WIDTH);

            return grounded * wide * ctx.KneeBend;
        }
    }
}
