using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace PoSumo
{
    /// 5x5 Emotion-by-Intensity Voice/SFX Matrix with O(1) boot lookup, deterministic naming,
    /// procedural fallback synthesis, concurrency caps, cooldowns, and priority preemption
    /// (Sections 5.4.1–5.4.6).
    public sealed class Systems_VoiceSfxMatrix : MonoBehaviour
    {
        public enum AssetPrefix
        {
            VOX = 0,
            SFX = 1,
        }

        public enum Emotion
        {
            Angry = 0,
            Happy = 1,
            Hurt = 2,
            Insult = 3,
            Celebrate = 4,
        }

        public const int EMOTION_COUNT = 5;
        public const int INTENSITY_TIERS = 5;
        public const int MATRIX_CELLS = EMOTION_COUNT * INTENSITY_TIERS; // 25
        public const int STANDARD_SAMPLE_RATE = 48000;
        public const float TARGET_LUFS = -16.0f;
        public const float CEILING_DBTP = -1.0f;

        /// Strict naming contract: [Prefix]_[EntityID]_[Emotion]_[01-05]
        private static readonly Regex AssetNameRegex = new Regex(
            @"^(VOX|SFX)_([A-Z][A-Za-z0-9]*)_(Angry|Happy|Hurt|Insult|Celebrate)_0([1-5])$",
            RegexOptions.Compiled);

        public readonly struct MatrixKey : IEquatable<MatrixKey>
        {
            public readonly AssetPrefix Prefix;
            public readonly string EntityId;
            public readonly Emotion Emotion;
            public readonly int Intensity; // 1..5

            public MatrixKey(AssetPrefix prefix, string entityId, Emotion emotion, int intensity)
            {
                Prefix = prefix;
                EntityId = entityId ?? string.Empty;
                Emotion = emotion;
                Intensity = Mathf.Clamp(intensity, 1, 5);
            }

            public bool Equals(MatrixKey other) =>
                Prefix == other.Prefix
                && Emotion == other.Emotion
                && Intensity == other.Intensity
                && string.Equals(EntityId, other.EntityId, StringComparison.Ordinal);

            public override bool Equals(object obj) => obj is MatrixKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (int)Prefix * 397 ^ (int)Emotion;
                    hash = hash * 397 ^ Intensity;
                    hash = hash * 397 ^ StringComparer.Ordinal.GetHashCode(EntityId);
                    return hash;
                }
            }
        }

        public sealed class MatrixEntry
        {
            public string CanonicalName;
            public string ResourcePath;
            public bool ExistsInManifest;
            public AudioClip CachedClip;
        }

        public sealed class ActiveCueSlot
        {
            public string EntityId;
            public int Intensity;
            public float StartedAt;
            public float EndsAt;
            public string CueName;
        }

        public sealed class PlaybackDecision
        {
            public bool Accepted;
            public bool PreemptedLowerCue;
            public bool UsedProceduralFallback;
            public string CanonicalName;
            public string RejectReason;
        }

        [Header("Playback governance")]
        public int maxConcurrentCues = 4;
        public float entityCooldownSeconds = 0.45f;

        private readonly Dictionary<MatrixKey, MatrixEntry> _lookup = new Dictionary<MatrixKey, MatrixEntry>(256);
        private readonly Dictionary<string, float> _lastEntityTriggerAt = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly List<ActiveCueSlot> _activeSlots = new List<ActiveCueSlot>(8);

        public int IndexedEntryCount => _lookup.Count;
        public int ActiveCueCount => _activeSlots.Count;

        /// Maps normalized event magnitude in [0.0, 1.0] deterministically to intensity tier 1..5.
        public static int IntensityFromMagnitude(float normalizedMagnitude)
        {
            if (float.IsNaN(normalizedMagnitude) || normalizedMagnitude <= 0f) return 1;
            if (normalizedMagnitude >= 1f) return 5;
            return Mathf.Clamp(Mathf.FloorToInt(normalizedMagnitude * 5f) + 1, 1, 5);
        }

        /// Formats the canonical asset stem: `[Prefix]_[EntityID]_[Emotion]_[01-05]`.
        public static string FormatCanonicalName(AssetPrefix prefix, string entityId, Emotion emotion, int intensity)
        {
            int tier = Mathf.Clamp(intensity, 1, 5);
            string normalizedEntity = ToUpperCamelEntityId(entityId);
            return $"{prefix}_{normalizedEntity}_{emotion}_{tier:D2}";
        }

        /// Validates whether a filename stem conforms strictly to `[Prefix]_[EntityID]_[Emotion]_[01-05]`.
        public static bool IsValidCanonicalName(string stem) =>
            !string.IsNullOrEmpty(stem) && AssetNameRegex.IsMatch(stem);

        public static bool TryParseCanonicalName(string stem, out MatrixKey key)
        {
            key = default;
            if (string.IsNullOrEmpty(stem)) return false;
            Match m = AssetNameRegex.Match(stem);
            if (!m.Success) return false;

            AssetPrefix prefix = m.Groups[1].Value == "VOX" ? AssetPrefix.VOX : AssetPrefix.SFX;
            string entity = m.Groups[2].Value;
            Emotion emotion = (Emotion)Enum.Parse(typeof(Emotion), m.Groups[3].Value);
            int tier = int.Parse(m.Groups[4].Value);
            key = new MatrixKey(prefix, entity, emotion, tier);
            return true;
        }

        public static string ToUpperCamelEntityId(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Unknown";
            string trimmed = raw.Trim();
            return char.ToUpperInvariant(trimmed[0]) + (trimmed.Length > 1 ? trimmed.Substring(1) : string.Empty);
        }

        /// Builds the O(1) boot-time lookup table from manifest entries with zero filesystem probing.
        public void BuildLookupFromManifest(IEnumerable<(string canonicalStem, string resourcePath, bool exists)> manifestEntries)
        {
            _lookup.Clear();
            if (manifestEntries == null) return;

            foreach (var item in manifestEntries)
            {
                if (!TryParseCanonicalName(item.canonicalStem, out MatrixKey key)) continue;
                _lookup[key] = new MatrixEntry
                {
                    CanonicalName = item.canonicalStem,
                    ResourcePath = item.resourcePath,
                    ExistsInManifest = item.exists,
                };
            }
        }

        /// O(1) lookup by structured key.
        public bool TryLookup(AssetPrefix prefix, string entityId, Emotion emotion, int intensity, out MatrixEntry entry)
        {
            var key = new MatrixKey(prefix, ToUpperCamelEntityId(entityId), emotion, intensity);
            return _lookup.TryGetValue(key, out entry);
        }

        /// Evaluates concurrency, cooldowns, and high-intensity (04–05) priority interruption,
        /// returning whether the cue is admitted and whether procedural fallback is required.
        public PlaybackDecision TryScheduleCue(
            AssetPrefix prefix,
            string entityId,
            Emotion emotion,
            float normalizedMagnitude,
            float nowSeconds,
            float durationSeconds = 0.5f)
        {
            PruneExpired(nowSeconds);
            int intensity = IntensityFromMagnitude(normalizedMagnitude);
            string entity = ToUpperCamelEntityId(entityId);
            string canonical = FormatCanonicalName(prefix, entity, emotion, intensity);
            bool isHighPriority = intensity >= 4;

            // 1) Per-entity cooldown gate (high-intensity 04–05 cues may preempt lower chatter).
            if (_lastEntityTriggerAt.TryGetValue(entity, out float lastAt) && (nowSeconds - lastAt) < entityCooldownSeconds)
            {
                ActiveCueSlot entityActive = _activeSlots.Find(s => string.Equals(s.EntityId, entity, StringComparison.Ordinal));
                if (!isHighPriority || (entityActive != null && entityActive.Intensity >= intensity))
                {
                    return new PlaybackDecision
                    {
                        Accepted = false,
                        CanonicalName = canonical,
                        RejectReason = "entity-cooldown",
                    };
                }
            }

            // 2) Global concurrency limit + priority preemption of lowest active cue.
            bool preempted = false;
            if (_activeSlots.Count >= Mathf.Max(1, maxConcurrentCues))
            {
                int victimIdx = FindLowestPriorityVictim(intensity);
                if (victimIdx < 0)
                {
                    return new PlaybackDecision
                    {
                        Accepted = false,
                        CanonicalName = canonical,
                        RejectReason = "concurrency-cap",
                    };
                }
                _activeSlots.RemoveAt(victimIdx);
                preempted = true;
            }

            // 3) O(1) manifest lookup (never probes disk).
            bool foundAsset = TryLookup(prefix, entity, emotion, intensity, out MatrixEntry entry) && entry.ExistsInManifest;

            _activeSlots.Add(new ActiveCueSlot
            {
                EntityId = entity,
                Intensity = intensity,
                StartedAt = nowSeconds,
                EndsAt = nowSeconds + Mathf.Max(0.1f, durationSeconds),
                CueName = canonical,
            });
            _lastEntityTriggerAt[entity] = nowSeconds;

            return new PlaybackDecision
            {
                Accepted = true,
                PreemptedLowerCue = preempted,
                UsedProceduralFallback = !foundAsset,
                CanonicalName = canonical,
            };
        }

        /// Deterministic 48 kHz procedural synthesizer fallback parameterized by Emotion and
        /// intensity tier 01..05 (pitch envelope, formant sweep, and amplitude contour).
        public static float[] SynthesizeProceduralFallback(
            Emotion emotion,
            int intensityTier,
            int entitySeed = 1337,
            int sampleRate = STANDARD_SAMPLE_RATE)
        {
            int tier = Mathf.Clamp(intensityTier, 1, 5);
            float tier01 = (tier - 1) / 4f;
            float durationSec = 0.22f + tier01 * 0.26f;
            int count = Mathf.Max(256, Mathf.RoundToInt(durationSec * sampleRate));
            var samples = new float[count];

            float f0Base = 115f + (Mathf.Abs(entitySeed) % 110);
            float fStart, fEnd, formantStart, formantEnd;
            switch (emotion)
            {
                case Emotion.Angry:
                    fStart = f0Base * 1.08f; fEnd = f0Base * 0.72f;
                    formantStart = 760f; formantEnd = 520f;
                    break;
                case Emotion.Happy:
                    fStart = f0Base * 0.96f; fEnd = f0Base * (1.22f + 0.14f * tier01);
                    formantStart = 680f; formantEnd = 1180f;
                    break;
                case Emotion.Hurt:
                    fStart = f0Base * (1.28f + 0.18f * tier01); fEnd = f0Base * 0.62f;
                    formantStart = 980f; formantEnd = 440f;
                    break;
                case Emotion.Insult:
                    fStart = f0Base * 1.15f; fEnd = f0Base * 0.92f;
                    formantStart = 1100f; formantEnd = 820f;
                    break;
                default: // Celebrate
                    fStart = f0Base * 0.92f; fEnd = f0Base * (1.35f + 0.20f * tier01);
                    formantStart = 720f; formantEnd = 1420f;
                    break;
            }

            float phase = 0f;
            float formantPhase = 0f;
            float amp = 0.32f + 0.48f * tier01;
            int attackSamples = Mathf.Max(1, Mathf.RoundToInt(0.018f * sampleRate));
            int releaseSamples = Mathf.Max(1, Mathf.RoundToInt(0.055f * sampleRate));

            for (int i = 0; i < count; i++)
            {
                float t = i / (float)(count - 1);
                float f0 = Mathf.Lerp(fStart, fEnd, t);
                float form = Mathf.Lerp(formantStart, formantEnd, t);

                phase += (2f * Mathf.PI * f0) / sampleRate;
                formantPhase += (2f * Mathf.PI * form) / sampleRate;

                float glottal = Mathf.Sin(phase) + 0.45f * Mathf.Sin(2f * phase) + 0.22f * Mathf.Sin(3f * phase);
                float formantMod = 0.65f + 0.35f * Mathf.Sin(formantPhase);

                float envA = Mathf.Clamp01(i / (float)attackSamples);
                float envR = Mathf.Clamp01((count - 1 - i) / (float)releaseSamples);
                float env = 0.5f * (1f - Mathf.Cos(Mathf.PI * Mathf.Min(envA, envR)));

                float raw = glottal * 0.45f * formantMod * env * amp;
                // Enforce -1.0 dBTP (~0.891) soft ceiling so procedural cues never clip.
                samples[i] = Systems_GranularAudioEngine.ApplySoftKneeLimiter(raw, 0.85f) * 0.89f;
            }

            return samples;
        }

        private void PruneExpired(float now)
        {
            for (int i = _activeSlots.Count - 1; i >= 0; i--)
            {
                if (_activeSlots[i].EndsAt <= now) _activeSlots.RemoveAt(i);
            }
        }

        private int FindLowestPriorityVictim(int incomingIntensity)
        {
            // Only high-intensity cues (04–05) preempt lower-intensity cues (01–03).
            if (incomingIntensity < 4) return -1;
            int bestIdx = -1;
            int lowestIntensity = incomingIntensity;
            float oldestStart = float.MaxValue;

            for (int i = 0; i < _activeSlots.Count; i++)
            {
                ActiveCueSlot s = _activeSlots[i];
                if (s.Intensity < lowestIntensity || (s.Intensity == lowestIntensity && s.StartedAt < oldestStart))
                {
                    lowestIntensity = s.Intensity;
                    oldestStart = s.StartedAt;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }
    }
}
