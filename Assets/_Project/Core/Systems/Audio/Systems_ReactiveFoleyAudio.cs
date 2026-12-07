using System;
using UnityEngine;

namespace PoSumo
{
    /// Continuous Physics-Driven Clinch-Strain & Mawashi-Creak Foley Synthesizer (Polish item #18).
    /// Modulates low-latency procedural fabric/leather creak and isometric strain energy continuously
    /// from fighter separation and `JointLoad01` motor torque—strictly silenced below threshold so
    /// idle stances emit zero hiss. Presentation only.
    public sealed class Systems_ReactiveFoleyAudio : MonoBehaviour
    {
        [Range(0f, 0.5f)] public float maxFoleyVolume = 0.14f;
        public float clinchDistanceMeters = 1.15f;

        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private AudioSource _source;
        private float _strain01;
        private float _phase;
        private uint _rng = 5381u;
        private float _sampleRate = 44100f;

        public float CurrentStrain01 => _strain01;

        private void Start()
        {
            _sampleRate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 44100f;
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
                _source.clip = AudioClip.Create("ReactiveFoleyCarrier", (int)_sampleRate, 2, (int)_sampleRate, false);
                _source.Play();
            }
        }

        private void Update()
        {
            float target = ComputeClinchStrain01(_manager, _bodyA, _bodyB, clinchDistanceMeters);
            _strain01 = Mathf.MoveTowards(_strain01, target, Time.deltaTime * (target > _strain01 ? 8f : 4f));
        }

        public static float ComputeClinchStrain01(
            Systems_GameMatchManager manager,
            Agent_BipedBody bodyA,
            Agent_BipedBody bodyB,
            float clinchDist = 1.15f)
        {
            if (manager == null || !manager.RoundActive || bodyA == null || bodyB == null) return 0f;
            if (bodyA.Torso == null || bodyB.Torso == null) return 0f;

            float gap = Vector2.Distance(bodyA.Torso.position, bodyB.Torso.position);
            float proximity = 1f - Mathf.Clamp01(gap / Mathf.Max(0.2f, clinchDist));
            if (proximity <= 0.05f) return 0f;

            float load = 0.5f * (MeanJointLoad(bodyA) + MeanJointLoad(bodyB));
            return Mathf.Clamp01(proximity * Mathf.InverseLerp(0.22f, 0.85f, load));
        }

        /// Pure procedural mawashi/leather creak synthesis block (unit-testable, zero idle hiss).
        public static void SynthesizeStrainBlock(float[] interleaved, int channels, float sampleRate, float strain01, float gain)
        {
            if (strain01 < 0.02f)
            {
                Array.Clear(interleaved, 0, interleaved.Length);
                return;
            }

            int frames = interleaved.Length / Math.Max(1, channels);
            float phase = 0f;
            uint rng = 1234567u;
            float baseHz = 95f + strain01 * 185f;
            for (int f = 0; f < frames; f++)
            {
                phase += (2f * Mathf.PI * baseHz) / sampleRate;
                rng = rng * 1664525u + 1013904223u;
                float grit = ((rng >> 16) / 32767.5f) - 1f;
                // Stick-slip pulse train modeling strained heavy canvas/mawashi fiber.
                float creak = (Mathf.Sin(phase) > 0.72f ? 1f : -0.35f) * (0.5f + 0.5f * grit);
                float sample = Systems_GranularAudioEngine.ApplySoftKneeLimiter(creak * strain01 * gain, 0.86f);
                for (int c = 0; c < channels; c++) interleaved[f * channels + c] = sample;
            }
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (data == null || channels <= 0) return;
            if (_strain01 < 0.02f)
            {
                Array.Clear(data, 0, data.Length);
                return;
            }

            int frames = data.Length / channels;
            float gain = Systems_AudioMix.SfxLevel * Systems_GranularAudioEngine.SidechainDuckGain * maxFoleyVolume;
            float baseHz = 95f + _strain01 * 185f;
            for (int f = 0; f < frames; f++)
            {
                _phase += (2f * Mathf.PI * baseHz) / _sampleRate;
                if (_phase > 628.3185f) _phase -= 628.3185f;
                _rng = _rng * 1664525u + 1013904223u;
                float grit = ((_rng >> 16) / 32767.5f) - 1f;
                float creak = (Mathf.Sin(_phase) > 0.72f ? 1f : -0.35f) * (0.5f + 0.5f * grit);
                float s = Systems_GranularAudioEngine.ApplySoftKneeLimiter(creak * _strain01 * gain, 0.86f);
                for (int c = 0; c < channels; c++) data[f * channels + c] = s;
            }
        }

        private static float MeanJointLoad(Agent_BipedBody body)
        {
            if (body.Joints == null || body.Joints.Length == 0) return 0f;
            float sum = 0f;
            for (int i = 0; i < body.Joints.Length; i++) sum += body.JointLoad01(i);
            return sum / body.Joints.Length;
        }
    }
}
