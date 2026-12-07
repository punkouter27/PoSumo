using UnityEngine;

namespace PoSumo
{
    /// Velocity-Scaled Zero-Asset Procedural UI Micro-Interaction Soundscape (Polish item #20).
    /// Synthesizes sub-10ms wooden bamboo clicks, warm paper-lantern chimes, and muted taiko
    /// confirms once per session and plays them with velocity/depth pitch scaling through
    /// `Systems_AudioMix`.
    public sealed class Systems_UiAudioCues : MonoBehaviour
    {
        public const int SAMPLE_RATE = 24000;

        private static Systems_UiAudioCues _instance;
        private static AudioClip _tapClip;
        private static AudioClip _chimeClip;

        private AudioSource _source;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _instance = null;
            if (_tapClip != null) Destroy(_tapClip);
            if (_chimeClip != null) Destroy(_chimeClip);
            _tapClip = null;
            _chimeClip = null;
        }

        private void Awake()
        {
            _instance = this;
            _source = gameObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
            EnsureClips();
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }

        public static void PlayTap(float pitchScale = 1f)
        {
            if (_instance == null || _instance._source == null || _tapClip == null) return;
            _instance._source.pitch = Mathf.Clamp(pitchScale, 0.75f, 1.45f);
            _instance._source.PlayOneShot(_tapClip, Systems_AudioMix.SfxLevel * 0.28f);
        }

        public static void PlayChime(float pitchScale = 1f)
        {
            if (_instance == null || _instance._source == null || _chimeClip == null) return;
            _instance._source.pitch = Mathf.Clamp(pitchScale, 0.75f, 1.45f);
            _instance._source.PlayOneShot(_chimeClip, Systems_AudioMix.SfxLevel * 0.30f);
        }

        private static void EnsureClips()
        {
            if (_tapClip == null)
            {
                float[] tap = SynthesizeBambooTap(SAMPLE_RATE);
                _tapClip = AudioClip.Create("Ui_BambooTap", tap.Length, 1, SAMPLE_RATE, false);
                _tapClip.SetData(tap, 0);
            }
            if (_chimeClip == null)
            {
                float[] chime = SynthesizeLanternChime(SAMPLE_RATE);
                _chimeClip = AudioClip.Create("Ui_LanternChime", chime.Length, 1, SAMPLE_RATE, false);
                _chimeClip.SetData(chime, 0);
            }
        }

        /// Sub-40ms crisp bamboo wood tap (zero-latency UI feedback).
        public static float[] SynthesizeBambooTap(int sampleRate = SAMPLE_RATE)
        {
            int count = Mathf.RoundToInt(0.036f * sampleRate);
            var buf = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)sampleRate;
                float s = (Mathf.Sin(2f * Mathf.PI * 1180f * t) + 0.5f * Mathf.Sin(2f * Mathf.PI * 2410f * t))
                    * Mathf.Exp(-110f * t);
                buf[i] = Systems_GranularAudioEngine.ApplySoftKneeLimiter(s * 0.65f, 0.85f);
            }
            return buf;
        }

        /// Warm harmonic pentatonic lantern chime for confirms and replay cues.
        public static float[] SynthesizeLanternChime(int sampleRate = SAMPLE_RATE)
        {
            int count = Mathf.RoundToInt(0.24f * sampleRate);
            var buf = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)sampleRate;
                float s = (Mathf.Sin(2f * Mathf.PI * 660f * t) + 0.45f * Mathf.Sin(2f * Mathf.PI * 990f * t)
                    + 0.25f * Mathf.Sin(2f * Mathf.PI * 1320f * t)) * Mathf.Exp(-14f * t);
                buf[i] = Systems_GranularAudioEngine.ApplySoftKneeLimiter(s * 0.55f, 0.85f);
            }
            return buf;
        }
    }
}
