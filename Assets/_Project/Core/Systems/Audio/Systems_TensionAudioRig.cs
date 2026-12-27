using UnityEngine;

namespace PoSumo
{
    /// Reactive Tension Heartbeat, Wooden Hyoshigi Clapper & Crowd-Formant Swell
    /// (Polish item #19). Continuously tracks match tension, crowd momentum, and proximity to the
    /// ±ringHalfWidth rim, firing procedural taiko heartbeat pulses and hyoshigi clacks as a round
    /// approaches a decisive ring-out. Presentation only.
    public sealed class Systems_TensionAudioRig : MonoBehaviour
    {
        public const int SAMPLE_RATE = 24000;

        [Range(0f, 0.6f)] public float maxPulseVolume = 0.24f;

        private static AudioClip _heartbeatClip;
        private static AudioClip _hyoshigiClip;

        private AudioSource _source;
        private Systems_GameMatchManager _manager;
        private Systems_CrowdMomentum _crowd;
        private Systems_InferenceBackend _inference;
        private Systems_TensionEngine _tensionEngine;
        private float _nextPulseAt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            if (_heartbeatClip != null) Destroy(_heartbeatClip);
            if (_hyoshigiClip != null) Destroy(_hyoshigiClip);
            _heartbeatClip = null;
            _hyoshigiClip = null;
        }

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            _crowd = FindAnyObjectByType<Systems_CrowdMomentum>();
            _inference = FindAnyObjectByType<Systems_InferenceBackend>();
            _tensionEngine = FindAnyObjectByType<Systems_TensionEngine>();

            _source = gameObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;

            EnsureClips();
            if (_manager != null)
            {
                _manager.RoundStarted += OnRoundStarted;
                _manager.RoundEnded += OnRoundEnded;
            }
        }

        private void OnDisable()
        {
            if (_manager != null)
            {
                _manager.RoundStarted -= OnRoundStarted;
                _manager.RoundEnded -= OnRoundEnded;
            }
        }

        private void OnRoundEnded(Agent_Biped winner, Agent_Biped loser)
        {
            if (_source == null) return;
            float vol = Systems_AudioMix.SfxLevel * maxPulseVolume * 0.9f;
            if (_hyoshigiClip != null) _source.PlayOneShot(_hyoshigiClip, vol);
            if (_heartbeatClip != null) _source.PlayOneShot(_heartbeatClip, vol);
        }

        private void OnRoundStarted()
        {
            if (_source != null && _hyoshigiClip != null)
            {
                _source.PlayOneShot(_hyoshigiClip, Systems_AudioMix.SfxLevel * maxPulseVolume * 0.85f);
            }
        }

        private void Update()
        {
            if (_manager == null || !_manager.RoundActive || _source == null || _heartbeatClip == null) return;

            float edgeDanger = _inference != null
                ? Mathf.Max(_inference.Latest.EdgePressureA, _inference.Latest.EdgePressureB)
                : 0f;
            float hype = _crowd != null ? _crowd.Support01 : 0f;
            float engineTension = _tensionEngine != null ? _tensionEngine.Tension01 : 0f;
            float tension = Mathf.Clamp01(Mathf.Max(engineTension, edgeDanger * 0.72f + hype * 0.45f));
            if (tension < 0.45f) return;

            if (Time.unscaledTime >= _nextPulseAt)
            {
                float bpm = Mathf.Lerp(74f, 162f, Mathf.InverseLerp(0.45f, 1f, tension));
                _nextPulseAt = Time.unscaledTime + (60f / bpm);
                float vol = Systems_AudioMix.CrowdLevel * Systems_GranularAudioEngine.SidechainDuckGain
                    * maxPulseVolume * Mathf.InverseLerp(0.45f, 1f, tension);
                _source.pitch = Mathf.Lerp(0.92f, 1.18f, tension);
                _source.PlayOneShot(_heartbeatClip, vol);
                if (tension > 0.85f && _hyoshigiClip != null)
                {
                    _source.PlayOneShot(_hyoshigiClip, vol * 0.48f);
                }
            }
        }

        private static void EnsureClips()
        {
            if (_heartbeatClip == null)
            {
                float[] hb = SynthesizeTaikoHeartbeat(SAMPLE_RATE);
                _heartbeatClip = AudioClip.Create("Proc_TaikoHeartbeat", hb.Length, 1, SAMPLE_RATE, false);
                _heartbeatClip.SetData(hb, 0);
            }
            if (_hyoshigiClip == null)
            {
                float[] clack = SynthesizeHyoshigiClack(SAMPLE_RATE);
                _hyoshigiClip = AudioClip.Create("Proc_HyoshigiClack", clack.Length, 1, SAMPLE_RATE, false);
                _hyoshigiClip.SetData(clack, 0);
            }
        }

        /// Synthesizes a deep double-thump taiko heartbeat pulse (62 Hz -> 42 Hz).
        public static float[] SynthesizeTaikoHeartbeat(int sampleRate = SAMPLE_RATE)
        {
            int count = Mathf.RoundToInt(0.32f * sampleRate);
            var buf = new float[count];
            int secondBeatStart = Mathf.RoundToInt(0.115f * sampleRate);

            for (int i = 0; i < count; i++)
            {
                float t1 = i / (float)sampleRate;
                float beat1 = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(68f, 44f, Mathf.Clamp01(t1 * 8f)) * t1)
                    * Mathf.Exp(-24f * t1);

                float beat2 = 0f;
                if (i >= secondBeatStart)
                {
                    float t2 = (i - secondBeatStart) / (float)sampleRate;
                    beat2 = 0.65f * Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(58f, 38f, Mathf.Clamp01(t2 * 8f)) * t2)
                        * Mathf.Exp(-26f * t2);
                }

                buf[i] = Systems_GranularAudioEngine.ApplySoftKneeLimiter((beat1 + beat2) * 0.82f, 0.85f);
            }
            return buf;
        }

        /// Synthesizes a traditional Japanese wooden hyoshigi clapper clack (sharp dual hardwood modes).
        public static float[] SynthesizeHyoshigiClack(int sampleRate = SAMPLE_RATE)
        {
            int count = Mathf.RoundToInt(0.16f * sampleRate);
            var buf = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)sampleRate;
                float m1 = Mathf.Sin(2f * Mathf.PI * 1480f * t) * Mathf.Exp(-38f * t);
                float m2 = 0.65f * Mathf.Sin(2f * Mathf.PI * 2890f * t) * Mathf.Exp(-54f * t);
                float m3 = 0.35f * Mathf.Sin(2f * Mathf.PI * 4420f * t) * Mathf.Exp(-78f * t);
                buf[i] = Systems_GranularAudioEngine.ApplySoftKneeLimiter((m1 + m2 + m3) * 0.72f, 0.85f);
            }
            return buf;
        }

        /// Synthesizes a pitch- and tension-scaled odaiko / chu-daiko drum strike.
        public static float[] SynthesizeTaikoStrike(float pitchScale, float tension01, int sampleRate = SAMPLE_RATE)
        {
            float tScale = Mathf.Clamp01(tension01);
            float pScale = Mathf.Clamp(pitchScale, 0.5f, 2.0f);
            int count = Mathf.RoundToInt(0.42f * sampleRate);
            var buf = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)sampleRate;
                float f = Mathf.Lerp(118f, 52f, Mathf.Clamp01(t * 9f)) * pScale * Mathf.Lerp(0.95f, 1.15f, tScale);
                float body = Mathf.Sin(2f * Mathf.PI * f * t) * Mathf.Exp(-10.5f * t);
                float rim = Mathf.Sin(2f * Mathf.PI * f * 2.4f * t) * Mathf.Exp(-34f * t) * (0.15f + 0.35f * tScale);
                buf[i] = Systems_GranularAudioEngine.ApplySoftKneeLimiter((body + rim) * 0.88f, 0.86f);
            }
            return buf;
        }
    }
}
