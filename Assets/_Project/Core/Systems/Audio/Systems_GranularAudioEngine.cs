using System;
using UnityEngine;

namespace PoSumo
{
    /// Real-time Granular Grain Player + Master Bus Soft-Knee Limiter & Sidechain Ducker
    /// (item #12 — MetaSounds Grain Player counterpart).
    ///
    /// Solves two documented audio gaps:
    ///   1. Replaces hiss-prone looping noise with Hann-windowed granular clay-grit grains whose
    ///      density and pitch track planted-foot slip speed and weight load.
    ///   2. Provides a soft-knee master bus limiter (`ApplySoftKneeLimiter`) and automatic voice
    ///      sidechain ducking subscribed to `Systems_FighterVoice.LineStarted`.
    /// Works on Desktop/Android (`OnAudioFilterRead`) and gracefully exposes pure DSP helpers for
    /// WebGL clip pre-rendering.
    public sealed class Systems_GranularAudioEngine : MonoBehaviour
    {
        public static float SidechainDuckGain { get; private set; } = 1f;

        [Header("Granular clay grit")]
        [Range(0f, 1f)] public float maxGranularVolume = 0.16f;
        [Range(0.5f, 1f)] public float limiterThreshold = 0.88f;
        [Range(0.25f, 1f)] public float voiceDuckAmount = 0.62f;

        public enum SurfaceKind
        {
            ClayGrit = 0,
            TawaraStraw = 1,
            MawashiSilk = 2,
            WoodClap = 3,
        }

        private const int GRAIN_POOL = 8;
        private const int SAMPLE_RATE_DEFAULT = 44100;
        private static readonly System.Collections.Generic.Dictionary<int, AudioClip> GrainBank = new System.Collections.Generic.Dictionary<int, AudioClip>();
        private float _nextWebGlGrainAt;

        private struct Grain
        {
            public bool Active;
            public float Phase;
            public float DurationSamples;
            public float FreqHz;
            public float Gain;
            public float Pan;
            public uint Seed;
        }

        private readonly Grain[] _grains = new Grain[GRAIN_POOL];
        private float _grainSpawnTimer;
        private float _drive01;
        private float _drivePan;
        private float _duckHoldUntil;
        private float _sampleRate = SAMPLE_RATE_DEFAULT;

        private AudioSource _source;
        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            SidechainDuckGain = 1f;
            foreach (AudioClip clip in GrainBank.Values)
            {
                if (clip != null) Destroy(clip);
            }
            GrainBank.Clear();
        }

        private void OnEnable() => Systems_FighterVoice.LineStarted += OnVoiceLineStarted;

        private void OnDisable()
        {
            Systems_FighterVoice.LineStarted -= OnVoiceLineStarted;
            SidechainDuckGain = 1f;
        }

        private void Start()
        {
            _sampleRate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : SAMPLE_RATE_DEFAULT;
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager != null)
            {
                _bodyA = _manager.wrestlerA != null ? _manager.wrestlerA.GetComponent<Agent_BipedBody>() : null;
                _bodyB = _manager.wrestlerB != null ? _manager.wrestlerB.GetComponent<Agent_BipedBody>() : null;
            }

            _source = gameObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
            if (Application.platform != RuntimePlatform.WebGLPlayer)
            {
                _source.loop = true;
                // Silent 1-second carrier clip keeps OnAudioFilterRead ticking cleanly.
                _source.clip = AudioClip.Create("GranularCarrier", (int)_sampleRate, 2, (int)_sampleRate, false);
                _source.Play();
            }
        }

        private void OnVoiceLineStarted(float durationSeconds)
        {
            float end = Time.unscaledTime + Mathf.Clamp(durationSeconds, 0.25f, 1.8f);
            if (end > _duckHoldUntil) _duckHoldUntil = end;
        }

        private void Update()
        {
            float targetDuck = Time.unscaledTime < _duckHoldUntil ? voiceDuckAmount : 1f;
            float rate = targetDuck < SidechainDuckGain ? 14f : 4.5f;
            SidechainDuckGain = Mathf.MoveTowards(SidechainDuckGain, targetDuck, Time.unscaledDeltaTime * rate);

            float drive = 0f;
            float pan = 0f;
            SampleBodySlip(_bodyA, ref drive, ref pan);
            SampleBodySlip(_bodyB, ref drive, ref pan);
            _drive01 = Mathf.MoveTowards(_drive01, drive, Time.deltaTime * 8f);
            _drivePan = Mathf.Lerp(_drivePan, pan, Time.deltaTime * 10f);

            // WebGL parity: OnAudioFilterRead is bypassed in WebGLPlayer, so schedule multi-velocity
            // Hann-windowed grain bank bursts directly from the pre-baked cache.
            if (Application.platform == RuntimePlatform.WebGLPlayer && _source != null && _drive01 > 0.08f && Time.unscaledTime >= _nextWebGlGrainAt)
            {
                int bucket = _drive01 > 0.65f ? 2 : (_drive01 > 0.35f ? 1 : 0);
                AudioClip clip = GetGrainBankClip(SurfaceKind.ClayGrit, bucket);
                if (clip != null)
                {
                    _source.panStereo = _drivePan;
                    _source.PlayOneShot(clip, Systems_AudioMix.SfxLevel * SidechainDuckGain * maxGranularVolume * _drive01);
                }
                _nextWebGlGrainAt = Time.unscaledTime + Mathf.Lerp(0.11f, 0.045f, _drive01);
            }
        }

        private AudioClip GetGrainBankClip(SurfaceKind kind, int velocityBucket)
        {
            int key = ((int)kind << 4) | Mathf.Clamp(velocityBucket, 0, 2);
            if (GrainBank.TryGetValue(key, out AudioClip cached) && cached != null) return cached;
            float vel = velocityBucket == 0 ? 0.30f : (velocityBucket == 1 ? 0.62f : 0.95f);
            float[] data = SynthesizeGrainBankClip(kind, vel, 22050);
            AudioClip clip = AudioClip.Create($"Grain_{kind}_{velocityBucket}", data.Length, 1, 22050, false);
            clip.SetData(data, 0);
            GrainBank[key] = clip;
            return clip;
        }

        /// Pure multi-velocity Hann-windowed granular foley synthesizer for WebGL parity.
        public static float[] SynthesizeGrainBankClip(SurfaceKind kind, float velocity01, int sampleRate = 22050)
        {
            float v = Mathf.Clamp01(velocity01);
            int count = Mathf.RoundToInt(0.10f * sampleRate);
            var buf = new float[count];
            uint seed = 0xBEEFu ^ ((uint)kind * 3571u) ^ (uint)(v * 100f);
            float baseFreq = kind == SurfaceKind.ClayGrit ? 620f
                           : kind == SurfaceKind.TawaraStraw ? 1150f
                           : kind == SurfaceKind.MawashiSilk ? 2100f
                           : 1620f;
            float decay = kind == SurfaceKind.WoodClap ? 38f : 18f;

            for (int i = 0; i < count; i++)
            {
                float u = i / (float)count;
                seed = seed * 1664525u + 1013904223u;
                float noise = ((seed >> 16) / 32767.5f) - 1f;
                float win = 0.5f * (1f - Mathf.Cos(2f * Mathf.PI * u)) * Mathf.Exp(-decay * u * 0.25f);
                float tone = Mathf.Sin(2f * Mathf.PI * baseFreq * (1f + 0.35f * v) * (i / (float)sampleRate));
                float mix = kind == SurfaceKind.WoodClap ? (tone * 0.75f + noise * 0.25f) : (noise * 0.65f + tone * 0.35f);
                buf[i] = ApplySoftKneeLimiter(mix * win * (0.45f + 0.55f * v), 0.85f);
            }
            return buf;
        }

        private void SampleBodySlip(Agent_BipedBody body, ref float bestDrive, ref float bestPan)
        {
            if (body == null || _manager == null || !_manager.RoundActive) return;
            float centerX = _manager.transform.position.x;

            if (body.FootDownNear && body.FootNear != null)
            {
                float d = Mathf.InverseLerp(0.55f, 2.2f, Mathf.Abs(body.FootNear.linearVelocity.x)) * Mathf.Clamp01(body.FootLoadNear * 1.8f);
                if (d > bestDrive)
                {
                    bestDrive = d;
                    bestPan = Mathf.Clamp((body.FootNear.position.x - centerX) / 3.4f, -1f, 1f);
                }
            }
            if (body.FootDownFar && body.FootFar != null)
            {
                float d = Mathf.InverseLerp(0.55f, 2.2f, Mathf.Abs(body.FootFar.linearVelocity.x)) * Mathf.Clamp01(body.FootLoadFar * 1.8f);
                if (d > bestDrive)
                {
                    bestDrive = d;
                    bestPan = Mathf.Clamp((body.FootFar.position.x - centerX) / 3.4f, -1f, 1f);
                }
            }
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (channels <= 0 || data == null) return;
            float drive = _drive01;
            if (drive < 0.01f)
            {
                // Keep output strictly silent when feet are planted still (no idle hiss).
                Array.Clear(data, 0, data.Length);
                return;
            }

            float masterScale = Systems_AudioMix.SfxLevel * SidechainDuckGain * maxGranularVolume;
            RenderGranularBlock(data, channels, _sampleRate, drive, _drivePan, masterScale, limiterThreshold, _grains, ref _grainSpawnTimer);
        }

        /// Soft-knee master bus limiter guaranteeing outputs never exceed [-1, 1].
        public static float ApplySoftKneeLimiter(float sample, float threshold = 0.88f)
        {
            float abs = Mathf.Abs(sample);
            if (abs <= threshold) return sample;
            float excess = abs - threshold;
            float headroom = Mathf.Max(0.02f, 1f - threshold);
            float compressed = threshold + headroom * (float)Math.Tanh(excess / headroom);
            return sample >= 0f ? compressed : -compressed;
        }

        /// Pure stereo/mono granular synthesis kernel (thread-safe & unit-testable).
        public static void RenderGranularBlock(
            float[] interleaved,
            int channels,
            float sampleRate,
            float drive01,
            float pan,
            float outputGain,
            float limiterThreshold,
            int seedBase = 4219)
        {
            var localGrains = new Grain[GRAIN_POOL];
            float spawnTimer = 0f;
            RenderGranularBlock(interleaved, channels, sampleRate, drive01, pan, outputGain, limiterThreshold, localGrains, ref spawnTimer, (uint)seedBase);
        }

        private static void RenderGranularBlock(
            float[] data,
            int channels,
            float sampleRate,
            float drive01,
            float pan,
            float outputGain,
            float threshold,
            Grain[] grains,
            ref float spawnTimer,
            uint seedSalt = 7919u)
        {
            int frames = data.Length / channels;
            float grainsPerSec = 18f + drive01 * 55f;
            float samplesPerSpawn = sampleRate / Math.Max(1f, grainsPerSec);

            for (int f = 0; f < frames; f++)
            {
                spawnTimer -= 1f;
                if (spawnTimer <= 0f)
                {
                    spawnTimer += samplesPerSpawn;
                    for (int g = 0; g < grains.Length; g++)
                    {
                        if (!grains[g].Active)
                        {
                            uint s = (uint)(f * 2654435761u + g * 1013904223u) ^ seedSalt;
                            grains[g] = new Grain
                            {
                                Active = true,
                                Phase = 0f,
                                DurationSamples = sampleRate * (0.022f + ((s & 255u) / 255f) * 0.038f),
                                FreqHz = 280f + drive01 * 900f + (((s >> 8) & 255u) / 255f) * 650f,
                                Gain = (0.35f + 0.65f * drive01) * outputGain,
                                Pan = Math.Clamp(pan + ((((s >> 16) & 255u) / 255f) - 0.5f) * 0.25f, -1f, 1f),
                                Seed = s | 1u,
                            };
                            break;
                        }
                    }
                }

                float left = 0f;
                float right = 0f;
                for (int g = 0; g < grains.Length; g++)
                {
                    if (!grains[g].Active) continue;
                    float u = grains[g].Phase / grains[g].DurationSamples;
                    if (u >= 1f)
                    {
                        grains[g].Active = false;
                        continue;
                    }

                    // Hann window * resonant granular grit burst.
                    float win = 0.5f * (1f - (float)Math.Cos(2.0 * Math.PI * u));
                    grains[g].Seed = grains[g].Seed * 1664525u + 1013904223u;
                    float noise = ((grains[g].Seed >> 16) / 32767.5f) - 1f;
                    float carrier = (float)Math.Sin(2.0 * Math.PI * grains[g].FreqHz * (grains[g].Phase / sampleRate));
                    float sig = (noise * 0.6f + carrier * 0.4f) * win * grains[g].Gain;

                    float lGain = 0.5f * (1f - grains[g].Pan);
                    float rGain = 0.5f * (1f + grains[g].Pan);
                    left += sig * lGain;
                    right += sig * rGain;
                    grains[g].Phase += 1f;
                }

                left = ApplySoftKneeLimiter(left, threshold);
                right = ApplySoftKneeLimiter(right, threshold);

                int idx = f * channels;
                data[idx] = left;
                if (channels > 1) data[idx + 1] = right;
                for (int c = 2; c < channels; c++) data[idx + c] = 0.5f * (left + right);
            }
        }
    }
}
