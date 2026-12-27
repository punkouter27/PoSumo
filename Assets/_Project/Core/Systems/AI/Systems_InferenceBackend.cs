using Unity.InferenceEngine;
using Unity.MLAgents.Policies;
using UnityEngine;

namespace PoSumo
{
    /// Unity Inference Engine (Sentis) backend selector + live Policy Win-Odds,
    /// Action Saliency tracker, and zero-allocation decision tick-latency ring buffer
    /// with WebGL frame-budget auto-degrade guard (items #12, #15).
    public sealed class Systems_InferenceBackend : MonoBehaviour
    {
        private const int LATENCY_CAP = 64;
        private const float FRAME_BUDGET_MS = 26f;
        private const int SLOW_FRAMES_TO_DEGRADE = 60;

        public static BackendType RecommendedBackend { get; private set; } = BackendType.CPU;
        public static string ActiveBackendSummary { get; private set; } = "CPU";
        public static long ExecutedDecisionCount { get; private set; }
        public static long SkippedDecisionCount { get; private set; }
        public static long BudgetExceededCount { get; private set; }
        public static bool AutoDegradedQuality { get; private set; }
        public static float LatencyP50Ms { get; private set; }
        public static float LatencyP95Ms { get; private set; }
        public static float LatencyMaxMs { get; private set; }

        private static readonly float[] LatencyRing = new float[LATENCY_CAP];
        private static readonly float[] LatencyScratch = new float[LATENCY_CAP];
        private static int _latencyHead;
        private static int _latencyCount;
        private static int _slowFrameStreak;

        public struct SaliencySnapshot
        {
            public float WinProbabilityA;
            public string DominantIntentA;
            public string DominantIntentB;
            public float EdgePressureA;
            public float EdgePressureB;
        }

        [Tooltip("Allow GPUCompute inference on desktop when compute shaders are supported. Small MLP brains often have lower latency on CPU, so defaults to auto-profiled CPU unless enabled.")]
        public bool preferGpuComputeOnDesktop = false;

        public SaliencySnapshot Latest { get; private set; }

        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private float _nextStatsRecompute;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            RecommendedBackend = BackendType.CPU;
            ActiveBackendSummary = "CPU";
            ExecutedDecisionCount = 0;
            SkippedDecisionCount = 0;
            BudgetExceededCount = 0;
            AutoDegradedQuality = false;
            LatencyP50Ms = 0f;
            LatencyP95Ms = 0f;
            LatencyMaxMs = 0f;
            System.Array.Clear(LatencyRing, 0, LatencyRing.Length);
            System.Array.Clear(LatencyScratch, 0, LatencyScratch.Length);
            _latencyHead = 0;
            _latencyCount = 0;
            _slowFrameStreak = 0;
        }

        /// Returns true when a frozen/limp fighter can skip a redundant Sentis ONNX pass.
        public static bool ShouldSkipInference(bool actionsEnabled, bool isLimp, float actionScale)
        {
            return !actionsEnabled || isLimp || actionScale <= 0.001f;
        }

        public static void RecordDecision(bool skipped)
        {
            if (skipped) SkippedDecisionCount++;
            else ExecutedDecisionCount++;
        }

        /// Zero-allocation circular buffer sample for per-decision action/inference latency.
        public static void RecordDecisionLatencyMs(float ms)
        {
            if (!float.IsFinite(ms) || ms < 0f) return;
            LatencyRing[_latencyHead] = ms;
            _latencyHead = (_latencyHead + 1) % LATENCY_CAP;
            if (_latencyCount < LATENCY_CAP) _latencyCount++;
            if (ms > LatencyMaxMs) LatencyMaxMs = ms;
            if (ms > 4.0f) BudgetExceededCount++;
        }

        /// Computes p50 / p95 from the current ring buffer with zero heap allocation.
        public static void RecomputeLatencyPercentiles()
        {
            int n = _latencyCount;
            if (n <= 0)
            {
                LatencyP50Ms = 0f;
                LatencyP95Ms = 0f;
                return;
            }
            for (int i = 0; i < n; i++) LatencyScratch[i] = LatencyRing[i];
            System.Array.Sort(LatencyScratch, 0, n);
            LatencyP50Ms = LatencyScratch[Mathf.Clamp((n - 1) / 2, 0, n - 1)];
            LatencyP95Ms = LatencyScratch[Mathf.Clamp(Mathf.CeilToInt((n - 1) * 0.95f), 0, n - 1)];
        }

        /// Automatic WebGL frame-budget guard: returns true the instant quality steps down.
        public static bool EvaluateFrameBudgetGuard(float frameMs, bool isWebGl)
        {
            if (!isWebGl || AutoDegradedQuality) return false;
            if (frameMs > FRAME_BUDGET_MS)
            {
                _slowFrameStreak++;
                if (_slowFrameStreak >= SLOW_FRAMES_TO_DEGRADE)
                {
                    AutoDegradedQuality = true;
                    return true;
                }
            }
            else if (_slowFrameStreak > 0)
            {
                _slowFrameStreak = Mathf.Max(0, _slowFrameStreak - 2);
            }
            return false;
        }

        private void Awake()
        {
            RecommendedBackend = SelectOptimalBackend(
                preferGpuComputeOnDesktop,
                SystemInfo.supportsComputeShaders,
                Application.platform);
            ActiveBackendSummary = $"{RecommendedBackend} ({SystemInfo.graphicsDeviceType})";
        }

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager == null) return;

            _bodyA = _manager.wrestlerA != null ? _manager.wrestlerA.GetComponent<Agent_BipedBody>() : null;
            _bodyB = _manager.wrestlerB != null ? _manager.wrestlerB.GetComponent<Agent_BipedBody>() : null;

            ApplyBackendToAgent(_manager.wrestlerA);
            ApplyBackendToAgent(_manager.wrestlerB);
        }

        private void LateUpdate()
        {
            if (Time.unscaledTime >= _nextStatsRecompute)
            {
                _nextStatsRecompute = Time.unscaledTime + 0.35f;
                RecomputeLatencyPercentiles();
            }

            float frameMs = Time.unscaledDeltaTime * 1000f;
            if (EvaluateFrameBudgetGuard(frameMs, Application.platform == RuntimePlatform.WebGLPlayer)
                && _manager != null)
            {
                _manager.RenderQuality = Systems_GameTuning.RenderQualityTier.Low;
            }

            if (_manager == null || _bodyA == null || _bodyB == null) return;
            if (_bodyA.Torso == null || _bodyB.Torso == null) return;

            Latest = EvaluatePolicySaliency(
                _bodyA,
                _bodyB,
                _manager.transform.position.x,
                Mathf.Max(1.5f, _manager.ringHalfWidth));
        }

        public static BackendType SelectOptimalBackend(bool preferGpuDesktop, bool supportsCompute, RuntimePlatform platform)
        {
            bool isWebOrMobile = platform == RuntimePlatform.WebGLPlayer
                || platform == RuntimePlatform.Android
                || platform == RuntimePlatform.IPhonePlayer;
            if (preferGpuDesktop && supportsCompute && !isWebOrMobile)
            {
                return BackendType.GPUCompute;
            }
            return BackendType.CPU;
        }

        private static void ApplyBackendToAgent(Agent_Biped agent)
        {
            if (agent == null) return;
            BehaviorParameters bp = agent.GetComponent<BehaviorParameters>();
            if (bp == null) return;
            bp.InferenceDevice = RecommendedBackend == BackendType.GPUCompute
                ? InferenceDevice.ComputeShader
                : InferenceDevice.Default;
        }

        /// Evaluates logistic win-probability for Side A and human-readable motor-intent labels.
        public static SaliencySnapshot EvaluatePolicySaliency(
            Agent_BipedBody bodyA,
            Agent_BipedBody bodyB,
            float arenaCenterX,
            float ringHalfWidth)
        {
            float distEdgeA = Mathf.Max(0f, ringHalfWidth - Mathf.Abs(bodyA.Torso.position.x - arenaCenterX));
            float distEdgeB = Mathf.Max(0f, ringHalfWidth - Mathf.Abs(bodyB.Torso.position.x - arenaCenterX));
            float edgePressA = 1f - Mathf.Clamp01(distEdgeA / Mathf.Max(0.5f, ringHalfWidth));
            float edgePressB = 1f - Mathf.Clamp01(distEdgeB / Mathf.Max(0.5f, ringHalfWidth));

            float heightA = bodyA.Chest != null ? bodyA.Chest.position.y - bodyA.Torso.position.y : 0.4f;
            float heightB = bodyB.Chest != null ? bodyB.Chest.position.y - bodyB.Torso.position.y : 0.4f;

            float advPos = (distEdgeA - distEdgeB) * 0.95f;
            float advStamina = (bodyA.Stamina - bodyB.Stamina) * 1.15f;
            float advPosture = (heightA - heightB) * 1.4f;
            float advVel = (bodyA.Torso.linearVelocity.x * bodyA.facingSign - bodyB.Torso.linearVelocity.x * bodyB.facingSign) * 0.35f;

            float logit = advPos + advStamina + advPosture + advVel;
            float winProbA = 1f / (1f + Mathf.Exp(-Mathf.Clamp(logit, -8f, 8f)));

            return new SaliencySnapshot
            {
                WinProbabilityA = winProbA,
                DominantIntentA = ClassifyIntent(bodyA, distEdgeA, heightA),
                DominantIntentB = ClassifyIntent(bodyB, distEdgeB, heightB),
                EdgePressureA = edgePressA,
                EdgePressureB = edgePressB,
            };
        }

        private static string ClassifyIntent(Agent_BipedBody body, float distEdge, float chestAbovePelvis)
        {
            if (body.IsLimp) return "LIMP";
            if (chestAbovePelvis < 0.12f) return "RECOVERY";
            if (distEdge < 0.65f) return "EDGE BRACE";
            float fwdSpeed = body.Torso.linearVelocity.x * body.facingSign;
            if (fwdSpeed > 1.2f) return "POWER DRIVE";
            if (body.Stamina < 0.35f) return "CONSERVING";
            return "CLINCH";
        }
    }
}
