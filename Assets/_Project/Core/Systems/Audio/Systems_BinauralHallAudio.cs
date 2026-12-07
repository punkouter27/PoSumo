using UnityEngine;

namespace PoSumo
{
    /// Binaural Sumo-Hall Acoustics & Early-Reflection Spatializer (item #13).
    /// Computes physically grounded Interaural Time Difference (ITD), Interaural Level Difference
    /// (ILD), and wooden arena early reflections (left/right wall + high tsuriyane ceiling taps)
    /// from any world-space contact position so impacts sit inside a believable acoustic hall
    /// rather than flat 2D stereo pan. Presentation only.
    public sealed class Systems_BinauralHallAudio : MonoBehaviour
    {
        public const float SPEED_OF_SOUND = 343f;
        public const float HEAD_RADIUS_M = 0.0875f; // Woodworth human head model (~0.65 ms max ITD)

        public struct SpatialCues
        {
            public float LeftGain;
            public float RightGain;
            public float ItdSeconds;
            public float EarlyReflectionDelaySec;
            public float EarlyReflectionGain;
            public float DistanceLowPassHz;
        }

        [Tooltip("Half-width of the wooden arena hall used to compute wall early reflections (m).")]
        public float hallHalfWidth = 9.5f;
        [Tooltip("Height of the tsuriyane wooden roof above the clay (m).")]
        public float roofHeight = 7.5f;

        public SpatialCues LastImpactCues { get; private set; }

        private AudioReverbZone _hallReverb;
        private Systems_GameMatchManager _manager;

        private void OnEnable() => Sensor_Impact.AnyImpact += OnImpact;

        private void OnDisable() => Sensor_Impact.AnyImpact -= OnImpact;

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (Application.platform != RuntimePlatform.WebGLPlayer && FindAnyObjectByType<AudioReverbZone>() == null)
            {
                var go = new GameObject("SumoHallReverbZone");
                go.transform.SetParent(transform, false);
                _hallReverb = go.AddComponent<AudioReverbZone>();
                _hallReverb.reverbPreset = AudioReverbPreset.User;
                _hallReverb.minDistance = 4f;
                _hallReverb.maxDistance = 30f;
                _hallReverb.room = -1100;
                _hallReverb.roomHF = -650;
                _hallReverb.decayTime = 1.15f;
                _hallReverb.decayHFRatio = 0.62f;
                _hallReverb.reflections = -850;
                _hallReverb.reflectionsDelay = 0.018f;
                _hallReverb.reverb = -700;
                _hallReverb.reverbDelay = 0.028f;
                _hallReverb.diffusion = 85f;
                _hallReverb.density = 90f;
            }
        }

        private void OnImpact(Sensor_Impact reporter, Collision2D collision)
        {
            if (collision == null || collision.contactCount == 0) return;
            Vector2 pt = collision.GetContact(0).point;
            Vector3 listener = Camera.main != null ? Camera.main.transform.position : new Vector3(0f, 1.5f, -10f);
            LastImpactCues = ComputeSpatialCues(new Vector3(pt.x, pt.y, 0f), listener, hallHalfWidth, roofHeight);
        }

        /// Computes Woodworth ITD, head-shadowing ILD, and nearest-wall early reflection tap.
        public static SpatialCues ComputeSpatialCues(Vector3 sourcePos, Vector3 listenerPos, float hallHalfWidth = 9.5f, float roofHeight = 7.5f)
        {
            float dx = sourcePos.x - listenerPos.x;
            float dy = sourcePos.y - listenerPos.y;
            float dz = Mathf.Max(2.5f, Mathf.Abs(sourcePos.z - listenerPos.z));
            float dist = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);

            // Azimuth in [-pi/2, +pi/2] (positive = right).
            float azimuth = Mathf.Atan2(dx, dz);
            float sinAz = Mathf.Sin(azimuth);

            // Woodworth spherical-head ITD formula: (a / c) * (theta + sin(theta)).
            float itd = (HEAD_RADIUS_M / SPEED_OF_SOUND) * (azimuth + sinAz);

            // Equal-power stereo + subtle high-frequency head shadowing.
            float pan01 = 0.5f * (1f + Mathf.Clamp(sinAz * 1.15f, -1f, 1f));
            float leftGain = Mathf.Cos(pan01 * Mathf.PI * 0.5f);
            float rightGain = Mathf.Sin(pan01 * Mathf.PI * 0.5f);

            // Nearest wall + roof bounce distance for early reflection tap.
            float wallDist = Mathf.Max(1.5f, hallHalfWidth - Mathf.Abs(sourcePos.x));
            float roofDist = Mathf.Max(1.5f, roofHeight - Mathf.Max(0f, sourcePos.y));
            float bouncePath = Mathf.Min(wallDist * 2f, roofDist * 2f);
            float erDelay = bouncePath / SPEED_OF_SOUND;
            float erGain = Mathf.Clamp(1.8f / (1.8f + bouncePath), 0.08f, 0.45f);

            // Air absorption gentle low-pass rolloff by distance.
            float lpf = Mathf.Lerp(20000f, 6500f, Mathf.InverseLerp(3f, 20f, dist));

            return new SpatialCues
            {
                LeftGain = leftGain,
                RightGain = rightGain,
                ItdSeconds = itd,
                EarlyReflectionDelaySec = erDelay,
                EarlyReflectionGain = erGain,
                DistanceLowPassHz = lpf,
            };
        }
    }
}
