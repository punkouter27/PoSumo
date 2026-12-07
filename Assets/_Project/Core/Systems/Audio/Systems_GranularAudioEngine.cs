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

        private const int GRAIN_POOL = 8;
        private const int SAMPLE_RATE_DEFAULT = 44100;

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
        private static void ResetStatics() => SidechainDuckGain = 1f;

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

            if (Application.platform != RuntimePlatform.WebGLPlayer)
            {
                _source = gameObject.AddComponent<AudioSource>();
                _source.playOnAwake = false;
                _source.loop = true;
                _source.spatialBlend = 0f;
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
