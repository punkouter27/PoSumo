using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace PoSumo
{
    public sealed partial class Agent_BipedBody : MonoBehaviour
    {

        public void ApplyMotor(int jointIndex, float action)
        {
            // A limp body ignores motor commands outright. Without this the
            // agent's own zeroed-action path keeps writing full maxMotorTorque
            // back every decision step, which silently un-limps the ragdoll.
            if (IsLimp) return;

            var joint = Joints[jointIndex];
            // Detached limbs have no joint to drive. The agent still emits 13
            // actions every step — the action space is fixed — so this is the
            // only place that absorbs the missing one.
            if (joint == null) return;
            var m = joint.motor;
            // Slew-limited, not written straight through: see MOTOR_REVERSAL_SECONDS.
            // The clamp is on the COMMAND, so the joint can still be driven to full
            // speed - it just cannot get there, or reverse, instantly.
            float desiredSpeed = Mathf.Clamp(action, -1f, 1f) * _maxSpeed[jointIndex] * facingSign;
            float maxDelta = 2f * _maxSpeed[jointIndex] * Time.fixedDeltaTime / MOTOR_REVERSAL_SECONDS;
            _motorSpeedCmd[jointIndex] = Mathf.MoveTowards(_motorSpeedCmd[jointIndex], desiredSpeed, maxDelta);
            m.motorSpeed = _motorSpeedCmd[jointIndex];

            // FORCE-VELOCITY (Hill). A HingeJoint2D motor is an ideal servo: left
            // alone it delivers its FULL torque at any speed up to the target, so a
            // hip could push 300 N-m while already swinging at 400 deg/s. No muscle
            // does that — concentric force falls hyperbolically as the muscle
            // shortens faster and reaches zero at maximum shortening velocity.
            //
            // This is the physical version of what effortPenalty was reaching for
            // with a reward term: flailing at full speed now costs torque by
            // construction rather than by being fined for it afterwards.
            //
            // Hill's a/F0 = b/v0 = 0.25 is the classic value for mixed skeletal
            // muscle. Eccentric (motor fighting the joint's motion) is NOT reduced —
            // real muscle is ~1.5x stronger resisting a stretch than shortening —
            // so bracing against a shove keeps its full budget.
            float speedFrac = Mathf.Clamp01(Mathf.Abs(joint.jointSpeed) / Mathf.Max(1f, _maxSpeed[jointIndex]));
            bool concentric = joint.jointSpeed * m.motorSpeed > 0f;
            float fv = concentric ? (1f - speedFrac) / (1f + HILL_A_F0 * speedFrac * 4f) : ECCENTRIC_GAIN;
            // FATIGUE multiplies the budget rather than the command, so a tired
            // fighter still reaches for the same joint angles — it just cannot hold
            // them against as much load. Scaling motorSpeed instead would read as a
            // fighter that has decided to move slowly, which is a different thing.
            //
            // It stacks with the Hill term on purpose: force-velocity is how weak you
            // are RIGHT NOW because of how fast you are moving, fatigue is how weak
            // you are because of what you have already spent. Eccentric bracing keeps
            // its 1.5x gain but pays the same fatigue tax, so a fighter can be worn
            // down while holding a shove — which is exactly how a real bout is won.
            // ADRENALINE is a whole-body, game-layer multiplier (crowd momentum).
            // It sits here beside the Hill and fatigue terms rather than scaling
            // the ACTION, because scaling the action does nothing: ApplyMotor
            // clamps the command to [-1,1] before it reaches motorSpeed, so a
            // boost applied there is silently discarded while a cut is not.
            // Going through `target` also means it inherits the activation
            // dynamics below, so the crowd lifting a fighter ramps over ~50 ms
            // instead of stepping.
            float target = _maxTorque[jointIndex] * Mathf.Clamp(fv, 0f, ECCENTRIC_GAIN)
                           * StrengthFactor(jointIndex) * adrenaline;

            // ACTIVATION DYNAMICS. Muscle torque cannot step: it rises over ~50 ms
            // and falls over ~70 ms. At decision period 3 (60 ms) the policy could
            // otherwise invert a joint's entire torque between two decisions, which
            // is the other half of why the ragdolls snap rather than move.
            float tau = target > _appliedTorque[jointIndex] ? ACT_RISE_TAU : ACT_FALL_TAU;
            _appliedTorque[jointIndex] = Mathf.Lerp(_appliedTorque[jointIndex], target,
                                                    1f - Mathf.Exp(-Time.fixedDeltaTime / tau));

            m.maxMotorTorque = _appliedTorque[jointIndex];
            joint.motor = m;
        }

        /// Active 50 Hz PD balance controller for human-controlled fighters in 1P/2P mode.
        /// Keeps the fighter calmly standing and balanced at match start, and adds a subtle
        /// forward/back lean + gentle footwork stride when the player holds Left or Right.
        public void DriveHumanBalancePose(float moveIntentX, bool brace, float stridePhase)
        {
            if (IsLimp || Joints == null || _maxSpeed == null || Torso == null || Chest == null) return;

            // Facing-relative movement intent: +1 = forward toward opponent, -1 = backward.
            // Authentic sumo suri-ashi footwork: low, smooth sliding steps rather than high knees.
            float forwardIntent = Mathf.Clamp(moveIntentX, -1f, 1f) * facingSign;
            float absMove = Mathf.Abs(forwardIntent);
            float stride = absMove > 0.05f ? Mathf.Sin(stridePhase) * 9f * absMove : 0f;
            float kneeLift = absMove > 0.05f ? Mathf.Cos(stridePhase) * 8f * absMove : 0f;

            // Calm centered stance when idle (CoM directly over midfoot, zero forward drift).
            float hipBase = brace ? -26f : -8f;
            float kneeBase = brace ? 42f : 16f;
            float ankleBase = -(hipBase + kneeBase); // keeps soles flat on the clay
            float spineLean = brace ? 3f : 0f;

            // Target facing-normalized joint angles (degrees) in JOINT_DEFS 0..12 order:
            //   0..2 hip/knee/ankle near · 3..5 hip/knee/ankle far · 6..8 spine · 9..12 arms
            DriveBalanceJoint(0, hipBase - stride, 7.5f);
            DriveBalanceJoint(1, kneeBase + Mathf.Max(0f, kneeLift), 7.5f);
            DriveBalanceJoint(2, ankleBase - Mathf.Max(0f, kneeLift) * 0.40f, 7.5f);
            DriveBalanceJoint(3, hipBase + stride, 7.5f);
            DriveBalanceJoint(4, kneeBase + Mathf.Max(0f, -kneeLift), 7.5f);
            DriveBalanceJoint(5, ankleBase - Mathf.Max(0f, -kneeLift) * 0.40f, 7.5f);
            DriveBalanceJoint(6, spineLean, 9.0f);
            DriveBalanceJoint(7, spineLean, 9.0f);
            DriveBalanceJoint(8, spineLean, 9.0f);
            DriveBalanceJoint(9, -28f - forwardIntent * 8f, 5.0f);
            DriveBalanceJoint(10, -48f, 5.0f);
            DriveBalanceJoint(11, -22f - forwardIntent * 8f, 5.0f);
            DriveBalanceJoint(12, -42f, 5.0f);

            // Smooth upright-keeping balance reflex across Pelvis, UpperBack & Chest using rb.rotation
            // directly (in Unity 2D, positive Z rotation is CCW = leaning left; right +X is negative Z).
            ApplyHumanUprightStabilizer(moveIntentX, 1.0f);
        }

        /// Light upright-keeping balance reflex across Pelvis, UpperBack & Chest without
        /// overriding any of the 13 joint motors — used at full strength by the fallback PD pose
        /// and at gentle strength alongside the trained neural PlayerPilot.onnx brain so narrower
        /// fighters stay stable on lower-friction arena clay while their 13 muscles step naturally.
        public void ApplyHumanUprightStabilizer(float moveIntentX, float strength = 1.0f)
        {
            if (IsLimp || Torso == null || Chest == null || strength <= 0f) return;
            float targetRotDeg = -Mathf.Clamp(moveIntentX, -1f, 1f) * 1.5f;
            float s = Mathf.Clamp(strength, 0f, 1.5f) * massScale;
            ApplyUprightBalanceTorque(Torso, targetRotDeg, 300f * s, 52f * s);
            if (Parts != null && Parts.Length > 8 && Parts[8] != null)
            {
                ApplyUprightBalanceTorque(Parts[8], targetRotDeg, 120f * s, 24f * s);
            }
            ApplyUprightBalanceTorque(Chest, targetRotDeg, 260f * s, 44f * s);
        }

        /// Biomechanical anti-L-sit & anti-slump guard for PlayerPilot.onnx:
        ///   - Does nothing while the fighter walks tall with feet underneath hips (pure neural muscles).
        ///   - Intervenes immediately if hips sag (< 0.88m), feet drift ahead of the pelvis
        ///     (comBehindFeet > 0.14m), or a leg locks straight out in front (hip < -24 deg, knee < 22 deg),
        ///     tucking the feet cleanly back underneath the hips so the fighter can never sit down
        ///     into an L-sit (zero upward anti-gravity force).
        public void GuardHumanLegPosture(float hipHeightAboveGround, float moveIntentX)
        {
            if (IsLimp || Joints == null || _maxSpeed == null || Torso == null
                || FootNear == null || FootFar == null) return;

            float midFootX = (FootNear.position.x + FootFar.position.x) * 0.5f;
            // Positive when feet are out in front of pelvis (about to sit back onto butt);
            // negative when feet trail far behind pelvis (about to pitch forward onto knees).
            float feetAheadOfHips = (midFootX - Torso.position.x) * facingSign;

            bool lowHips = hipHeightAboveGround < 0.88f;
            bool sittingBack = feetAheadOfHips > 0.14f;
            bool pitchingForward = feetAheadOfHips < -0.18f;

            float hipNear = Joints[0] != null ? Joints[0].jointAngle * facingSign : 0f;
            float kneeNear = Joints[1] != null ? Joints[1].jointAngle * facingSign : 0f;
            float hipFar = Joints[3] != null ? Joints[3].jointAngle * facingSign : 0f;
            float kneeFar = Joints[4] != null ? Joints[4].jointAngle * facingSign : 0f;
            bool lSitNear = hipNear < -24f && kneeNear < 22f;
            bool lSitFar = hipFar < -24f && kneeFar < 22f;

            if (!lowHips && !sittingBack && !pitchingForward && !lSitNear && !lSitFar) return;

            float forwardIntent = Mathf.Clamp(moveIntentX, -1f, 1f) * facingSign;
            bool deepLow = hipHeightAboveGround < 0.72f;
            float hipTarget = deepLow ? -14f
                : pitchingForward ? -16f
                : (-8f - forwardIntent * 3f);
            float kneeTarget = deepLow ? 38f
                : sittingBack ? 28f
                : pitchingForward ? 24f
                : 22f;
            float ankleTarget = -(hipTarget + kneeTarget);

            if (lowHips || sittingBack || pitchingForward || lSitNear)
            {
                DriveBalanceJoint(0, hipTarget, 9.5f);
                DriveBalanceJoint(1, kneeTarget, 9.5f);
                DriveBalanceJoint(2, ankleTarget, 8.0f);
            }
            if (lowHips || sittingBack || pitchingForward || lSitFar)
            {
                DriveBalanceJoint(3, hipTarget, 9.5f);
                DriveBalanceJoint(4, kneeTarget, 9.5f);
                DriveBalanceJoint(5, ankleTarget, 8.0f);
            }
        }

        private void DriveBalanceJoint(int jointIndex, float targetFacingDeg, float kp = 5.0f)
        {
            if (jointIndex < 0 || jointIndex >= Joints.Length) return;
            HingeJoint2D joint = Joints[jointIndex];
            if (joint == null || !joint.enabled) return;

            float currentDeg = joint.jointAngle * facingSign;
            float speedDeg = joint.jointSpeed * facingSign;
            float error = targetFacingDeg - currentDeg;
            float cmd = Mathf.Clamp((error * kp - speedDeg * 0.30f) / Mathf.Max(1f, _maxSpeed[jointIndex]), -1f, 1f);
            ApplyMotor(jointIndex, cmd);
        }

        private static void ApplyUprightBalanceTorque(Rigidbody2D rb, float targetRotDeg, float gain, float damping)
        {
            if (rb == null || !rb.simulated) return;
            float upright = rb.transform.up.y;
            if (upright <= 0.20f) return;
            float errRad = Mathf.DeltaAngle(targetRotDeg, rb.rotation) * Mathf.Deg2Rad;
            float authority = Mathf.InverseLerp(0.20f, 0.90f, upright);
            float torque = (-errRad * gain - rb.angularVelocity * Mathf.Deg2Rad * damping) * authority;
            rb.AddTorque(torque);
        }

        /// Remaining strength at one joint, 1 = fresh down to 1-FATIGUE_DEPTH spent.
        /// Null-guarded because RestoreMotors can be reached from a body that has
        /// been built but never stepped.
        private float StrengthFactor(int jointIndex) =>
            _fatigue == null ? 1f : 1f - FATIGUE_DEPTH * _fatigue[jointIndex];

        /// Whole-body stamina, 1 = fresh and 0 = fully spent, averaged over the
        /// POWERED joints only. The unpowered toe hinges never load a motor, so
        /// including them would peg stamina near 2/15 of fresh forever.
        ///
        /// This is the number the agent observes and the HUD reads. It is a mean
        /// rather than a minimum because a single exhausted ankle is not the same
        /// as an exhausted fighter, and a minimum would make the signal jump around
        /// as different joints take turns being the worst.
        public float Stamina
        {
            get
            {
                if (_fatigue == null) return 1f;
                float sum = 0f;
                for (int jointIndex = 0; jointIndex < Agent_Biped.MotorCount; jointIndex++)
                {
                    sum += _fatigue[jointIndex];
                }
                return 1f - sum / Agent_Biped.MotorCount;
            }
        }

        /// Per-joint fatigue, 0 fresh .. 1 spent. Read by Systems_JointHeatmap at
        /// 10 Hz — the SAME array IntegrateFatigue maintains, so the heatmap adds
        /// no new state and cannot drift from what the motors actually apply.
        public float JointFatigue(int jointIndex)
        {
            if (_fatigue == null || jointIndex < 0 || jointIndex >= _fatigue.Length) return 0f;
            return _fatigue[jointIndex];
        }

        /// The load term IntegrateFatigue charged this step, 0..1 of the joint's
        /// torque budget. Isometric bracing is a near-zero action at a near-maximum
        /// value here, which is exactly the effort the heatmap exists to show.
        public float JointLoad01(int jointIndex)
        {
            if (IsLimp || Joints == null || jointIndex < 0 || jointIndex >= Joints.Length)
            {
                return 0f;
            }
            HingeJoint2D joint = Joints[jointIndex];
            if (joint == null || !joint.enabled || !joint.useMotor
                || _maxTorque == null || jointIndex >= _maxTorque.Length
                || _maxTorque[jointIndex] <= 0f)
            {
                return 0f;
            }
            return Mathf.Clamp01(Mathf.Abs(joint.GetMotorTorque(Time.fixedDeltaTime))
                                 / _maxTorque[jointIndex]);
        }

        /// JOINT_DEFS count and the part each joint DRIVES, so a consumer can map
        /// joint-level stress onto the rendered body without hardcoding indices
        /// the table has reordered before.
        public static int JointCount => JOINT_DEFS.Length;
        public static int JointChildPart(int jointIndex) => JOINT_DEFS[jointIndex].child;
        public static bool JointPowered(int jointIndex) => JOINT_DEFS[jointIndex].powered;

        /// The resting colour of one part's art renderer — exactly what Build()
        /// wrote: the garment colour where clothing covers the part, the team colour
        /// where it does not, times the part's tint. Systems_JointHeatmap restores
        /// FROM this, so it must agree with Build() or the heat ramp would strip a
        /// fighter's outfit every time it cleared.
        public Color PartBaseColor(int partIndex)
        {
            Color baseColor = PartColor(partIndex, out _);
            float tint = PART_DEFS[partIndex].tint;
            return new Color(baseColor.r * tint, baseColor.g * tint, baseColor.b * tint, 1f);
        }

        /// Colour and fabric for one PART_DEFS index — the single place that decides
        /// who wears what, called by Build() and by PartBaseColor so the two can
        /// never disagree.
        ///
        /// Index map (append-only; see PART_DEFS):
        ///   0 pelvis · 1/4 thighs · 2/5 shins · 3/6 feet · 7-9 trunk
        ///   10/12 upper arms · 11/13 forearms · 14/15 toes
        ///
        /// Coverage: jeans and sweatpants run to the ankle while shorts and the
        /// mawashi stop at the thigh; a short sleeve stops at the elbow and a long
        /// sleeve does not; every torso garment covers all three trunk segments;
        /// every foot garment covers feet and toes alike. Sleeves take the torso
        /// garment's weave, because a sleeve is the continuation of the shirt — a
        /// cardigan's arms are knitted, not jersey. The head is never clothed.
        private Color PartColor(int partIndex, out Agent_Fabric.Weave weave)
        {
            weave = Agent_Fabric.Weave.None;
            Agent_ClothingSpec spec = _clothing;
            if (spec == null)
            {
                return teamColor;
            }

            switch (partIndex)
            {
                case 0:   // pelvis
                case 1:   // thigh near
                case 4:   // thigh far
                    if (spec.legs != Agent_ClothingSpec.LegWear.None)
                    {
                        weave = LegWeave(spec.legs);
                        return GarmentColor(spec.legsColor);
                    }
                    break;

                case 2:   // shin near
                case 5:   // shin far
                    if (spec.legs == Agent_ClothingSpec.LegWear.Jeans ||
                        spec.legs == Agent_ClothingSpec.LegWear.Sweatpants)
                    {
                        weave = LegWeave(spec.legs);
                        return GarmentColor(spec.legsColor);
                    }
                    break;

                case 7:   // lower back
                case 8:   // upper back
                case 9:   // chest
                    if (spec.torso != Agent_ClothingSpec.TorsoWear.None)
                    {
                        weave = TorsoWeave(spec.torso);
                        return GarmentColor(spec.torsoColor);
                    }
                    break;

                case 10:  // upper arm near
                case 12:  // upper arm far
                    if (spec.arms != Agent_ClothingSpec.ArmWear.None)
                    {
                        weave = spec.torso != Agent_ClothingSpec.TorsoWear.None
                              ? TorsoWeave(spec.torso)
                              : Agent_Fabric.Weave.Jersey;
                        return GarmentColor(spec.armsColor);
                    }
                    break;

                case 11:  // forearm near
                case 13:  // forearm far
                    if (spec.arms == Agent_ClothingSpec.ArmWear.LongSleeve)
                    {
                        weave = spec.torso != Agent_ClothingSpec.TorsoWear.None
                              ? TorsoWeave(spec.torso)
                              : Agent_Fabric.Weave.Jersey;
                        return GarmentColor(spec.armsColor);
                    }
                    break;

                case 3:   // foot near
                case 6:   // foot far
                case 14:  // toe near
                case 15:  // toe far
                    if (spec.feet != Agent_ClothingSpec.FootWear.None)
                    {
                        weave = FootWeave(spec.feet);
                        return GarmentColor(spec.feetColor);
                    }
                    break;
            }
            return teamColor;
        }

        private static Agent_Fabric.Weave LegWeave(Agent_ClothingSpec.LegWear wear) =>
            wear == Agent_ClothingSpec.LegWear.Jeans ? Agent_Fabric.Weave.Denim :
            wear == Agent_ClothingSpec.LegWear.Sweatpants ? Agent_Fabric.Weave.Fleece :
            wear == Agent_ClothingSpec.LegWear.Shorts ? Agent_Fabric.Weave.Canvas :
            Agent_Fabric.Weave.Coarse;   // mawashi

        private static Agent_Fabric.Weave TorsoWeave(Agent_ClothingSpec.TorsoWear wear) =>
            wear == Agent_ClothingSpec.TorsoWear.Sweater ? Agent_Fabric.Weave.Wool :
            wear == Agent_ClothingSpec.TorsoWear.Singlet ? Agent_Fabric.Weave.Lycra :
            Agent_Fabric.Weave.Jersey;   // t-shirt and tank alike

        private static Agent_Fabric.Weave FootWeave(Agent_ClothingSpec.FootWear wear) =>
            wear == Agent_ClothingSpec.FootWear.Sneakers ? Agent_Fabric.Weave.Canvas :
            wear == Agent_ClothingSpec.FootWear.Boots ? Agent_Fabric.Weave.Leather :
            Agent_Fabric.Weave.Rib;      // socks

        /// Applies the mirror-match shift to a garment colour. Identity only — it is
        /// a no-op at the default 0, so a normal bout's outfit is byte-identical to
        /// the colour written on the character sheet.
        private Color GarmentColor(Color garment)
        {
            if (clothingMirrorShift == 0f)
            {
                return garment;
            }
            Color.RGBToHSV(garment, out float h, out float s, out float v);
            // Darkened as well as rotated: two greys differ in hue by nothing, and
            // the mirror problem this exists to solve was measured on fighters who
            // can both be wearing the same outfit.
            return Color.HSVToRGB(Mathf.Repeat(h + clothingMirrorShift, 1f),
                                  Mathf.Clamp01(s),
                                  Mathf.Clamp01(v * 0.78f));
        }

        /// Integrates one physics step of the fatigue model for every powered joint.
        ///
        /// Load is read from `GetMotorTorque`, the torque the solver ACTUALLY applied
        /// this step, not from the commanded action. That distinction is the whole
        /// point: bracing against a shove is a near-zero action holding a near-maximum
        /// torque, and any measure taken from the action vector would score that as
        /// resting. Isometric work is most of what a sumo bout is.
        private void IntegrateFatigue(float dt)
        {
            for (int jointIndex = 0; jointIndex < Agent_Biped.MotorCount; jointIndex++)
            {
                HingeJoint2D joint = Joints[jointIndex];
                // A limp body, a severed limb or a disabled joint is doing no work.
                // Falling through to the recovery branch (load 0) is correct for all
                // three — a torn-off arm should read as resting, not as straining.
                float load = 0f;
                if (!IsLimp && joint != null && joint.enabled && joint.useMotor
                    && _maxTorque[jointIndex] > 0f)
                {
                    load = Mathf.Clamp01(Mathf.Abs(joint.GetMotorTorque(dt))
                                         / _maxTorque[jointIndex]);
                }

                float f = _fatigue[jointIndex];
                float rest = 1f - f;
                // Explicit Euler is safe here because both rates are ~0.1/s against a
                // 0.02 s step — the per-step change is under 0.2% of the pool, orders
                // of magnitude inside the stability limit.
                float recoveryBonus = load < 0.10f ? 1.35f : 1.0f;
                f += (load * FATIGUE_RATE * fatigueRateMultiplier * rest - (1f - load) * RECOVERY_RATE * recoveryBonus * f) * dt;
                _fatigue[jointIndex] = Mathf.Clamp01(f);
            }
        }

        /// Clamp all body-part angular velocities against physics destabilization.
        public void ClampAngularVelocities()
        {
            for (int partIndex = 0; partIndex < Parts.Length; partIndex++)
                Parts[partIndex].angularVelocity =
                    Mathf.Clamp(Parts[partIndex].angularVelocity, -MAX_ANGULAR_VELOCITY, MAX_ANGULAR_VELOCITY);
        }

        // A destroyed HingeJoint2D throws on every read, and Agent_Biped's
        // observation loop calls both of these for all 13 joints every decision.
        // Reporting a detached joint as a neutral 0 keeps the 44-observation
        // vector the right SHAPE — which is what the brain contract requires —
        // and reads as "that joint is at rest", which is the closest honest
        // description of a limb lying on the clay.
        public float JointAngleNorm(int j)
        {
            HingeJoint2D joint = Joints[j];
            return joint == null ? 0f : joint.jointAngle * facingSign / 180f;
        }

        public float JointSpeedNorm(int j)
        {
            HingeJoint2D joint = Joints[j];
            return joint == null ? 0f : Mathf.Clamp(joint.jointSpeed * facingSign / 600f, -5f, 5f);
        }

        /// Applies the passive restoring torque to every joint.
        ///
        /// Runs every physics step, not every decision: the policy only acts once
        /// per DecisionPeriod (3 steps here), and passive tissue does not take
        /// turns. Equal and opposite on the connected body so the pair stays an
        /// internal force and cannot push the fighter around by itself.
        /// Peak restoring torque, in N·m, applied to the pelvis when the torso is
        /// fully on its side. Sized against the hip's 300 N·m budget: meaningful
        /// help, nowhere near enough to stand the body up on its own.
        private const float POSTURAL_ASSIST_TORQUE = 55f;

        /// Damping on the same axis, N·m per rad/s. Without it the assist is a
        /// spring with no loss and the torso oscillates instead of settling.
        private const float POSTURAL_ASSIST_DAMPING = 9f;

        /// Below this uprightness the assist fades out entirely. A fighter who has
        /// genuinely been thrown should STAY thrown — otherwise the aid quietly
        /// rewrites the ring-out and knockdown rules by righting a losing body, and
        /// the referee's IsDown test stops meaning anything.
        private const float POSTURAL_ASSIST_FLOOR = 0.15f;

        /// A postural reflex the policy cannot opt out of.
        ///
        /// WHY THIS IS PHYSICS AND NOT REWARD. Six runs have now tried to buy an
        /// upright gait with shaping — tall01-tall04, gait01, and obs01 — and the
        /// arithmetic in Reward_WalkObjective explains why they could not: in
        /// Mode.Walk a fall costs about -4 (the -1 terminal, which also discards
        /// that step's shaping, plus the forgone +3 graduation) while the entire
        /// per-step advantage of standing tall over crawling is 0.0063. Break-even
        /// is an extra fall probability of 0.16% per step. Crouching is simply
        /// CORRECT PLAY under that trade, and no coefficient changes it.
        ///
        /// So this does not pay the fighter to stand. It makes standing cheaper, by
        /// supplying part of the postural tone a real trunk has and this ragdoll
        /// does not. `docs/project-notes.md` nominates exactly this after gait01: "a stability
        /// aid the policy cannot opt out of (a torso-height constraint enforced in
        /// physics rather than paid for in reward)".
        ///
        /// TORQUE, NOT LIFT. An upward force would be anti-gravity — the body would
        /// read as floaty and, worse, would change how much force it takes to push
        /// one out of the ring, which is the core of the game. A restoring torque
        /// toward world-up adds no vertical energy; it only resists TIPPING, which
        /// is what a postural reflex actually does.
        ///
        /// This changes the dynamics every brain was fitted against, so it needs the
        /// usual short corrective pass at reduced learning rate — not a cold retrain.
        private void ApplyPosturalAssist()
        {
            if (Torso == null || !Torso.simulated)
            {
                return;
            }

            // +1 fully upright, 0 on its side, negative inverted.
            float upright = Torso.transform.up.y;
            if (upright <= POSTURAL_ASSIST_FLOOR)
            {
                return;
            }

            // Signed tilt from vertical, in radians, in the plane the game runs in.
            float tilt = Mathf.Atan2(Torso.transform.up.x, Torso.transform.up.y);

            // Scaled by how upright the body already is, so the aid is strongest for
            // a fighter who is nearly standing and vanishes for one who is going
            // down anyway. That keeps it a stabiliser rather than a righting reflex.
            float authority = Mathf.InverseLerp(POSTURAL_ASSIST_FLOOR, 1f, upright);

            float torque = (-tilt * POSTURAL_ASSIST_TORQUE
                            - Torso.angularVelocity * Mathf.Deg2Rad * POSTURAL_ASSIST_DAMPING)
                           * authority;
            Torso.AddTorque(torque);
        }

        private void FixedUpdate()
        {
            SampleFootLoad(FootNear, out FootDownNear, out FootLoadNear);
            SampleFootLoad(FootFar, out FootDownFar, out FootLoadFar);
            UpdateStaticKineticFootFriction();

            if (Joints == null || _passiveStiffness == null) return;

            // Fatigue integrates HERE, at 50 Hz, and not in ApplyMotor. ApplyMotor is
            // driven by OnActionReceived, which stops being called the moment the
            // referee cuts actions or the presentation layer takes the body — and a
            // fighter standing between rounds must still be recovering. Physics time,
            // not decision time, is what a muscle runs on.
            IntegrateFatigue(Time.fixedDeltaTime);
            ApplyPosturalAssist();
            ApplyPassiveNeckSpring();

            for (int jointIndex = 0; jointIndex < Joints.Length; jointIndex++)
            {
                HingeJoint2D joint = Joints[jointIndex];
                if (joint == null || !joint.enabled) continue;
                Rigidbody2D child = joint.attachedRigidbody;
                if (child == null || !child.simulated) continue;

                float torque = -(joint.jointAngle * _passiveStiffness[jointIndex]
                                 + joint.jointSpeed * _passiveDamping[jointIndex]);

                // End-range stiffening: slack in mid-range, very stiff approaching
                // the stop. Measured against how far into ITS OWN half-range the
                // joint is, so an asymmetric joint (hip, knee, ankle, elbow) stiffens
                // at the right place on each side rather than around zero.
                var lim = joint.limits;
                float span = joint.jointAngle >= 0f ? lim.max : lim.min;
                if (!Mathf.Approximately(span, 0f))
                {
                    float used = Mathf.Clamp01(joint.jointAngle / span);
                    if (used > END_RANGE_KNEE)
                    {
                        float over = (used - END_RANGE_KNEE) / (1f - END_RANGE_KNEE);
                        torque -= Mathf.Sign(joint.jointAngle) * over * over * over
                                  * END_RANGE_GAIN * Mathf.Abs(span) * _passiveStiffness[jointIndex];
                    }
                }

                child.AddTorque(torque);
                Rigidbody2D parent = joint.connectedBody;
                if (parent != null && parent.simulated)
                {
                    parent.AddTorque(-torque);
                }
            }
        }

        /// Opt-in static-vs-kinetic foot friction: high stiction when planted at low slip
        /// speed (1.05), lower dynamic slide friction once slipping (0.68).
        public void UpdateStaticKineticFootFriction()
        {
            if (!enableStaticKineticFootFriction) return;
            ApplyFootMaterialFriction(FootNear, FootDownNear, _footMatNear);
            ApplyFootMaterialFriction(FootFar, FootDownFar, _footMatFar);
        }

        public static float ComputeFootFriction(bool planted, float slipSpeedAbs)
        {
            if (!planted) return 0.90f;
            return slipSpeedAbs < 0.12f ? 1.05f : 0.68f;
        }

        private static void ApplyFootMaterialFriction(Rigidbody2D foot, bool planted, PhysicsMaterial2D mat)
        {
            if (foot == null || mat == null) return;
            float target = ComputeFootFriction(planted, Mathf.Abs(foot.linearVelocity.x));
            if (Mathf.Abs(mat.friction - target) > 0.01f)
            {
                mat.friction = target;
            }
        }

        /// Passive damped spring for the opt-in articulated neck joint.
        private void ApplyPassiveNeckSpring()
        {
            if (NeckJoint == null || !NeckJoint.enabled || HeadRigidbody == null || !HeadRigidbody.simulated) return;
            float torque = -(NeckJoint.jointAngle * 0.65f + NeckJoint.jointSpeed * 0.08f);
            HeadRigidbody.AddTorque(torque);
            if (Chest != null && Chest.simulated) Chest.AddTorque(-torque);
        }

        /// Swap the face sprite, aspect-fitting it into the HEAD HITBOX regardless
        /// of the source image size (mood images vary a few pixels each).
        ///
        /// Fitted to headDiameter on the sprite's LONGEST side, so the drawn face
        /// is inscribed in the circle that actually collides. It used to fit 0.39 m
        /// on the height alone: a square photo was therefore drawn 22% smaller than
        /// the 0.5 m hitbox around it — every fighter's head got hit through a ring
        /// of empty space — and a wide photo overflowed the hitbox the other way.
        /// Fitting the longest side makes both cases land inside the collider.
        ///
        /// **Known and deliberate: a photo head looks SMALLER than a fallback disc,
        /// and this is not a bug to fix in code (checked 2026-08-07).** The plain
        /// circle and the BOT disc are drawn at exactly `headDiameter` in both axes,
        /// so they ARE the collider silhouette — which is what the project's
        /// "drawn edge is the colliding edge" rule asks for. A photo is instead
        /// INSCRIBED in that circle by its longest side, so Nick's 1.33:1 image
        /// draws 0.5 m wide but only 0.375 m tall and reads visibly smaller beside
        /// Standard's full disc. Both paths are individually correct against the
        /// collider; the gap is inherent to fitting a non-square image into a
        /// circle. Fitting the SHORTEST side instead would just break the rule the
        /// other way, with the drawn face overhanging the hitbox. The only real fix
        /// is square-cropped face art, which is an asset task — do not re-open this
        /// one in code.
        public void SetHeadSprite(Sprite s)
        {
            if (HeadRenderer == null || s == null) return;
            HeadRenderer.sprite = s;
            HeadRenderer.color = Color.white;
            // The mask carries the same photo on the same transform, so blood
            // parented under HeadDecalAnchor is clipped to the drawn silhouette
            // instead of hanging over the transparent margin beside the face.
            // Re-assigned here because Systems_FaceMood swaps this sprite
            // constantly during a match and the mask has to follow it.
            if (HeadMask != null)
            {
                HeadMask.sprite = s;
            }
            // Rig geometry is right-facing; left-facing source art flips the
            // other way so every character looks where it is walking.
            HeadRenderer.flipX = _faceArtFacesLeft ? facingSign > 0 : facingSign < 0;
            // MEASURED 2026-08-26, so nobody re-derives it: the sprite importer
            // already TIGHT-TRIMS this art. Nick's texture is 576x433 but his
            // `textureRect` is (137, 0, 304, 409) — i.e. the transparent margin a
            // background-removed PNG carries is already gone by the time `s.bounds`
            // is read. An attempt to re-fit against the opaque pixel bounds was
            // tried here and reverted: it scans every pixel, needs read/write
            // textures, and returns ~(1,1) because the rect it scans is already the
            // trimmed one. `s.bounds` is the right thing to fit against.
            // Fit the SHORTEST side to headDiameter, not the longest.
            //
            // The hitbox is a CIRCLE of headDiameter and a face is not circular, so
            // one of the two axes must disagree with it. Fitting the LONGEST side —
            // what this did until 2026-08-26 — puts the whole head inside the
            // circle and leaves a ring of empty space on the short axis: measured on
            // Nick, a 0.382 m tall head inside a 0.500 m collider, so about 6 cm
            // above and below the drawn face still registered as a hit. That is the
            // "large space between collisions" this was reported as.
            //
            // Fitting the shortest side inverts which way the error falls: the head
            // now COVERS the circle, so contact never happens through visibly empty
            // space. The cost is the opposite error — the long axis overhangs the
            // hitbox (Nick's by about 1.35x), so two heads can appear to touch
            // slightly before they collide. That is the better error to have: a hit
            // that looks early reads as a graze, a hit through thin air reads as a
            // bug.
            //
            // The properly accurate fix is a CapsuleCollider2D on the head matching
            // the drawn ellipse, exactly as the limbs already have. It is not done
            // here because it changes the dynamics and needs a corrective training
            // pass; the four *_assist01 trunks now make that affordable if it is
            // ever wanted.
            Vector3 spriteSize = s.bounds.size;
            float shortestSide = Mathf.Max(0.0001f, Mathf.Min(spriteSize.x, spriteSize.y));
            HeadRenderer.transform.localScale =
                new Vector3(headDiameter / (shortestSide * _headCellW),
                            headDiameter / (shortestSide * _headCellH), 1f);
            _headFitScale = HeadRenderer.transform.localScale;
            HeadRenderer.transform.localRotation = Quaternion.identity;
        }

        private Vector3 _headFitScale = Vector3.one;

        /// Draws a PROCEDURAL expression over the current face sprite: a colour
        /// tint, a squash (sx wider, sy taller) and a head tilt in degrees, positive
        /// = chin UP. Used by Systems_FaceMood for any mood/level that has no real
        /// art. Call `SetHeadSprite` first; it resets all three.
        ///
        /// ART ONLY. The head hitbox is on its own child (see the HeadDecals note in
        /// Awake), so squashing or tilting the picture cannot change the physics.
        public void SetHeadExpression(Color tint, float squashX, float squashY, float tiltDegrees)
        {
            if (HeadRenderer == null) return;
            HeadRenderer.color = tint;
            HeadRenderer.transform.localScale = new Vector3(_headFitScale.x * squashX,
                                                            _headFitScale.y * squashY, 1f);
            // Positive tilt lifts the chin. The face points along +x * facingSign,
            // so lifting it is a counter-clockwise turn on a right-facing fighter
            // and clockwise on a left-facing one.
            HeadRenderer.transform.localRotation = Quaternion.Euler(0f, 0f, tiltDegrees * facingSign);
        }


        /// Per-foot ground contact and the normal force carried through it,
        /// normalised against body weight. Written every physics step from the
        /// feet's own contact lists.
        ///
        /// This exists because the policy is otherwise BLIND to the floor: the four
        /// "feet" slots in the observation vector are positions relative to the
        /// torso and nothing else, so a fighter cannot tell a planted foot from one
        /// in the air, nor feel how much of its weight is on each. A human has
        /// plantar pressure and Golgi tendon organs for exactly this, and driving
        /// off a surface you cannot feel is the hardest version of the problem.
        [System.NonSerialized] public float FootLoadNear, FootLoadFar;
        [System.NonSerialized] public bool FootDownNear, FootDownFar;

        private readonly ContactPoint2D[] _contactBuf = new ContactPoint2D[8];

        /// Samples one foot's contacts. Normal impulses are per-step, so dividing by
        /// fixedDeltaTime turns them back into a force before scaling by body weight.
        private void SampleFootLoad(Rigidbody2D foot, out bool down, out float load)
        {
            down = false;
            load = 0f;
            if (foot == null) return;
            int count = foot.GetContacts(_contactBuf);
            float sum = 0f;
            for (int i = 0; i < count; i++)
            {
                if (_contactBuf[i].normal.y <= 0.3f) continue;   // not a floor-ish contact
                down = true;
                sum += _contactBuf[i].normalImpulse;
            }
            if (!down) return;
            float weight = Mathf.Max(1f, TotalMass * 9.81f);
            load = Mathf.Clamp01(sum / Time.fixedDeltaTime / weight);
        }

        public Rigidbody2D FootNear => Parts[3];
        public Rigidbody2D FootFar => Parts[6];

        /// Mass multiplier for one segment, DERIVED FROM ITS SIZE.
        ///
        /// Weight follows geometry, which it did not until 2026-08-05: `widthScale`
        /// changed how wide the trunk was drawn and collided, `massScale` changed
        /// how heavy every part was, and nothing tied them together. A fighter could
        /// be built wide and light or narrow and heavy — physically incoherent in a
        /// game whose whole objective is shoving, because the shove is decided by
        /// mass while the player is looking at width. Nick was the proof: drawn at
        /// widthScale 0.82 but given massScale 0.72, he was 12% lighter than even his
        /// slim build implied, and went 0-24 lifetime.
        ///
        /// SQUARED, because widthScale is a transverse scale. The segment is a solid
        /// scaled in both horizontal axes while its LENGTH is fixed by Winter's
        /// anthropometry, so volume — and at constant density, mass — goes with the
        /// square. Using width linearly would under-weight a wide fighter by the
        /// same factor it over-weights a narrow one.
        ///
        /// Only TORSO parts take it, matching Build() (`IsTorsoPart` gates the width
        /// scaling too). That is anatomically right as well as consistent: extra
        /// bodyweight sits on the trunk, not in the shins.
        ///
        /// `massScale` survives as a pure DENSITY trim on top — bone-dense or doughy
        /// at the same size. It must be 1.0 unless that is deliberately what you
        /// want, or it silently re-introduces the decoupling this exists to remove.
        private float SegmentMassScale(string partName) =>
            massScale * (IsTorsoPart(partName) ? widthScale * widthScale : 1f);

        /// The four trunk segments — the only parts `Build` applies widthScale to,
        /// and therefore the only ones whose mass moves with it.
        ///
        /// Was a local function inside Build. Promoted to a member so the width
        /// scaling and the mass scaling read the SAME list: two copies of "which
        /// parts count as torso" is exactly how weight and size drift apart again.
        private static bool IsTorsoPart(string name) =>
            name == "Pelvis" || name == "LowerBack" || name == "UpperBack" || name == "Chest";

        /// Whole-body centre of mass, world space, from the live rigidbodies.
        /// Read by the balance observations; a plain loop, no allocation.
        public Vector2 CenterOfMass
        {
            get
            {
                Vector2 sum = Vector2.zero;
                float mass = 0f;
                for (int partIndex = 0; partIndex < Parts.Length; partIndex++)
                {
                    Rigidbody2D part = Parts[partIndex];
                    if (part == null || !part.simulated) continue;
                    sum += part.worldCenterOfMass * part.mass;
                    mass += part.mass;
                }
                return mass > 0f ? sum / mass : (Vector2)transform.position;
            }
        }

        /// Mass-weighted mean linear velocity of every part: the velocity of the
        /// centre of mass.
        public Vector2 CenterOfMassVelocity
        {
            get
            {
                Vector2 sum = Vector2.zero;
                float mass = 0f;
                for (int partIndex = 0; partIndex < Parts.Length; partIndex++)
                {
                    Rigidbody2D part = Parts[partIndex];
                    if (part == null || !part.simulated) continue;
                    sum += part.linearVelocity * part.mass;
                    mass += part.mass;
                }
                return mass > 0f ? sum / mass : Vector2.zero;
            }
        }

        // ---- Training-only physique randomisation (2026-11-10) ----------------
        //
        // Set by Agent_Biped from the mass_jitter / damping_jitter environment
        // parameters at the start of an episode. Both default to 0, and at 0 this
        // writes NOTHING — so the game, which never sets them, runs the exact body
        // it always did. A brain fitted to one exact mass table is fitted to a
        // body no player's phone is guaranteed to reproduce frame for frame; a
        // few percent of spread makes it fitted to a neighbourhood instead.
        private float[] _baseMass;
        private float[] _baseDamping;
        private bool _physiqueRandomised;

        /// Re-draws every part's mass within +/-massJitter and every joint's passive
        /// damping within +/-dampingJitter (fractions, e.g. 0.05 = 5%), always
        /// from the BUILT values so draws never compound across episodes. Both 0
        /// restores the built values once and then does nothing at all.
        public void RandomizePhysique(float massJitter, float dampingJitter)
        {
            if (Parts == null || _passiveDamping == null) return;
            massJitter = Mathf.Clamp(massJitter, 0f, 0.3f);
            dampingJitter = Mathf.Clamp(dampingJitter, 0f, 0.9f);
            if (massJitter <= 0f && dampingJitter <= 0f && !_physiqueRandomised) return;

            if (_baseMass == null)
            {
                _baseMass = new float[Parts.Length];
                for (int partIndex = 0; partIndex < Parts.Length; partIndex++)
                {
                    _baseMass[partIndex] = Parts[partIndex] != null ? Parts[partIndex].mass : 0f;
                }
                _baseDamping = (float[])_passiveDamping.Clone();
            }

            for (int partIndex = 0; partIndex < Parts.Length; partIndex++)
            {
                if (Parts[partIndex] == null) continue;
                Parts[partIndex].mass = _baseMass[partIndex] * (1f + Random.Range(-massJitter, massJitter));
            }
            for (int jointIndex = 0; jointIndex < _passiveDamping.Length; jointIndex++)
            {
                _passiveDamping[jointIndex] = _baseDamping[jointIndex]
                                              * (1f + Random.Range(-dampingJitter, dampingJitter));
            }
            _physiqueRandomised = massJitter > 0f || dampingJitter > 0f;
        }

        /// Actual total, summed from the built bodies rather than assumed.
        ///
        /// Was `69.6f * massScale`, which stopped being true the moment mass became
        /// size-derived: the trunk is ~54.6% of the baseline, so a fighter at
        /// widthScale w now masses 69.6 * massScale * (0.546*w^2 + 0.454) and no
        /// single multiplier describes it. Reading the rigidbodies cannot drift.
        public float TotalMass
        {
            get
            {
                if (Parts == null) return 69.6f * massScale;
                float total = 0f;
                for (int partIndex = 0; partIndex < Parts.Length; partIndex++)
                {
                    if (Parts[partIndex] != null) total += Parts[partIndex].mass;
                }
                if (HeadRigidbody != null) total += HeadRigidbody.mass;
                return total;
            }
        }
    }
}
