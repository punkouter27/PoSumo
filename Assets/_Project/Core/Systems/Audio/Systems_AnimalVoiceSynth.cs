using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoSumo
{
    /// Advanced Bio-Acoustic Procedural Animal-Voice Synthesizer for PoSumo's 8 Fighters
    /// (Polish item #17).
    ///
    /// Assigns each of the 8 roster fighters a distinct spirit-animal physical synthesis model
    /// parameterized by Emotion (`Angry`, `Happy`, `Hurt`, `Insult`, `Celebrate`) and intensity
    /// (`1..5`), combining sub-harmonic vocal-fold chaos, multi-formant resonant tracts, turbulent
    /// nasal fricatives, and FM harmonic sweeps. Runs zero-asset, deterministic, and bounded safely
    /// below -1.0 dBTP through `Systems_GranularAudioEngine.ApplySoftKneeLimiter`.
    public sealed class Systems_AnimalVoiceSynth : MonoBehaviour
    {
        public enum AnimalSpecies
        {
            ChargingBull = 0,  // Matt    — turbulent nasal snort + low horn bellow
            Elephant = 1,      // Grandma — brassy harmonic trumpet flare + chest rumble
            RedTailedHawk = 2, // Nick    — fast descending FM harmonic screech
            GrizzlyBear = 3,   // Kim     — sub-harmonic vocal-fold roar + chest formants
            Lion = 4,          // Porto   — 24 Hz AM pharyngeal growl/roar
            TimberWolf = 5,    // Josh    — glottal bark + pitched harmonic howl/snarl
            Falcon = 6,        // Sokol   — rapid multi-pulse FM chirp cry
            WildBoar = 7,      // Dupee   — guttural plosive grunts + low snort thump
        }

        public const int SAMPLE_RATE = 24000;

        [Range(0f, 0.8f)] public float animalAccentVolume = 0.34f;
        public float minCooldownSeconds = 1.6f;

        private static readonly Dictionary<int, AudioClip> ClipCache = new Dictionary<int, AudioClip>();
        private AudioSource _source;
        private float _nextAllowedAt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            foreach (AudioClip clip in ClipCache.Values)
            {
                if (clip != null) Destroy(clip);
            }
            ClipCache.Clear();
        }

        private void OnEnable() => Systems_FighterVoice.Expressed += OnFighterExpressed;

        private void OnDisable() => Systems_FighterVoice.Expressed -= OnFighterExpressed;

        private void Start()
        {
            _source = gameObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
        }

        /// Deterministic mapping from each of the 8 roster fighters to its spirit animal.
        public static AnimalSpecies SpeciesForFighter(string fighterName)
        {
            if (string.IsNullOrWhiteSpace(fighterName)) return AnimalSpecies.ChargingBull;
            switch (fighterName.Trim().ToLowerInvariant())
            {
                case "matt": return AnimalSpecies.ChargingBull;
                case "grandma": return AnimalSpecies.Elephant;
                case "nick": return AnimalSpecies.RedTailedHawk;
                case "kim": return AnimalSpecies.GrizzlyBear;
                case "porto": return AnimalSpecies.Lion;
                case "josh": return AnimalSpecies.TimberWolf;
                case "sokol": return AnimalSpecies.Falcon;
                case "dupee": return AnimalSpecies.WildBoar;
                default:
                    int hash = Math.Abs(fighterName.Trim().ToLowerInvariant().GetHashCode());
                    return (AnimalSpecies)(hash % 8);
            }
        }

        private void OnFighterExpressed(Agent_Biped fighter, Systems_FighterMood mood, int level, float duration)
        {
            if (_source == null || fighter == null || mood == Systems_FighterMood.Neutral) return;
            if (Time.unscaledTime < _nextAllowedAt || level < 2) return;

            _nextAllowedAt = Time.unscaledTime + minCooldownSeconds;
            AnimalSpecies species = SpeciesForFighter(fighter.behaviorName);
            AudioClip clip = GetOrCreateClip(species, mood, level);
            if (clip == null) return;

            float pan = Mathf.Clamp((fighter.TorsoX - fighter.arenaCenterX) / 3.4f, -0.85f, 0.85f);
            _source.panStereo = pan;
            float vol = Systems_AudioMix.VoiceLevel * animalAccentVolume * Mathf.Lerp(0.45f, 1f, (level - 1) / 4f);
            _source.PlayOneShot(clip, vol);
        }

        private static AudioClip GetOrCreateClip(AnimalSpecies species, Systems_FighterMood mood, int level)
        {
            int key = ((int)species << 8) | ((int)mood << 4) | Mathf.Clamp(level, 1, 5);
            if (ClipCache.TryGetValue(key, out AudioClip cached) && cached != null) return cached;

            float[] samples = SynthesizeAnimalCall(species, mood, level, SAMPLE_RATE);
            AudioClip clip = AudioClip.Create($"Animal_{species}_{mood}_L{level}", samples.Length, 1, SAMPLE_RATE, false);
            clip.SetData(samples, 0);
            ClipCache[key] = clip;
            return clip;
        }

        /// Pure bio-acoustic synthesis kernel returning bounded mono PCM samples in [-0.90, +0.90].
        public static float[] SynthesizeAnimalCall(
            AnimalSpecies species,
            Systems_FighterMood mood,
            int intensityLevel,
            int sampleRate = SAMPLE_RATE)
        {
            int level = Mathf.Clamp(intensityLevel, 1, 5);
            float lvl01 = (level - 1) / 4f;
            float emotionPitch = mood == Systems_FighterMood.Celebrate || mood == Systems_FighterMood.Happy ? 1.12f
                : (mood == Systems_FighterMood.Hurt ? 1.24f : (mood == Systems_FighterMood.Angry ? 0.88f : 1.0f));
            float duration = (0.28f + 0.30f * lvl01) * (species == AnimalSpecies.Falcon ? 0.78f : 1.0f);
            int count = Mathf.Max(512, Mathf.RoundToInt(duration * sampleRate));
            var samples = new float[count];

            uint rng = (uint)((int)species * 7919 + (int)mood * 104729 + level * 131 + 17);
            float phase = 0f;
            float subPhase = 0f;
            float modPhase = 0f;
            float lpNoise = 0f;
            float bpState1 = 0f;
            float bpState2 = 0f;

            for (int i = 0; i < count; i++)
            {
                float t = i / (float)(count - 1);
                float sec = i / (float)sampleRate;

                rng = rng * 1664525u + 1013904223u;
                float white = ((rng >> 16) / 32767.5f) - 1f;
                lpNoise += 0.14f * (white - lpNoise);

                float sig = 0f;
                switch (species)
                {
                    case AnimalSpecies.GrizzlyBear:
                    {
                        float f0 = Mathf.Lerp(78f, 62f, t) * emotionPitch;
                        phase += 2f * Mathf.PI * f0 / sampleRate;
                        subPhase += 2f * Mathf.PI * (f0 * 0.5f) / sampleRate;
                        float vocalChaos = Mathf.Sin(phase + 1.6f * Mathf.Sin(subPhase));
                        float chestFormant = 0.55f * Mathf.Sin(2f * Mathf.PI * 240f * sec) + 0.35f * Mathf.Sin(2f * Mathf.PI * 560f * sec);
                        float am = 0.75f + 0.25f * Mathf.Sin(2f * Mathf.PI * 28f * sec);
                        sig = (vocalChaos * (0.65f + 0.35f * chestFormant) + lpNoise * (0.35f + 0.2f * lvl01)) * am;
                        break;
                    }
                    case AnimalSpecies.Elephant:
                    {
                        float f0 = (t < 0.35f ? Mathf.Lerp(420f, 890f, t / 0.35f) : Mathf.Lerp(890f, 540f, (t - 0.35f) / 0.65f)) * emotionPitch;
                        phase += 2f * Mathf.PI * f0 / sampleRate;
                        subPhase += 2f * Mathf.PI * 48f / sampleRate;
                        // Brassy nonlinear waveshaping for trumpet harmonic richness.
                        float brass = (float)Math.Tanh(2.2 * (Mathf.Sin(phase) + 0.5f * Mathf.Sin(2f * phase) + 0.3f * Mathf.Sin(3f * phase)));
                        sig = brass * 0.78f + Mathf.Sin(subPhase) * 0.25f + lpNoise * 0.14f;
                        break;
                    }
                    case AnimalSpecies.ChargingBull:
                    {
                        // Opening turbulent nostril snort transitioning into resonant low bellow.
                        float snortEnv = Mathf.Exp(-9f * t);
                        float bellowEnv = Mathf.SmoothStep(0.15f, 0.45f, t);
                        float f0 = Mathf.Lerp(112f, 82f, t) * emotionPitch;
                        phase += 2f * Mathf.PI * f0 / sampleRate;
                        float bellow = Mathf.Sin(phase) + 0.6f * Mathf.Sin(2f * phase) + 0.3f * Mathf.Sin(3f * phase);
                        // Band-pass noise for sharp nostril exhale.
                        bpState1 += 0.38f * (white - bpState1);
                        bpState2 += 0.12f * (bpState1 - bpState2);
                        float snort = (bpState1 - bpState2) * 2.4f;
                        sig = snort * snortEnv * (0.7f + 0.3f * lvl01) + bellow * 0.48f * bellowEnv;
                        break;
                    }
                    case AnimalSpecies.RedTailedHawk:
                    {
                        // Classic descending FM harmonic whistle screech (2.75 kHz -> 1.15 kHz).
                        float f0 = Mathf.Lerp(2750f, 1150f, Mathf.Pow(t, 0.72f)) * emotionPitch;
                        float vib = 1f + 0.035f * Mathf.Sin(2f * Mathf.PI * 38f * sec);
                        phase += 2f * Mathf.PI * (f0 * vib) / sampleRate;
                        modPhase += 2f * Mathf.PI * (f0 * 1.5f) / sampleRate;
                        sig = Mathf.Sin(phase + 0.55f * Mathf.Sin(modPhase)) * 0.72f + (white - lpNoise) * 0.18f;
                        break;
                    }
                    case AnimalSpecies.Lion:
                    {
                        float f0 = Mathf.Lerp(125f, 92f, t) * emotionPitch;
                        phase += 2f * Mathf.PI * f0 / sampleRate;
                        float tremolo = 0.62f + 0.38f * Mathf.Sin(2f * Mathf.PI * 24f * sec);
                        float roar = (float)Math.Tanh(1.9 * (Mathf.Sin(phase) + 0.55f * Mathf.Sin(2f * phase) + 0.35f * lpNoise));
                        sig = roar * tremolo;
                        break;
                    }
                    case AnimalSpecies.TimberWolf:
                    {
                        // Glottal bark transient followed by resonant harmonic howl/snarl.
                        float f0 = (t < 0.25f ? Mathf.Lerp(260f, 520f, t / 0.25f) : Mathf.Lerp(520f, 380f, (t - 0.25f) / 0.75f)) * emotionPitch;
                        phase += 2f * Mathf.PI * f0 / sampleRate;
                        float bark = Mathf.Sin(phase) + 0.45f * Mathf.Sin(2f * phase) + 0.18f * Mathf.Sin(3f * phase);
                        float snarlNoise = mood == Systems_FighterMood.Angry ? lpNoise * 0.38f : lpNoise * 0.12f;
                        sig = bark * 0.62f + snarlNoise;
                        break;
                    }
                    case AnimalSpecies.Falcon:
                    {
                        // Rapid triple-pulse FM cry ("kak-kak-kak").
                        float pulse = Mathf.Abs(Mathf.Sin(Mathf.PI * 3f * t));
                        float f0 = Mathf.Lerp(2250f, 1480f, (t * 3f) % 1f) * emotionPitch;
                        phase += 2f * Mathf.PI * f0 / sampleRate;
                        sig = (Mathf.Sin(phase) + 0.35f * Mathf.Sin(2f * phase)) * pulse * 0.76f;
                        break;
                    }
                    default: // WildBoar
                    {
                        // Double guttural grunt burst + low chest thump.
                        float burst = Mathf.Abs(Mathf.Sin(Mathf.PI * 2f * t));
                        float f0 = Mathf.Lerp(145f, 98f, t) * emotionPitch;
                        phase += 2f * Mathf.PI * f0 / sampleRate;
                        subPhase += 2f * Mathf.PI * (f0 * 0.5f) / sampleRate;
                        sig = (Mathf.Sin(phase + 1.2f * Mathf.Sin(subPhase)) * 0.62f + lpNoise * 0.45f) * burst;
                        break;
                    }
                }

                float envA = Mathf.Clamp01(t / 0.08f);
                float envR = Mathf.Clamp01((1f - t) / 0.16f);
                float env = 0.5f * (1f - Mathf.Cos(Mathf.PI * Mathf.Min(envA, envR)));
                float gain = 0.42f + 0.42f * lvl01;
                samples[i] = Systems_GranularAudioEngine.ApplySoftKneeLimiter(sig * env * gain, 0.85f) * 0.89f;
            }

            return samples;
        }
    }
}
