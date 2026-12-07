using Unity.InferenceEngine;
using Unity.MLAgents.Policies;
using UnityEngine;

namespace PoSumo
{
    /// Unity Inference Engine (Sentis) backend selector + live Policy Win-Odds & Action Saliency
    /// tracker (item #15).
    ///
    /// Probes `SystemInfo.supportsComputeShaders` and platform capabilities to select the optimal
    /// `BackendType` (`GPUCompute` on desktop GPUs when opted in, `CPU` on WebGL/mobile where
    /// tiny 53->13 MLPs run fastest without GPU readback stalls), and continuously computes live
    /// win-probability + dominant behavioral driver labels ("EDGE BRACE", "POWER DRIVE",
    /// "RECOVERY", "CLINCH") from each fighter's live physical state. Read-only with respect to brains.
    public sealed class Systems_InferenceBackend : MonoBehaviour
    {
        public static BackendType RecommendedBackend { get; private set; } = BackendType.CPU;
        public static string ActiveBackendSummary { get; private set; } = "CPU";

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

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            RecommendedBackend = BackendType.CPU;
            ActiveBackendSummary = "CPU";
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

        /// Evaluates logistic win-probability for Side A and human-readable motor-intent labels
        /// for spectators and diagnostics.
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
