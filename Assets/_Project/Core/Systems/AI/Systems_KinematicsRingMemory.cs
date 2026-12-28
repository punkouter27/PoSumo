using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace PoSumo
{
    /// Combines:
    ///   - #13 Fixed-Capacity Zero-GC Kinematics & Contact Ring Buffer (100 frames = 2s @ 50Hz)
    ///   - #14 Compact Per-Matchup Tendency Ledger (<4 KB atomic JSON persistence)
    ///
    /// Gives match analytics, broadcast AI, and future adaptive policies short-horizon
    /// opponent memory (lunge cadence, favored push direction, impact bursts) at 0 B/frame
    /// GC allocation and atomic disk safety. Brain-safe at runtime.
    public sealed class Systems_KinematicsRingMemory : MonoBehaviour
    {
        public const int RING_CAPACITY = 100; // 2.0 s at 50 Hz fixed timestep
        public const int MAX_LEDGER_ENTRIES = 32; // caps file size well under 4 KB

        public readonly struct KinematicsFrame
        {
            public readonly float TimeSec;
            public readonly float PosXA;
            public readonly float VelXA;
            public readonly float PosXB;
            public readonly float VelXB;
            public readonly float ImpactImpulse;
            public readonly byte LungeMask; // bit 0 = A lunged, bit 1 = B lunged

            public KinematicsFrame(
                float timeSec,
                float posXA,
                float velXA,
                float posXB,
                float velXB,
                float impactImpulse,
                byte lungeMask)
            {
                TimeSec = timeSec;
                PosXA = posXA;
                VelXA = velXA;
                PosXB = posXB;
                VelXB = velXB;
                ImpactImpulse = impactImpulse;
                LungeMask = lungeMask;
            }
        }

        [Serializable]
        public sealed class MatchupTendencyEntry
        {
            public string pairKey;
            public int boutsObserved;
            public float avgLungeRateA;
            public float avgLungeRateB;
            public float avgPushBiasA;     // -1 left .. +1 right
            public float avgStaminaEndA;
            public float avgStaminaEndB;
        }

        [Serializable]
        public sealed class MatchupTendencyLedger
        {
            public int schema_version = 1;
            public List<MatchupTendencyEntry> entries = new List<MatchupTendencyEntry>();
        }

        public readonly struct RoundContext
        {
            public readonly int RoundIndex;
            public readonly int PrevWinnerSlot;
            public readonly float PrevLungeRateA;
            public readonly float PrevLungeRateB;
            public readonly float PrevPushBiasA;
            public readonly string PrevKimariteName;

            public RoundContext(
                int roundIndex,
                int prevWinnerSlot,
                float prevLungeRateA,
                float prevLungeRateB,
                float prevPushBiasA,
                string prevKimariteName)
            {
                RoundIndex = roundIndex;
                PrevWinnerSlot = prevWinnerSlot;
                PrevLungeRateA = prevLungeRateA;
                PrevLungeRateB = prevLungeRateB;
                PrevPushBiasA = prevPushBiasA;
                PrevKimariteName = prevKimariteName ?? string.Empty;
            }
        }

        private readonly KinematicsFrame[] _ring = new KinematicsFrame[RING_CAPACITY];
        private int _head;
        private int _count;

        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private float _pendingImpact;

        /// Compact multi-round rivalry memory carried across rounds in a match (#9).
        public RoundContext LastRoundContext { get; private set; }

        public int FrameCount => _count;
        public int Capacity => RING_CAPACITY;

        /// Snapshots the completed round's tendencies so the next round's policy can anticipate patterns.
        public void RecordRoundCompleted(int roundIndex, int winnerSlot, string kimariteName)
        {
            float lungeA = RecentLungeRatePerSec(0);
            float lungeB = RecentLungeRatePerSec(1);
            float pushBiasA = Mathf.Clamp(AverageVelocityX(0) / 3f, -1f, 1f);
            LastRoundContext = new RoundContext(roundIndex, winnerSlot, lungeA, lungeB, pushBiasA, kimariteName);
        }

        /// Zero-GC 4-float opponent tendency vector normalized to roughly [-1, 1] for opt-in policy conditioning (#7/#9).
        public void GetOpponentTendencyVector(
            int selfSlot,
            out float oppLungeRateNorm,
            out float oppPushBias,
            out float peakImpactNorm,
            out float prevRoundOppLungeNorm)
        {
            int oppSlot = selfSlot == 0 ? 1 : 0;
            oppLungeRateNorm = Mathf.Clamp01(RecentLungeRatePerSec(oppSlot) / 4f);
            oppPushBias = Mathf.Clamp(AverageVelocityX(oppSlot) / 3f, -1f, 1f);
            peakImpactNorm = Mathf.Clamp01(PeakImpactImpulse() / 10f);
            float prevRate = oppSlot == 0 ? LastRoundContext.PrevLungeRateA : LastRoundContext.PrevLungeRateB;
            prevRoundOppLungeNorm = Mathf.Clamp01(prevRate / 4f);
        }

        /// Appends a frame into the fixed circular buffer with zero heap allocations.
        public void PushFrame(in KinematicsFrame frame)
        {
            _ring[_head] = frame;
            _head = (_head + 1) % RING_CAPACITY;
            if (_count < RING_CAPACITY) _count++;
        }

        public void ClearRing()
        {
            _head = 0;
            _count = 0;
            _pendingImpact = 0f;
        }

        /// Returns the peak contact impulse observed across the ring window.
        public float PeakImpactImpulse()
        {
            float peak = 0f;
            for (int i = 0; i < _count; i++)
            {
                if (_ring[i].ImpactImpulse > peak) peak = _ring[i].ImpactImpulse;
            }
            return peak;
        }

        /// Returns mean horizontal velocity for fighter A (slot 0) or B (slot 1).
        public float AverageVelocityX(int slot)
        {
            if (_count == 0) return 0f;
            float sum = 0f;
            for (int i = 0; i < _count; i++)
            {
                sum += slot == 0 ? _ring[i].VelXA : _ring[i].VelXB;
            }
            return sum / _count;
        }

        /// Returns lunge events per second over the buffered window for slot 0 (A) or 1 (B).
        public float RecentLungeRatePerSec(int slot)
        {
            if (_count == 0) return 0f;
            byte mask = slot == 0 ? (byte)1 : (byte)2;
            int lunges = 0;
            for (int i = 0; i < _count; i++)
            {
                if ((_ring[i].LungeMask & mask) != 0) lunges++;
            }
            float windowSeconds = Mathf.Max(0.02f, _count * 0.02f);
            return lunges / windowSeconds;
        }

        public static string CanonicalPairKey(string fighterA, string fighterB)
        {
            string a = string.IsNullOrWhiteSpace(fighterA) ? "UNKNOWN" : fighterA.Trim().ToUpperInvariant();
            string b = string.IsNullOrWhiteSpace(fighterB) ? "UNKNOWN" : fighterB.Trim().ToUpperInvariant();
            return string.CompareOrdinal(a, b) <= 0 ? $"{a}__{b}" : $"{b}__{a}";
        }

        /// #14: Updates a compact tendency entry using exponential moving average (alpha = 0.25).
        public static MatchupTendencyEntry RecordBoutTendency(
            MatchupTendencyLedger ledger,
            string fighterA,
            string fighterB,
            float lungeRateA,
            float lungeRateB,
            float pushBiasA,
            float staminaEndA,
            float staminaEndB)
        {
            if (ledger == null) return null;
            if (ledger.entries == null) ledger.entries = new List<MatchupTendencyEntry>();

            string key = CanonicalPairKey(fighterA, fighterB);
            MatchupTendencyEntry entry = null;
            for (int i = 0; i < ledger.entries.Count; i++)
            {
                if (string.Equals(ledger.entries[i].pairKey, key, StringComparison.Ordinal))
                {
                    entry = ledger.entries[i];
                    break;
                }
            }

            if (entry == null)
            {
                if (ledger.entries.Count >= MAX_LEDGER_ENTRIES)
                {
                    ledger.entries.RemoveAt(0);
                }
                entry = new MatchupTendencyEntry
                {
                    pairKey = key,
                    boutsObserved = 1,
                    avgLungeRateA = lungeRateA,
                    avgLungeRateB = lungeRateB,
                    avgPushBiasA = Mathf.Clamp(pushBiasA, -1f, 1f),
                    avgStaminaEndA = Mathf.Clamp01(staminaEndA),
                    avgStaminaEndB = Mathf.Clamp01(staminaEndB),
                };
                ledger.entries.Add(entry);
                return entry;
            }

            const float alpha = 0.25f;
            entry.boutsObserved++;
            entry.avgLungeRateA = Mathf.Lerp(entry.avgLungeRateA, lungeRateA, alpha);
            entry.avgLungeRateB = Mathf.Lerp(entry.avgLungeRateB, lungeRateB, alpha);
            entry.avgPushBiasA = Mathf.Lerp(entry.avgPushBiasA, Mathf.Clamp(pushBiasA, -1f, 1f), alpha);
            entry.avgStaminaEndA = Mathf.Lerp(entry.avgStaminaEndA, Mathf.Clamp01(staminaEndA), alpha);
            entry.avgStaminaEndB = Mathf.Lerp(entry.avgStaminaEndB, Mathf.Clamp01(staminaEndB), alpha);
            return entry;
        }

        /// Atomic temp+swap persistence for the <4 KB tendency ledger.
        public static bool SaveLedgerAtomic(string filePath, MatchupTendencyLedger ledger)
        {
            if (string.IsNullOrWhiteSpace(filePath) || ledger == null) return false;
            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string json = JsonUtility.ToJson(ledger, false);
                string tmp = filePath + ".tmp";
                File.WriteAllText(tmp, json);
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }
                File.Move(tmp, filePath);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static MatchupTendencyLedger LoadLedgerSafe(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return new MatchupTendencyLedger();
            }
            try
            {
                string json = File.ReadAllText(filePath);
                var parsed = JsonUtility.FromJson<MatchupTendencyLedger>(json);
                return parsed != null && parsed.entries != null ? parsed : new MatchupTendencyLedger();
            }
            catch (Exception)
            {
                return new MatchupTendencyLedger();
            }
        }

        public void RecordImpact(float impulse)
        {
            if (impulse > _pendingImpact) _pendingImpact = impulse;
        }

        private void Awake()
        {
            _manager = GetComponentInParent<Systems_GameMatchManager>();
        }

        private void FixedUpdate()
        {
            if (_manager == null) _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager == null || _manager.wrestlerA == null || _manager.wrestlerB == null) return;

            if (_bodyA == null) _bodyA = _manager.wrestlerA.GetComponent<Agent_BipedBody>();
            if (_bodyB == null) _bodyB = _manager.wrestlerB.GetComponent<Agent_BipedBody>();
            if (_bodyA == null || _bodyB == null) return;

            Vector2 comA = _bodyA.CenterOfMass;
            Vector2 velA = _bodyA.CenterOfMassVelocity;
            Vector2 comB = _bodyB.CenterOfMass;
            Vector2 velB = _bodyB.CenterOfMassVelocity;

            byte lungeMask = 0;
            if (Mathf.Abs(velA.x) > 3.2f) lungeMask |= 1;
            if (Mathf.Abs(velB.x) > 3.2f) lungeMask |= 2;

            var frame = new KinematicsFrame(
                Time.fixedTime, comA.x, velA.x, comB.x, velB.x, _pendingImpact, lungeMask);
            PushFrame(in frame);
            _pendingImpact = 0f;
        }
    }
}
