using UnityEngine;

namespace PoSumo
{
    /// Dynamic 2D multi-light arena controller ("MegaLights" for 2D, item #2).
    /// Drives up to 32 simultaneous dynamic lights in one batched GPU pass:
    ///   - Crowd camera flashes bursting across the stands on heavy hits & knockouts
    ///   - Pulsing amber/crimson tawara edge warning lights as the ring shrinks
    ///   - Collision-point hot impact flashes from `Sensor_Impact.AnyImpact`
    /// Presentation only; zero physics or brain impact.
    public sealed class Systems_ArenaMegaLights : MonoBehaviour
    {
        public const int MAX_LIGHTS = 32;

        public static bool Active { get; private set; }
        public static int LastActiveLightCount { get; private set; }

        [Range(0f, 2f)] public float globalGain = 0.72f;
        public float flashDecayRate = 4.2f;

        private static readonly int MetaId = Shader.PropertyToID("_PoSumoMegaLightMeta");
        private static readonly int PosId = Shader.PropertyToID("_PoSumoMegaLightsPos");
        private static readonly int ColId = Shader.PropertyToID("_PoSumoMegaLightsCol");

        private struct DynamicLight
        {
            public Vector3 WorldPos;
            public Color Color;
            public float Radius;
            public float Intensity;
            public float Decay;
        }

        private readonly DynamicLight[] _transient = new DynamicLight[20];
        private int _transientCursor;
        private readonly Vector4[] _gpuPos = new Vector4[MAX_LIGHTS];
        private readonly Vector4[] _gpuCol = new Vector4[MAX_LIGHTS];

        private Systems_GameMatchManager _manager;
        private Systems_CrowdMomentum _crowd;
        private Systems_ProceduralVenue _venue;
        private Systems_InferenceBackend _inference;
        private float _nextAutoFlashTime;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Active = false;
            LastActiveLightCount = 0;
        }

        private void OnEnable()
        {
            Active = true;
            Sensor_Impact.AnyImpact += OnImpact;
        }

        private void OnDisable()
        {
            Sensor_Impact.AnyImpact -= OnImpact;
            Active = false;
            LastActiveLightCount = 0;
        }

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            _crowd = FindAnyObjectByType<Systems_CrowdMomentum>();
            _venue = FindAnyObjectByType<Systems_ProceduralVenue>();
            _inference = FindAnyObjectByType<Systems_InferenceBackend>();
        }

        private void OnImpact(Sensor_Impact reporter, Collision2D collision)
        {
            if (collision == null || collision.contactCount == 0) return;
            float speed = collision.relativeVelocity.magnitude;
            if (speed < 3.8f) return;

            float strength = Mathf.InverseLerp(3.8f, 10.5f, speed);
            Vector2 pt = collision.GetContact(0).point;
            SpawnFlash(new Vector3(pt.x, pt.y, 0f), new Color(1f, 0.86f, 0.52f), 0.14f + 0.08f * strength, 0.55f + 0.7f * strength, 5.5f);

            // Heavy hits trigger paparazzi camera flashes in the upper crowd stands.
            if (strength > 0.35f)
            {
                int flashes = strength > 0.75f ? 3 : 1;
                Vector3 home = _manager != null ? _manager.transform.position : Vector3.zero;
                for (int i = 0; i < flashes; i++)
                {
                    Vector3 crowdPos = home + new Vector3(Random.Range(-5.5f, 5.5f), Random.Range(2.1f, 4.6f), 0f);
                    SpawnFlash(crowdPos, new Color(0.92f, 0.96f, 1f), 0.09f, 0.75f, 7.5f);
                }
            }
        }

        public void SpawnFlash(Vector3 worldPos, Color color, float viewportRadius, float intensity, float decay)
        {
            _transient[_transientCursor] = new DynamicLight
            {
                WorldPos = worldPos,
                Color = color,
                Radius = viewportRadius,
                Intensity = intensity,
                Decay = decay,
            };
            _transientCursor = (_transientCursor + 1) % _transient.Length;
        }

        private void LateUpdate()
        {
            Camera cam = Camera.main;
            if (cam == null) return;

            float dt = Time.unscaledDeltaTime;
            Vector3 home = _manager != null ? _manager.transform.position : Vector3.zero;

            // Crowd hype spawns occasional camera pops automatically.
            float support = _crowd != null ? _crowd.Support01 : 0.15f;
            if (Time.unscaledTime >= _nextAutoFlashTime)
            {
                _nextAutoFlashTime = Time.unscaledTime + Mathf.Lerp(1.6f, 0.28f, support);
                if (support > 0.25f)
                {
                    Vector3 crowdPos = home + new Vector3(Random.Range(-5.2f, 5.2f), Random.Range(2.2f, 4.4f), 0f);
                    SpawnFlash(crowdPos, new Color(0.95f, 0.97f, 1f), 0.08f, 0.5f + 0.35f * support, 6.8f);
                }
            }

            int count = 0;
            // 1) Hanging lantern row (6 warm venue-tinted point lights across the tsuriyane rafters).
            Color lanternTint = _venue != null ? _venue.ActivePalette.LanternTint : new Color(1f, 0.62f, 0.28f);
            for (int i = 0; i < 6; i++)
            {
                float t = i / 5f;
                float x = Mathf.Lerp(-4.8f, 4.8f, t);
                float flicker = 0.82f + 0.18f * Mathf.Sin(Time.time * (5.2f + i * 1.13f) + i * 2.1f);
                PushLight(cam, ref count, home + new Vector3(x, 3.65f, 0f), 0.19f, 0.22f * flicker, lanternTint);
            }

            // 2) Tawara edge warning lights flanking the current ring boundaries, scaled by edge pressure.
            float halfWidth = _manager != null ? _manager.ringHalfWidth : 3.5f;
            float edgeDanger = _inference != null
                ? Mathf.Max(_inference.Latest.EdgePressureA, _inference.Latest.EdgePressureB)
                : 0f;
            float pulse = 0.55f + 0.45f * Mathf.Sin(Time.time * Mathf.Lerp(4.5f, 11f, edgeDanger));
            Color rimCol = Color.Lerp(new Color(1f, 0.38f, 0.18f), new Color(1f, 0.12f, 0.12f), edgeDanger);
            float rimInt = Mathf.Lerp(0.25f, 0.65f, edgeDanger) * pulse;
            PushLight(cam, ref count, home + new Vector3(-halfWidth, 0.15f, 0f), 0.12f, rimInt, rimCol);
            PushLight(cam, ref count, home + new Vector3(halfWidth, 0.15f, 0f), 0.12f, rimInt, rimCol);

            // 3) Live transient flashes (crowd cameras + impact flashes).
            for (int i = 0; i < _transient.Length; i++)
            {
                if (_transient[i].Intensity <= 0.01f) continue;
                _transient[i].Intensity = Mathf.MoveTowards(_transient[i].Intensity, 0f, dt * Mathf.Max(0.5f, _transient[i].Decay));
                if (_transient[i].Intensity > 0.01f)
                {
                    PushLight(cam, ref count, _transient[i].WorldPos, _transient[i].Radius, _transient[i].Intensity, _transient[i].Color);
                }
            }

            LastActiveLightCount = count;
            Shader.SetGlobalVector(MetaId, new Vector4(count, cam.aspect, globalGain, 0f));
            Shader.SetGlobalVectorArray(PosId, _gpuPos);
            Shader.SetGlobalVectorArray(ColId, _gpuCol);
        }

        private void PushLight(Camera cam, ref int count, Vector3 worldPos, float radius, float intensity, Color color)
        {
            if (count >= MAX_LIGHTS) return;
            Vector3 vp = cam.WorldToViewportPoint(worldPos);
            _gpuPos[count] = new Vector4(vp.x, vp.y, radius, intensity);
            _gpuCol[count] = new Vector4(color.r, color.g, color.b, 1f);
            count++;
        }
    }
}
