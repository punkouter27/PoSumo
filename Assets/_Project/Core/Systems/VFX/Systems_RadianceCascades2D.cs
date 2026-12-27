using UnityEngine;

namespace PoSumo
{
    /// Runtime controller for the 2D Radiance Cascades GI pass ("Lumen Lite", item #1).
    /// Feeds active arena emissives (overhead tsuriyane key, corner lanterns, and live impact
    /// flashes) into global shader uniforms read by `Systems_RadianceCascadesFeature`.
    /// Presentation only; never touches Physics2D or any fighter observation.
    public sealed class Systems_RadianceCascades2D : MonoBehaviour
    {
        public const int MAX_EMITTERS = 8;

        public static bool Active { get; private set; }
        public static bool UseQuarterResolution { get; private set; }

        [Range(0f, 1f)] public float giStrength = 0.24f;
        [Range(0.05f, 0.45f)] public float cascadeRadius = 0.22f;

        private static readonly int ParamsId = Shader.PropertyToID("_PoSumoGIParams");
        private static readonly int PosId = Shader.PropertyToID("_PoSumoGIEmittersPos");
        private static readonly int ColId = Shader.PropertyToID("_PoSumoGIEmittersCol");

        private readonly Vector4[] _positions = new Vector4[MAX_EMITTERS];
        private readonly Vector4[] _colors = new Vector4[MAX_EMITTERS];

        private Vector3 _impactWorldPos;
        private float _impactGlow;
        private Systems_GameMatchManager _manager;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Active = false;
            UseQuarterResolution = false;
        }

        private void OnEnable()
        {
            Active = true;
            UseQuarterResolution = Application.isMobilePlatform || Application.platform == RuntimePlatform.WebGLPlayer;
            Sensor_Impact.AnyImpact += OnImpact;
        }

        private void OnDisable()
        {
            Sensor_Impact.AnyImpact -= OnImpact;
            Active = false;
        }

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
        }

        private void OnImpact(Sensor_Impact reporter, Collision2D collision)
        {
            if (collision == null || collision.contactCount == 0) return;
            float speed = collision.relativeVelocity.magnitude;
            if (speed < 3.5f) return;
            _impactWorldPos = collision.GetContact(0).point;
            _impactGlow = Mathf.Clamp01(_impactGlow + Mathf.InverseLerp(3.5f, 10f, speed) * 0.85f);
        }

        private void LateUpdate()
        {
            Camera cam = Camera.main;
            if (cam == null) return;

            _impactGlow = Mathf.MoveTowards(_impactGlow, 0f, Time.unscaledDeltaTime * 2.8f);
            Vector3 home = _manager != null ? _manager.transform.position : Vector3.zero;
            int count = 0;

            // Overhead tsuriyane warm key emitter.
            PushEmitter(cam, ref count, home + new Vector3(0f, 4.8f, 0f), 0.36f, 0.55f, new Color(1f, 0.91f, 0.72f));
            // Flanking warm paper lanterns with subtle flicker.
            float flickerL = 0.85f + 0.15f * Mathf.Sin(Time.time * 6.7f);
            float flickerR = 0.85f + 0.15f * Mathf.Sin(Time.time * 7.9f + 1.4f);
            PushEmitter(cam, ref count, home + new Vector3(-4.5f, 3.0f, 0f), 0.24f, 0.42f * flickerL, new Color(1f, 0.58f, 0.25f));
            PushEmitter(cam, ref count, home + new Vector3(4.5f, 3.0f, 0f), 0.24f, 0.42f * flickerR, new Color(1f, 0.58f, 0.25f));

            // Warm clay floor bounce under the fighters.
            if (_manager != null && _manager.wrestlerA != null && _manager.wrestlerB != null)
            {
                Agent_BipedBody bodyA = _manager.wrestlerA.GetComponent<Agent_BipedBody>();
                Agent_BipedBody bodyB = _manager.wrestlerB.GetComponent<Agent_BipedBody>();
                if (bodyA != null && bodyA.Torso != null && bodyB != null && bodyB.Torso != null)
                {
                    Vector3 mid = 0.5f * ((Vector3)bodyA.Torso.position + (Vector3)bodyB.Torso.position);
                    PushEmitter(cam, ref count, mid + Vector3.down * 0.5f, 0.22f, 0.28f, new Color(0.95f, 0.78f, 0.54f));
                    // Subtle warm rim bounce on fighters during high exertion clinches.
                    float loadA = bodyA.JointLoad01(0);
                    if (loadA > 0.6f && bodyA.Chest != null)
                    {
                        PushEmitter(cam, ref count, bodyA.Chest.position, 0.14f, 0.18f * loadA, bodyA.teamColor);
                    }
                    float loadB = bodyB.JointLoad01(0);
                    if (loadB > 0.6f && bodyB.Chest != null)
                    {
                        PushEmitter(cam, ref count, bodyB.Chest.position, 0.14f, 0.18f * loadB, bodyB.teamColor);
                    }
                }
            }

            if (_impactGlow > 0.02f)
            {
                PushEmitter(cam, ref count, _impactWorldPos, 0.20f, _impactGlow * 0.9f, new Color(1f, 0.88f, 0.65f));
            }

            float scaledStrength = UseQuarterResolution ? giStrength * 0.78f : giStrength;
            Shader.SetGlobalVector(ParamsId, new Vector4(scaledStrength, cascadeRadius, count, 1f));
            Shader.SetGlobalVectorArray(PosId, _positions);
            Shader.SetGlobalVectorArray(ColId, _colors);
        }

        private void PushEmitter(Camera cam, ref int count, Vector3 worldPos, float radius, float intensity, Color color)
        {
            if (count >= MAX_EMITTERS) return;
            Vector3 vp = cam.WorldToViewportPoint(worldPos);
            _positions[count] = new Vector4(vp.x, vp.y, radius, intensity);
            _colors[count] = new Vector4(color.r, color.g, color.b, 1f);
            count++;
        }
    }
}
