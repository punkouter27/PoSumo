using UnityEngine;

namespace PoSumo
{
    /// A hand that can take the opponent's belt or control an arm. Sits on each forearm.
    ///
    /// When the forearm touches the OTHER fighter's pelvis (the mawashi) it pins
    /// itself there with a free hinge — a hand on a belt pivots, it does not weld —
    /// and holds until the pull on it exceeds GRIP_BREAK_FORCE, at which point
    /// Unity destroys the joint and the hand is free again.
    ///
    /// With `enableEnhancedGrappling` ON (game layer / next-gen training):
    ///   - Break force scales dynamically with this arm's live stamina/fatigue.
    ///   - Inside belt grips (*morozashi*, chest/front side of opponent pelvis)
    ///     hold 18% stronger than outside grips.
    ///   - Forearm-on-arm contacts form temporary *arm control* wrist/elbow ties
    ///     (420 N base) enabling *kotenage* and *oshi-zumo* hand-fighting.
    ///
    /// Lives on the body, so it is identical in the game and in a training env.
    public sealed class Sensor_BeltGrip : MonoBehaviour
    {
        public enum GripKind : byte
        {
            None = 0,
            BeltInside = 1,
            BeltOutside = 2,
            ArmControl = 3,
        }

        /// Peak one-handed pull a strong grip holds, newtons.
        private const float GRIP_BREAK_FORCE = 700f;
        private const float ARM_GRIP_BREAK_FORCE = 420f;
        private const float INSIDE_BELT_MULT = 1.18f;
        /// A hand that just lost the belt cannot re-take it this soon.
        private const float REGRIP_SECONDS = 0.5f;
        /// PART_DEFS index of the pelvis — the belt.
        private const int BELT_PART = 0;

        [Tooltip("Enable fatigue-scaled break forces, inside/outside belt leverage, and arm-control grips.")]
        public bool enableEnhancedGrappling = false;

        private Agent_BipedBody _own;
        private HingeJoint2D _grip;
        private bool _wasHolding;
        private float _freeUntil;
        private int _ownArmJointIndex = -1;

        /// True while this forearm's hinge is actively locked onto the opponent.
        public bool IsHolding => _grip != null;

        /// Classified grip type for kimarite and leverage calculation.
        public GripKind ActiveGripKind { get; private set; } = GripKind.None;

        /// Current effective break force (newtons) of the active grip.
        public float CurrentBreakForce => _grip != null ? _grip.breakForce : 0f;

        /// When true, blocks automatic belt-grabbing so an opt-in grip-intent policy can let go intentionally.
        public bool SuppressGrip { get; set; }

        /// Normalized pull tension (0..1) relative to break force while holding.
        public float GripTension01
        {
            get
            {
                if (_grip == null || Time.fixedDeltaTime <= 0f) return 0f;
                float denom = Mathf.Max(1f, _grip.breakForce > 0f ? _grip.breakForce : GRIP_BREAK_FORCE);
                return Mathf.Clamp01(_grip.GetReactionForce(Time.fixedDeltaTime).magnitude / denom);
            }
        }

        private void Awake()
        {
            _own = GetComponentInParent<Agent_BipedBody>();
            if (Systems_TrainingFlags.ForceEnhancedGrappling)
            {
                enableEnhancedGrappling = true;
            }
            if (name.Contains("Near")) _ownArmJointIndex = 10; // elbow near
            else if (name.Contains("Far")) _ownArmJointIndex = 12; // elbow far
        }

        private void FixedUpdate()
        {
            // The joint vanished: it broke. Start the re-grip clock once.
            if (_wasHolding && _grip == null)
            {
                _freeUntil = Time.fixedTime + REGRIP_SECONDS;
                ActiveGripKind = GripKind.None;
                Systems_Log.Info($"[GRIP] {_own.name} lost the grip");
            }
            _wasHolding = _grip != null;

            // Fatigue-scaled dynamic break force when enhanced grappling is enabled.
            if (_grip != null && enableEnhancedGrappling && _own != null)
            {
                _grip.breakForce = ComputeBreakForce(ActiveGripKind, _own, _ownArmJointIndex);
            }
        }

        /// Computes effective grip break force (newtons) factoring grip kind and arm fatigue.
        public static float ComputeBreakForce(GripKind kind, Agent_BipedBody owner, int armJointIndex)
        {
            float baseForce = kind == GripKind.ArmControl ? ARM_GRIP_BREAK_FORCE
                            : kind == GripKind.BeltInside ? GRIP_BREAK_FORCE * INSIDE_BELT_MULT
                            : GRIP_BREAK_FORCE;
            float staminaFactor = 1f;
            if (owner != null)
            {
                float fatigue = armJointIndex >= 0 ? owner.JointFatigue(armJointIndex) : (1f - owner.Stamina);
                staminaFactor = Mathf.Lerp(1f, 0.55f, Mathf.Clamp01(fatigue));
            }
            return baseForce * staminaFactor;
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            if (_grip != null || SuppressGrip || _own == null || !_own.beltGrips || _own.IsLimp) return;
            if (Time.fixedTime < _freeUntil) return;
            Rigidbody2D other = collision.rigidbody;
            if (other == null || collision.contactCount == 0) return;
            var otherBody = other.GetComponentInParent<Agent_BipedBody>();
            if (otherBody == null || otherBody == _own) return;

            GripKind kind = GripKind.None;
            Vector2 point = collision.GetContact(0).point;

            if (other == otherBody.Parts[BELT_PART])
            {
                if (enableEnhancedGrappling)
                {
                    float localFront = (point.x - other.position.x) * otherBody.facingSign;
                    kind = localFront >= -0.02f ? GripKind.BeltInside : GripKind.BeltOutside;
                }
                else
                {
                    kind = GripKind.BeltOutside;
                }
            }
            else if (enableEnhancedGrappling && IsArmPart(otherBody, other))
            {
                kind = GripKind.ArmControl;
            }

            if (kind == GripKind.None) return;

            _grip = gameObject.AddComponent<HingeJoint2D>();
            _grip.connectedBody = other;
            _grip.autoConfigureConnectedAnchor = false;
            _grip.anchor = transform.InverseTransformPoint(point);
            _grip.connectedAnchor = other.transform.InverseTransformPoint(point);
            _grip.enableCollision = true;
            _grip.breakForce = enableEnhancedGrappling
                ? ComputeBreakForce(kind, _own, _ownArmJointIndex)
                : GRIP_BREAK_FORCE;
            ActiveGripKind = kind;
            Systems_Log.Info($"[GRIP] {_own.name} took {otherBody.name}'s {kind}");
        }

        private static bool IsArmPart(Agent_BipedBody body, Rigidbody2D rb)
        {
            if (body.Parts == null) return false;
            for (int i = 10; i <= 13 && i < body.Parts.Length; i++)
            {
                if (body.Parts[i] == rb) return true;
            }
            return false;
        }

        /// Intentional release with a temporary cooldown so the hand does not re-weld immediately.
        public void ReleaseWithCooldown(float cooldownSeconds = 0.35f)
        {
            bool hadGrip = _grip != null;
            Release();
            if (hadGrip || cooldownSeconds > 0f)
            {
                _freeUntil = Mathf.Max(_freeUntil, Time.fixedTime + Mathf.Max(0f, cooldownSeconds));
            }
        }

        /// Let go. Called on every pose reset and when the body goes limp.
        public void Release()
        {
            if (_grip != null)
            {
                // Disabled first: Destroy is deferred to the end of the frame, and a
                // physics step in between would yank two just-teleported bodies together.
                _grip.enabled = false;
                Destroy(_grip);
            }
            _grip = null;
            ActiveGripKind = GripKind.None;
            _wasHolding = false;
            _freeUntil = 0f;
        }
    }
}
