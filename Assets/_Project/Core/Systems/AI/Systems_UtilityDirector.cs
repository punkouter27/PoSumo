using UnityEngine;

namespace PoSumo
{
    /// Unified 10 Hz Utility AI Hub implementing:
    ///   - #5 Utility-Scored Broadcast Camera & Slow-Mo Director
    ///   - #6 Consolidated 10 Hz Dynamic Tension, Crowd & Arena-Pacing Utility Scorer
    ///   - #8 Adaptive Inference & Tick-Budget LOD Scorer
    ///
    /// Replaces duplicate per-frame polling with a single 10 Hz scalar response-curve
    /// pass. Protects 60 FPS on WebGL and Android by scaling non-critical VFX/telemetry
    /// budgets while keeping fixed-timestep physics (50 Hz) and active fighter policies
    /// untouched (100% brain-safe).
    public sealed class Systems_UtilityDirector : MonoBehaviour
    {
        public enum LodTier : byte
        {
            Full = 0,
            Balanced = 1,
            Conserve = 2,
        }

        public readonly struct DramaInputs
        {
            public readonly float MinRimMarginMetres;
            public readonly float RingHalfWidth;
            public readonly float ImpactImpulse;
            public readonly float ComebackDelta01;
            public readonly float FighterSeparationMetres;
            public readonly float Tension01;

            public DramaInputs(
                float minRimMarginMetres,
                float ringHalfWidth,
                float impactImpulse,
                float comebackDelta01,
                float fighterSeparationMetres,
                float tension01)
            {
                MinRimMarginMetres = minRimMarginMetres;
                RingHalfWidth = ringHalfWidth;
                ImpactImpulse = impactImpulse;
                ComebackDelta01 = comebackDelta01;
                FighterSeparationMetres = fighterSeparationMetres;
                Tension01 = tension01;
            }
        }

        public readonly struct DramaDirective
        {
            public readonly float DramaScore01;
            public readonly float RecommendedZoom01;
            public readonly float RecommendedTimeScale;
            public readonly float CrowdExcitement01;

            public DramaDirective(float dramaScore01, float zoom01, float timeScale, float crowdExcitement01)
            {
                DramaScore01 = dramaScore01;
                RecommendedZoom01 = zoom01;
                RecommendedTimeScale = timeScale;
                CrowdExcitement01 = crowdExcitement01;
            }
        }

        public readonly struct LodDirective
        {
            public readonly LodTier Tier;
            public readonly float VfxRateScale;
            public readonly float TelemetryHz;
            public readonly int CrowdUpdateDivisor;

            public LodDirective(LodTier tier, float vfxRateScale, float telemetryHz, int crowdUpdateDivisor)
            {
                Tier = tier;
                VfxRateScale = vfxRateScale;
                TelemetryHz = telemetryHz;
                CrowdUpdateDivisor = crowdUpdateDivisor;
            }
        }

        private const float SAMPLE_INTERVAL = 0.10f; // 10 Hz consolidated hub
        private const float TARGET_FRAME_MS = 16.67f;
        private const float BALANCED_FRAME_MS = 20.5f;
        private const float CONSERVE_FRAME_MS = 27.5f;

        private Systems_GameMatchManager _manager;
        private Systems_TensionEngine _tension;
        private float _sampleAccum;
        private float _emaFrameMs = TARGET_FRAME_MS;
        private float _prevWinProbA = 0.5f;
        private float _recentImpact;

        public DramaDirective CurrentDrama { get; private set; }
        public LodDirective CurrentLod { get; private set; } = new LodDirective(LodTier.Full, 1f, 10f, 1);
        public float SmoothedFrameMs => _emaFrameMs;

        /// #5 & #6: Pure O(1) utility response curves for broadcast framing, slow-mo
        /// recommendation, and consolidated crowd/arena excitement.
        public static DramaDirective EvaluateDrama(in DramaInputs input)
        {
            float safeHalf = Mathf.Max(0.5f, input.RingHalfWidth);
            // Quadratic rim danger: surges steeply in the outer 1.2 m near the tawara.
            float rimDanger = 1f - Mathf.Clamp01(input.MinRimMarginMetres / Mathf.Min(1.5f, safeHalf));
            float rimCurve = rimDanger * rimDanger;

            // Saturating impulse curve (12+ m/s collision saturates to 1.0).
            float impactCurve = Mathf.Clamp01(input.ImpactImpulse / 12f);

            // Close-quarters grappling tension curve.
            float clashCurve = 1f - Mathf.Clamp01((input.FighterSeparationMetres - 0.65f) / 2.2f);

            float comebackCurve = Mathf.Clamp01(Mathf.Abs(input.ComebackDelta01) * 3.5f);
            float tensionCurve = Mathf.Clamp01(input.Tension01);

            float score = Mathf.Clamp01(
                0.34f * rimCurve +
                0.26f * impactCurve +
                0.18f * tensionCurve +
                0.12f * clashCurve +
                0.10f * comebackCurve);

            float zoom = Mathf.Clamp01(0.15f + score * 0.85f);
            // Only suggest brief broadcast slow-mo on extreme spikes (>0.82), never permanently.
            float slowMo = score > 0.82f ? Mathf.Lerp(1f, 0.42f, (score - 0.82f) / 0.18f) : 1f;
            float crowd = Mathf.Clamp01(0.25f * clashCurve + 0.40f * rimCurve + 0.35f * tensionCurve);

            return new DramaDirective(score, zoom, slowMo, crowd);
        }

        /// #8: Adaptive LOD scorer with hysteresis. Scales non-essential presentation
        /// budgets while leaving 50 Hz physics and active ML-Agents inference untouched.
        public static LodDirective EvaluateLod(float smoothedFrameMs, LodTier currentTier)
        {
            LodTier next = currentTier;
            if (smoothedFrameMs >= CONSERVE_FRAME_MS)
            {
                next = LodTier.Conserve;
            }
            else if (smoothedFrameMs >= BALANCED_FRAME_MS)
            {
                next = currentTier == LodTier.Conserve && smoothedFrameMs > CONSERVE_FRAME_MS - 3f
                    ? LodTier.Conserve
                    : LodTier.Balanced;
            }
            else if (smoothedFrameMs <= TARGET_FRAME_MS + 1.2f)
            {
                next = LodTier.Full;
            }

            switch (next)
            {
                case LodTier.Conserve:
                    return new LodDirective(LodTier.Conserve, 0.40f, 2f, 4);
                case LodTier.Balanced:
                    return new LodDirective(LodTier.Balanced, 0.70f, 5f, 2);
                default:
                    return new LodDirective(LodTier.Full, 1.00f, 10f, 1);
            }
        }

        public void RecordImpactImpulse(float speedOrImpulse)
        {
            if (speedOrImpulse > _recentImpact)
            {
                _recentImpact = speedOrImpulse;
            }
        }

        private void Awake()
        {
            _manager = GetComponentInParent<Systems_GameMatchManager>();
        }

        private void Start()
        {
            if (_manager == null) _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            _tension = FindAnyObjectByType<Systems_TensionEngine>();
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            float frameMs = Mathf.Clamp(dt * 1000f, 2f, 100f);
            _emaFrameMs = Mathf.Lerp(_emaFrameMs, frameMs, 0.08f);

            _sampleAccum += dt;
            if (_sampleAccum < SAMPLE_INTERVAL) return;
            _sampleAccum = 0f;

            CurrentLod = EvaluateLod(_emaFrameMs, CurrentLod.Tier);

            if (_manager == null || _manager.wrestlerA == null || _manager.wrestlerB == null)
            {
                return;
            }

            float halfW = _manager.CurrentRingHalfWidth;
            float marginA = Mathf.Max(0f, halfW - Mathf.Abs(_manager.wrestlerA.TorsoX - _manager.wrestlerA.arenaCenterX));
            float marginB = Mathf.Max(0f, halfW - Mathf.Abs(_manager.wrestlerB.TorsoX - _manager.wrestlerB.arenaCenterX));
            float sep = Mathf.Abs(_manager.wrestlerA.TorsoX - _manager.wrestlerB.TorsoX);

            float winA = _tension != null ? _tension.WinProbA : 0.5f;
            float tension = _tension != null ? _tension.Tension01 : 0.5f;
            float comebackDelta = winA - _prevWinProbA;
            _prevWinProbA = winA;

            var inputs = new DramaInputs(
                minRimMarginMetres: Mathf.Min(marginA, marginB),
                ringHalfWidth: halfW,
                impactImpulse: _recentImpact,
                comebackDelta01: comebackDelta,
                fighterSeparationMetres: sep,
                tension01: tension);

            CurrentDrama = EvaluateDrama(in inputs);
            _recentImpact *= 0.65f;
        }
    }
}
