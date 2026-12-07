using UnityEngine;

namespace PoSumo
{
    /// Combines:
    ///   - #9 Analytical LIPM Capture-Point & Foothold Recovery Planner
    ///   - #10 1D/2D Ring-Edge & Tawara Escape-Corridor Planner
    ///
    /// Pure O(1), zero-allocation biomechanical planning helpers that compute where a
    /// sumo wrestler must step to arrest fall velocity (x_CP = x_CoM + v_x / sqrt(g/h))
    /// and how urgently to steer back from the live shrinking tawara rim.
    ///
    /// Brain-safe: read-only companion at runtime; never modifies Physics2D or shipped
    /// ONNX observation vector layouts.
    public sealed class Systems_TacticalPlanner : MonoBehaviour
    {
        public readonly struct RecoveryPlan
        {
            public readonly float CapturePointX;
            public readonly float RecommendedFootholdX;
            public readonly float SupportMarginMetres;
            public readonly float Stability01;
            public readonly bool NeedsRecoveryStep;

            public RecoveryPlan(
                float capturePointX,
                float recommendedFootholdX,
                float supportMarginMetres,
                float stability01,
                bool needsRecoveryStep)
            {
                CapturePointX = capturePointX;
                RecommendedFootholdX = recommendedFootholdX;
                SupportMarginMetres = supportMarginMetres;
                Stability01 = stability01;
                NeedsRecoveryStep = needsRecoveryStep;
            }
        }

        public readonly struct RingEscapePlan
        {
            public readonly float RimMarginMetres;
            public readonly float RimDanger01;
            public readonly float EscapeDirectionX;   // -1..+1 steering toward safe center
            public readonly float PushAdvantage01;    // 0..1 relative territorial advantage

            public RingEscapePlan(
                float rimMarginMetres,
                float rimDanger01,
                float escapeDirectionX,
                float pushAdvantage01)
            {
                RimMarginMetres = rimMarginMetres;
                RimDanger01 = rimDanger01;
                EscapeDirectionX = escapeDirectionX;
                PushAdvantage01 = pushAdvantage01;
            }
        }

        public const float GRAVITY = 9.81f;
        public const float MIN_COM_HEIGHT = 0.25f;
        public const float SAFE_TAWARA_INSET = 0.35f;
        private const float SAMPLE_INTERVAL = 0.10f; // 10 Hz

        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private float _accum;

        public RecoveryPlan RecoveryA { get; private set; }
        public RecoveryPlan RecoveryB { get; private set; }
        public RingEscapePlan EscapeA { get; private set; }
        public RingEscapePlan EscapeB { get; private set; }

        /// #9: Linear Inverted Pendulum Model (LIPM) capture-point planner.
        /// Computes x_CP = x_CoM + v_x / sqrt(g / h) and clamps the recommended foothold
        /// inside the live arena bounds so a recovery step never targets outside the rim.
        public static RecoveryPlan ComputeRecoveryGoal(
            float comX,
            float comVelX,
            float comY,
            float groundY,
            float footMinX,
            float footMaxX,
            float arenaCenterX,
            float ringHalfWidth)
        {
            float height = Mathf.Max(MIN_COM_HEIGHT, comY - groundY);
            float omega0 = Mathf.Sqrt(GRAVITY / height);
            float captureX = comX + (comVelX / omega0);

            float supportLeft = Mathf.Min(footMinX, footMaxX);
            float supportRight = Mathf.Max(footMinX, footMaxX);
            float supportHalf = Mathf.Max(0.15f, (supportRight - supportLeft) * 0.5f);
            float supportMid = (supportLeft + supportRight) * 0.5f;

            // Positive margin = capture point lies inside support polygon; negative = falling outside.
            float margin = supportHalf - Mathf.Abs(captureX - supportMid);
            float stability = Mathf.Clamp01(0.5f + margin / (supportHalf * 2f));
            bool needsStep = margin < 0f;

            float safeHalf = Mathf.Max(0.2f, ringHalfWidth - SAFE_TAWARA_INSET);
            float footholdX = Mathf.Clamp(captureX, arenaCenterX - safeHalf, arenaCenterX + safeHalf);

            return new RecoveryPlan(captureX, footholdX, margin, stability, needsStep);
        }

        /// #10: O(1) signed-distance ring-edge danger field & escape-corridor planner.
        public static RingEscapePlan ComputeRingEscape(
            float selfX,
            float oppX,
            float arenaCenterX,
            float ringHalfWidth)
        {
            float halfW = Mathf.Max(0.5f, ringHalfWidth);
            float relSelf = selfX - arenaCenterX;
            float relOpp = oppX - arenaCenterX;

            float selfMargin = Mathf.Max(0f, halfW - Mathf.Abs(relSelf));
            float oppMargin = Mathf.Max(0f, halfW - Mathf.Abs(relOpp));

            float dangerNorm = 1f - Mathf.Clamp01(selfMargin / Mathf.Min(1.6f, halfW));
            float rimDanger = dangerNorm * dangerNorm;

            // Primary escape pulls back toward arena center; weighted by danger urgency.
            float toCenter = Mathf.Abs(relSelf) > 0.05f ? -Mathf.Sign(relSelf) : 0f;
            float escapeDir = toCenter * Mathf.Clamp01(0.25f + rimDanger * 0.75f);

            // Territorial push advantage compares opponent's remaining mat against ours.
            float marginDelta = (selfMargin - oppMargin) / halfW;
            float pushAdvantage = Mathf.Clamp01(0.5f + marginDelta * 0.5f);

            return new RingEscapePlan(selfMargin, rimDanger, escapeDir, pushAdvantage);
        }

        private void Awake()
        {
            _manager = GetComponentInParent<Systems_GameMatchManager>();
        }

        private void Update()
        {
            _accum += Time.deltaTime;
            if (_accum < SAMPLE_INTERVAL) return;
            _accum = 0f;

            if (_manager == null) _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager == null || _manager.wrestlerA == null || _manager.wrestlerB == null) return;

            if (_bodyA == null) _bodyA = _manager.wrestlerA.GetComponent<Agent_BipedBody>();
            if (_bodyB == null) _bodyB = _manager.wrestlerB.GetComponent<Agent_BipedBody>();
            if (_bodyA == null || _bodyB == null) return;

            float halfW = _manager.CurrentRingHalfWidth;
            RecoveryA = ComputeForFighter(_manager.wrestlerA, _bodyA, halfW);
            RecoveryB = ComputeForFighter(_manager.wrestlerB, _bodyB, halfW);

            EscapeA = ComputeRingEscape(
                _manager.wrestlerA.TorsoX, _manager.wrestlerB.TorsoX,
                _manager.wrestlerA.arenaCenterX, halfW);
            EscapeB = ComputeRingEscape(
                _manager.wrestlerB.TorsoX, _manager.wrestlerA.TorsoX,
                _manager.wrestlerB.arenaCenterX, halfW);
        }

        private static RecoveryPlan ComputeForFighter(Agent_Biped fighter, Agent_BipedBody body, float halfW)
        {
            Vector2 com = body.CenterOfMass;
            Vector2 vel = body.CenterOfMassVelocity;
            float footNearX = body.FootNear != null ? body.FootNear.position.x : com.x - 0.2f;
            float footFarX = body.FootFar != null ? body.FootFar.position.x : com.x + 0.2f;
            return ComputeRecoveryGoal(
                com.x, vel.x, com.y, fighter.arenaGroundY,
                footNearX, footFarX, fighter.arenaCenterX, halfW);
        }
    }
}
