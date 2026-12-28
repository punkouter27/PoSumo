using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace PoSumo
{
    public sealed partial class Agent_BipedBody : MonoBehaviour
    {
        public void ResetPose()
        {
            // Fresh legs every episode. Carrying fatigue across the reset would make
            // an episode's difficulty depend on how hard the PREVIOUS one was fought,
            // which is a hidden non-stationary term in the reward — the agent would be
            // scored against a body whose capability it had no way to observe at t=0.
            // In the game this is the between-rounds rest; in training it is the only
            // thing that keeps episodes comparable to each other.
            //
            // Cleared BEFORE RestoreMotors, which now scales the torque it writes back
            // by StrengthFactor and would otherwise re-arm the body at last round's
            // exhaustion.
            if (_fatigue != null)
            {
                System.Array.Clear(_fatigue, 0, _fatigue.Length);
                // Between-round carry, GAME ONLY — see CaptureFatigueCarry. Seeded
                // here, after the clear and BEFORE RestoreMotors, for the same
                // reason the clear sits here: RestoreMotors scales the torque it
                // writes back by StrengthFactor, so fatigue written after it would
                // hand the body one step at a strength it does not have.
                //
                // `_hasFatigueCarry` is false unless the game referee set it, so a
                // training episode — and every game round at the default carry of
                // 0 — takes exactly the path it always did.
                if (_hasFatigueCarry)
                {
                    System.Array.Copy(_fatigueCarry, _fatigue, _fatigue.Length);
                }
            }
            // Same reasoning as fatigue: a slew-limited motor command is carried
            // state, so leaving last episode's value in place would start the new
            // one mid-swing and make its opening dynamics depend on how the previous
            // episode happened to end.
            if (_motorSpeedCmd != null)
            {
                System.Array.Clear(_motorSpeedCmd, 0, _motorSpeedCmd.Length);
            }
            RestoreMotors();   // a limp body from last round must drive again
            for (int partIndex = 0; partIndex < Parts.Length; partIndex++)
            {
                Parts[partIndex].transform.localPosition = _initialLocalPos[partIndex];
                Parts[partIndex].transform.localRotation = _initialLocalRot[partIndex];
                Parts[partIndex].linearVelocity = Vector2.zero;
                Parts[partIndex].angularVelocity = 0f;
            }
            if (HeadRigidbody != null)
            {
                HeadRigidbody.transform.localPosition = _initialHeadLocalPos;
                HeadRigidbody.transform.localRotation = _initialHeadLocalRot;
                HeadRigidbody.linearVelocity = Vector2.zero;
                HeadRigidbody.angularVelocity = 0f;
            }
            ReleaseGrips();
            if (startCrouched) ApplyCrouch();
            // Tiny random kick on the thighs so left/right symmetry breaks.
            foreach (var t in _thighs)
                t.angularVelocity = Random.Range(-12f, 12f);
            Physics2D.SyncTransforms();
        }

        /// Hands take the opponent's belt on contact — see Sensor_BeltGrip. Set by
        /// either referee from GameTuning.beltGrips.
        [System.NonSerialized] public bool beltGrips;
        private Sensor_BeltGrip[] _grips;

        private void ReleaseGrips()
        {
            EnsureGrips();
            for (int gripIndex = 0; gripIndex < _grips.Length; gripIndex++)
            {
                _grips[gripIndex].SuppressGrip = false;
                _grips[gripIndex].Release();
            }
        }

        private void EnsureGrips()
        {
            if (_grips == null) _grips = GetComponentsInChildren<Sensor_BeltGrip>();
        }

        /// Forearm rigidbodies (index 11 = near forearm, 13 = far forearm in PART_DEFS).
        public Rigidbody2D ForearmNear => Parts != null && Parts.Length > 11 ? Parts[11] : null;
        public Rigidbody2D ForearmFar => Parts != null && Parts.Length > 13 ? Parts[13] : null;

        /// True while the near/far hand currently holds the opponent's belt.
        public bool IsHoldingBeltNear
        {
            get
            {
                EnsureGrips();
                return _grips != null && _grips.Length > 0 && _grips[0] != null && _grips[0].IsHolding;
            }
        }

        public bool IsHoldingBeltFar
        {
            get
            {
                EnsureGrips();
                return _grips != null && _grips.Length > 1 && _grips[1] != null && _grips[1].IsHolding;
            }
        }

        public bool IsHoldingArmGrip
        {
            get
            {
                EnsureGrips();
                if (_grips == null) return false;
                for (int i = 0; i < _grips.Length; i++)
                {
                    if (_grips[i] != null && _grips[i].IsHolding && _grips[i].ActiveGripKind == Sensor_BeltGrip.GripKind.ArmControl)
                        return true;
                }
                return false;
            }
        }

        public bool HasInsideBeltGrip
        {
            get
            {
                EnsureGrips();
                if (_grips == null) return false;
                for (int i = 0; i < _grips.Length; i++)
                {
                    if (_grips[i] != null && _grips[i].IsHolding && _grips[i].ActiveGripKind == Sensor_BeltGrip.GripKind.BeltInside)
                        return true;
                }
                return false;
            }
        }

        public void SetEnhancedGrappling(bool enabled)
        {
            EnsureGrips();
            if (_grips == null) return;
            for (int i = 0; i < _grips.Length; i++)
            {
                if (_grips[i] != null) _grips[i].enableEnhancedGrappling = enabled;
            }
        }

        /// Releases any held mawashi/arm grips with a short cooldown without suppressing future grips.
        public void ReleaseAllGripsWithCooldown(float cooldownSeconds = 0.65f)
        {
            EnsureGrips();
            if (_grips == null) return;
            for (int i = 0; i < _grips.Length; i++)
            {
                if (_grips[i] != null)
                {
                    _grips[i].SuppressGrip = false;
                    _grips[i].ReleaseWithCooldown(cooldownSeconds);
                }
            }
        }

        /// Opt-in grip intent control (used only when Agent_Biped.beltGripActions is enabled).
        /// A false intent suppresses re-grabbing and releases any held mawashi with cooldown.
        public void SetBeltGripIntent(bool holdNear, bool holdFar, float releaseCooldown = 0.35f)
        {
            EnsureGrips();
            if (_grips == null) return;
            if (_grips.Length > 0 && _grips[0] != null)
            {
                _grips[0].SuppressGrip = !holdNear;
                if (!holdNear && _grips[0].IsHolding) _grips[0].ReleaseWithCooldown(releaseCooldown);
            }
            if (_grips.Length > 1 && _grips[1] != null)
            {
                _grips[1].SuppressGrip = !holdFar;
                if (!holdFar && _grips[1].IsHolding) _grips[1].ReleaseWithCooldown(releaseCooldown);
            }
        }

        /// Sets uniform starting stamina (1 = fresh, 0 = fully fatigued) for late-round curriculum training.
        public void SetStartingStamina(float stamina01)
        {
            if (_fatigue == null) return;
            float f = 1f - Mathf.Clamp01(stamina01);
            for (int jointIndex = 0; jointIndex < _fatigue.Length; jointIndex++)
            {
                _fatigue[jointIndex] = f;
            }
        }

        /// TACHIAI START. When set (by either referee, from GameTuning.tachiaiStart)
        /// ResetPose leaves the body in the shikiri crouch — squatting, trunk
        /// pitched forward, both fists on the clay — instead of standing.
        [System.NonSerialized] public bool startCrouched;

        // The crouch, as facing-normalised jointAngle targets in JOINT_DEFS order
        // (degrees; same sign convention as the limits in that table) plus the
        // pelvis pitch. Chosen so the feet stay FLAT (pitch - hip - knee - ankle = 0)
        // and the arms hang plumb (chest pitch - shoulder = 0). The fists no longer
        // reach the clay — see the note on the angles. Verified by measurement.
        private const float CROUCH_PELVIS_PITCH = -20f;
        private static readonly float[] CROUCH_ANGLES =
        {
            // Hip -90 / knee 90 / first spine joint 20, was -120 / 120 / 30
            // (2026-11-10). At the hip's -120 LIMIT with 90 deg of forward spine
            // pitch, the FK pose put the near thigh 4 cm into the chest and up to
            // 10 cm into the lower back, and the referee holds this pose FROZEN for
            // the whole countdown (Systems_PhysicsAudit SELF OVERLAP TIMING + a
            // frame probe). Chosen by sweeping hip x spine on a frozen body: this is
            // the deepest setting that clears every self pair (+1.5 cm on Velez,
            // the widest sheet at 1.33). The cost is the fists: ~35 cm above the
            // clay instead of ~6 — a sagittal body cannot fold that low without
            // the thigh passing through the trunk. Feet stay flat
            // (pitch - hip - knee - ankle = 0); spine joints are limited to 30.
            -90f, 90f, -20f,   -90f, 90f, -20f,       // hip, knee, ankle x2
            20f, 30f, 30f,                             // spine
            -110f, 0f,   -110f, 0f,                    // shoulder, elbow x2
            0f, 0f,                                    // toes
        };
        private Vector2[] _posePos;
        private float[] _poseRot;

        private static Vector2 Rotated(Vector2 v, float degrees)
        {
            float rad = degrees * Mathf.Deg2Rad, c = Mathf.Cos(rad), s = Mathf.Sin(rad);
            return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
        }

        /// Standing position of a part in the RIGHT-FACING root frame.
        private Vector2 StandPos(int part) =>
            new Vector2(_initialLocalPos[part].x * facingSign, _initialLocalPos[part].y);

        /// Forward kinematics down JOINT_DEFS (parents always precede children),
        /// done in the right-facing frame and mirrored on the way out. jointAngle
        /// is the NEGATIVE of the geometric rotation, hence the minus below.
        private void ApplyCrouch()
        {
            int n = Parts.Length;
            if (_posePos == null) { _posePos = new Vector2[n]; _poseRot = new float[n]; }
            var hip = new Vector2(JOINT_DEFS[0].ax, JOINT_DEFS[0].ay + SPAWN_CLEARANCE);
            _poseRot[0] = CROUCH_PELVIS_PITCH;
            _posePos[0] = hip + Rotated(StandPos(0) - hip, CROUCH_PELVIS_PITCH);
            for (int jointIndex = 0; jointIndex < JOINT_DEFS.Length; jointIndex++)
            {
                JointDef d = JOINT_DEFS[jointIndex];
                var anchor = new Vector2(d.ax, d.ay + SPAWN_CLEARANCE);
                Vector2 pivot = _posePos[d.parent] + Rotated(anchor - StandPos(d.parent), _poseRot[d.parent]);
                _poseRot[d.child] = _poseRot[d.parent] - CROUCH_ANGLES[jointIndex];
                _posePos[d.child] = pivot + Rotated(StandPos(d.child) - anchor, _poseRot[d.child]);
            }
            // Feet are flat by construction; put the near foot back where it stood.
            Vector2 shift = StandPos(3) - _posePos[3];
            for (int partIndex = 0; partIndex < n; partIndex++)
            {
                Vector2 p = _posePos[partIndex] + shift;
                Transform t = Parts[partIndex].transform;
                t.localPosition = new Vector3(p.x * facingSign, p.y, _initialLocalPos[partIndex].z);
                t.localRotation = _initialLocalRot[partIndex] * Quaternion.Euler(0f, 0f, _poseRot[partIndex] * facingSign);
            }
        }

        /// Throws the whole body in one direction: the same velocity change on every
        /// part, so it goes as one piece instead of being spun by a shove on a single
        /// segment. Used by the fighter's own lunge (Agent_Biped) and by Systems_Dive.
        public void Launch(float direction, float speed) => Launch(direction, speed, 0.2f);

        /// Variable-angle lunge overload (0.05 = low drive, 0.45 = high vault/leap).
        public void Launch(float direction, float speed, float lift)
        {
            float clampedLift = Mathf.Clamp(lift, 0.02f, 0.55f);
            var launch = new Vector2(direction * speed, speed * clampedLift);
            for (int partIndex = 0; partIndex < Parts.Length; partIndex++)
            {
                Parts[partIndex].AddForce(launch * Parts[partIndex].mass, ForceMode2D.Impulse);
            }
            if (HeadRigidbody != null && HeadRigidbody.simulated)
            {
                HeadRigidbody.AddForce(launch * HeadRigidbody.mass, ForceMode2D.Impulse);
            }
        }

        /// GET-UP TRAINING. Lays the standing pose flat on the clay — on its back or
        /// on its face — a few centimetres up so it settles rather than spawning
        /// inside the ground. Call straight after ResetPose.
        public void LieDown(bool faceUp)
        {
            // Turned about the root origin (between the feet). The widest part
            // reaches ~0.2 m from the body's axis, hence the lift.
            const float lift = 0.25f;
            float turn = (faceUp ? 90f : -90f) * facingSign;
            for (int partIndex = 0; partIndex < Parts.Length; partIndex++)
            {
                Vector3 stand = _initialLocalPos[partIndex];
                Vector2 flat = Rotated(new Vector2(stand.x, stand.y), turn);
                Transform t = Parts[partIndex].transform;
                t.localPosition = new Vector3(flat.x, flat.y + lift, stand.z);
                t.localRotation = _initialLocalRot[partIndex] * Quaternion.Euler(0f, 0f, turn);
            }
            Physics2D.SyncTransforms();
        }

        /// Fatigue to re-seed on the next ResetPose, per joint, and whether there
        /// is any. Allocated on first capture, so a body that never carries
        /// fatigue — every training agent — never owns the array.
        private float[] _fatigueCarry;
        private bool _hasFatigueCarry;

        /// Remember `fraction` of each joint's CURRENT fatigue, to be restored by
        /// every ResetPose until ClearFatigueCarry is called.
        ///
        /// Called by `Systems_GameMatchManager` at the end of a round that does
        /// not end the match (GameTuning.roundFatigueCarry). It is a standing
        /// seed rather than a one-shot because the round transition resets the
        /// pose more than once — EndEpisode -> OnEpisodeBegin -> ResetPose, then
        /// HoldUpright -> PoseNeutral -> ResetPose — and a value consumed by the
        /// first would be wiped by the second.
        ///
        /// NEVER call this from the training referee. Carrying fatigue across an
        /// ML-Agents episode boundary makes an episode's difficulty depend on how
        /// hard the previous one was fought — see the note at the top of
        /// ResetPose. A fraction of 0 or less clears the seed, which is today's
        /// behaviour.
        public void CaptureFatigueCarry(float fraction)
        {
            if (_fatigue == null || fraction <= 0f)
            {
                _hasFatigueCarry = false;
                return;
            }
            if (_fatigueCarry == null || _fatigueCarry.Length != _fatigue.Length)
            {
                _fatigueCarry = new float[_fatigue.Length];
            }
            float clamped = Mathf.Clamp01(fraction);
            for (int jointIndex = 0; jointIndex < _fatigue.Length; jointIndex++)
            {
                _fatigueCarry[jointIndex] = _fatigue[jointIndex] * clamped;
            }
            _hasFatigueCarry = true;
        }

        /// Drop the seed: the next ResetPose opens on fresh legs. The game
        /// referee calls this when a match is decided and when one is reset, so
        /// fatigue never crosses from one match into the next.
        public void ClearFatigueCarry()
        {
            _hasFatigueCarry = false;
        }

        /// True ragdoll: switch every joint motor OFF so the body goes limp and
        /// flops under gravity alone. Note that merely zeroing the action leaves
        /// the motors at full torque holding a zero-velocity target, which reads
        /// as rigid rather than lifeless — so this disables them outright.
        public void GoLimp()
        {
            if (IsLimp) return;
            IsLimp = true;
            ReleaseGrips();
            for (int jointIndex = 0; jointIndex < Joints.Length; jointIndex++)
            {
                HingeJoint2D joint = Joints[jointIndex];
                if (joint == null) continue;
                var motor = joint.motor;
                motor.motorSpeed = 0f;
                motor.maxMotorTorque = 0f;
                joint.motor = motor;
                joint.useMotor = false;
            }
        }

        /// Re-arm the motors after a limp. ApplyMotor writes torque back per
        /// joint, but useMotor stays false until it is turned on again here.
        public void RestoreMotors()
        {
            if (!IsLimp) return;
            IsLimp = false;
            for (int jointIndex = 0; jointIndex < Joints.Length; jointIndex++)
            {
                HingeJoint2D joint = Joints[jointIndex];
                if (joint == null) continue;
                joint.useMotor = true;
                var motor = joint.motor;
                // Fatigue-scaled, like every other write of maxMotorTorque. ApplyMotor
                // overwrites this on the next decision anyway, but a body restored
                // mid-round would otherwise get one free step at full strength.
                motor.maxMotorTorque = _maxTorque[jointIndex] * StrengthFactor(jointIndex);
                joint.motor = motor;
            }
        }

        /// True while the body is a limp ragdoll (motors disabled).
        public bool IsLimp { get; private set; }

        /// True once this joint has been torn off by Systems_BodyDamage. The joint
        /// component is destroyed, so every read of it must be guarded.
        ///
        /// Detachment is a GAME-LAYER effect only: Systems_BodyDamage is spawned by
        /// Systems_GameMatchManager, and training runs under Systems_SumoMatchManager,
        /// which never creates one. No policy has ever seen a missing limb, and none
        /// needs re-training because of this.
        public bool IsDetached(int jointIndex) =>
            _detached != null && jointIndex >= 0 && jointIndex < _detached.Length && _detached[jointIndex];

        private bool[] _detached;

        /// Is this part still connected to the pelvis through unbroken joints?
        ///
        /// Walks the JOINT_DEFS parent chain rather than testing one joint, because
        /// severing a hip orphans the shin and the foot too, not just the thigh.
        ///
        /// The referee needs this. Systems_GameMatchManager.OutOfRing loses the round
        /// when FootNear or FootFar drops below the mat surface — sound while the foot
        /// is load-bearing, but a SEVERED leg is debris that gets shoved around and
        /// will very likely slide off the edge. Without this test, tearing off a
        /// fighter's leg would hand the round away the instant that leg fell off the
        /// platform, which is the opposite of what the blow earned.
        public bool IsPartAttached(int partIndex)
        {
            if (_detached == null) return true;
            int current = partIndex;
            // Bounded: the chain can visit each joint at most once.
            for (int guard = 0; current != 0 && guard <= JOINT_DEFS.Length; guard++)
            {
                int j = JointIndexForChild(current);
                if (j < 0) return true;             // nothing feeds this part
                if (_detached[j]) return false;     // severed somewhere above
                current = JOINT_DEFS[j].parent;
            }
            return true;
        }

        /// The joint that attaches this part to its parent, or -1 for the pelvis
        /// (the root, which hangs from nothing). Public so callers can name a limb
        /// by its ROOT PART rather than memorising a joint index — the JOINT_DEFS
        /// order has been reordered before and hardcoded indices went stale silently.
        public static int JointIndexForChild(int childPart)
        {
            for (int jointDefIndex = 0; jointDefIndex < JOINT_DEFS.Length; jointDefIndex++)
            {
                if (JOINT_DEFS[jointDefIndex].child == childPart) return jointDefIndex;
            }
            return -1;
        }

        /// Feet still carrying the fighter. PART_DEFS indices 3 and 6.
        public bool FootNearAttached => IsPartAttached(3);
        public bool FootFarAttached => IsPartAttached(6);

        /// Tear a limb off at the given joint. The severed parts keep their
        /// rigidbodies and colliders, so the limb falls to the clay and is shoved
        /// around like any other debris.
        ///
        /// Returns false if the joint was already gone, so callers can avoid
        /// re-firing presentation for a limb that is already off.
        /// Head mass folded into Chest's 13 kg by PART_DEFS. Pulled back out when
        /// the head comes off so the remaining torso is not still carrying it.
        private const float HEAD_MASS = 6f;

        public bool HeadDetached { get; private set; }

        /// Takes the head off.
        ///
        /// The head is NOT a separate body: it is a compound CircleCollider2D and a
        /// sprite parented to Chest, with its 6 kg folded into Chest's 13. Giving it
        /// a real rigidbody and neck hinge up front would redistribute mass on every
        /// fighter and invalidate all eight trained brains — docs/project-notes.md is explicit
        /// that changing mass does that.
        ///
        /// So the split happens only at the moment of decapitation: an intact
        /// fighter has byte-identical dynamics to before, and the change lands on a
        /// body that has already lost the round. Returns the freed head, or null if
        /// it is already off.
        public Rigidbody2D DetachHead()
        {
            if (HeadDetached || Chest == null || HeadRenderer == null) return null;
            HeadDetached = true;

            Transform art = HeadRenderer.transform;
            var free = new GameObject("HeadDetached");
            free.transform.position = art.position;
            free.transform.rotation = art.rotation;
            free.transform.localScale = art.lossyScale;

            var sr = free.AddComponent<SpriteRenderer>();
            sr.sprite = HeadRenderer.sprite;
            sr.color = HeadRenderer.color;
            sr.sharedMaterial = HeadRenderer.sharedMaterial;
            sr.sortingOrder = HeadRenderer.sortingOrder;
            sr.flipX = HeadRenderer.flipX;

            var rb = free.AddComponent<Rigidbody2D>();
            // Head mass rides the CHEST's scale, because that is the body it is
            // folded into — a compound collider on Chest, not a body of its own.
            rb.mass = HEAD_MASS * SegmentMassScale("Chest");
            rb.linearDamping = 0.25f;
            rb.angularDamping = 0.8f;
            // Carry the chest's motion plus an upward kick, so it visibly pops off
            // rather than dropping straight down out of frame.
            rb.linearVelocity = Chest.linearVelocity + new Vector2(Random.Range(-1.5f, 1.5f), Random.Range(2f, 4.5f));
            rb.angularVelocity = Random.Range(-540f, 540f);

            var col = free.AddComponent<CircleCollider2D>();
            col.radius = 0.5f * headDiameter / Mathf.Max(0.0001f, art.lossyScale.x);
            if (HeadCollider != null) col.sharedMaterial = HeadCollider.sharedMaterial;

            // The stump: kill the hitbox, hide the attached art, and hand the mass
            // back so the torso does not keep carrying a head it no longer has.
            if (HeadCollider != null) HeadCollider.enabled = false;
            HeadRenderer.enabled = false;
            if (HeadMask != null) HeadMask.enabled = false;
            if (NeckJoint != null)
            {
                NeckJoint.enabled = false;
                Destroy(NeckJoint);
                NeckJoint = null;
            }
            if (HeadRigidbody != null)
            {
                HeadRigidbody.simulated = false;
            }
            else
            {
                Chest.mass = Mathf.Max(0.1f, Chest.mass - HEAD_MASS * SegmentMassScale("Chest"));
            }

            return rb;
        }

        public bool DetachJoint(int jointIndex)
        {
            if (Joints == null || jointIndex < 0 || jointIndex >= Joints.Length) return false;
            if (_detached == null) _detached = new bool[Joints.Length];
            if (_detached[jointIndex]) return false;

            HingeJoint2D joint = Joints[jointIndex];
            if (joint == null) return false;

            _detached[jointIndex] = true;
            // Destroy rather than disable: a disabled HingeJoint2D still reports
            // jointAngle, so the observation guard below could not tell the two
            // apart, and the limb would hang in place instead of falling.
            Destroy(joint);
            return true;
        }

        /// action in [-1,1] -> motor target speed; sign mirrored with facing.
        /// PART_DEFS indices. Named because the pairing below is unreadable as raw
        /// integers and because renumbering PART_DEFS is already forbidden elsewhere
        /// (Systems_BodyDamage.RegionOf switches on the part index).
        private const int P_PELVIS = 0, P_LOWERBACK = 7, P_UPPERBACK = 8, P_CHEST = 9;
        private static readonly int[] TRUNK_PARTS = { P_PELVIS, P_LOWERBACK, P_UPPERBACK, P_CHEST };
        /// Thighs are adjacent to the pelvis (it is their joint parent), so they get
        /// the trunk list MINUS the pelvis; everything below the knee gets all of it.
        private static readonly int[] THIGH_PARTS = { 1, 4 };
        private static readonly int[] LOWER_LEG_PARTS = { 2, 5, 3, 6, 14, 15 }; // shins, feet, toes

        /// Puts back the self-collisions a body genuinely has.
        ///
        /// Every collider pair inside a biped was ignored, which is right for adjacent
        /// segments — a knee has to be able to sit inside the seam between thigh and
        /// shin — but it also meant the knees passed straight through the belly. That
        /// removed the one anatomical limit that is not a joint angle: a hip can only
        /// flex until the thigh meets the trunk, and how soon that happens depends on
        /// how big the trunk is. Kim carries widthScale 1.3 and Nick 0.82, so with
        /// self-collision off their physiques differed in mass and torque but not in
        /// what they could physically fold into. Now the heavy fighter's belly stops
        /// his crouch earlier, which is exactly the trade a real heavyweight makes.
        ///
        /// LEG-VERSUS-TRUNK ONLY, and the omissions are deliberate:
        ///
        ///  - NOT leg-versus-leg and NOT arm-versus-arm. This is a SAGITTAL model: the
        ///    near and far limbs are a left/right pair drawn fore-and-aft, and in a
        ///    real body they pass each other in the third dimension. Colliding them
        ///    would invent a constraint the body does not have and would lock the
        ///    scissor stance the fighters spawn in.
        ///  - NOT arm-versus-trunk, for the same reason: an arm crossing the chest
        ///    passes to the SIDE of it, which a 2D model cannot represent. The
        ///    ART already draws the arms in front (sorting 3) on that understanding.
        ///  - NOT anything versus the head hitbox. That collider hangs off the CHEST
        ///    rigidbody and is what Systems_BodyDamage compares against to identify a
        ///    head hit, so letting a fighter's own knee reach it risks a self-inflicted
        ///    head KO. It is a separate change with its own verification.
        ///
        /// No pair enabled here overlaps at spawn (the nearest, thigh top at y 0.965
        /// against lower back bottom at 1.125, clears by 0.16 m), so nothing is born
        /// interpenetrating and pushing itself apart.
        private void EnableLegTrunkCollisions()
        {
            for (int t = 0; t < TRUNK_PARTS.Length; t++)
            {
                Collider2D trunk = ColliderOfPart(TRUNK_PARTS[t]);
                if (trunk == null) continue;

                for (int l = 0; l < THIGH_PARTS.Length; l++)
                {
                    if (TRUNK_PARTS[t] == P_PELVIS) continue;   // adjacent: joint parent
                    Collider2D leg = ColliderOfPart(THIGH_PARTS[l]);
                    if (leg != null) Physics2D.IgnoreCollision(trunk, leg, false);
                }
                for (int l = 0; l < LOWER_LEG_PARTS.Length; l++)
                {
                    Collider2D leg = ColliderOfPart(LOWER_LEG_PARTS[l]);
                    if (leg != null) Physics2D.IgnoreCollision(trunk, leg, false);
                }
            }
        }

        /// Opt-in extended self-collision: forearms collide with thighs and shins,
        /// preventing unnatural arm-through-leg clipping while leaving sagittal arm-vs-chest
        /// and left-vs-right scissor passes untouched.
        public void EnableExtendedSelfCollisions()
        {
            int[] forearms = { 11, 13 };
            int[] legs = { 1, 2, 4, 5 };
            for (int f = 0; f < forearms.Length; f++)
            {
                Collider2D fCol = ColliderOfPart(forearms[f]);
                if (fCol == null) continue;
                for (int l = 0; l < legs.Length; l++)
                {
                    Collider2D lCol = ColliderOfPart(legs[l]);
                    if (lCol != null) Physics2D.IgnoreCollision(fCol, lCol, false);
                }
            }
        }

        /// The part's OWN collider. Safe on the chest, whose head hitbox lives on a
        /// child GameObject and so is not returned here.
        private Collider2D ColliderOfPart(int partIndex)
        {
            if (Parts == null || partIndex >= Parts.Length || Parts[partIndex] == null) return null;
            return Parts[partIndex].GetComponent<Collider2D>();
        }
    }
}
