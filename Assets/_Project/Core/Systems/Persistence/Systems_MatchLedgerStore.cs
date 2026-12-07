using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace PoSumo
{
    /// Structured, versioned JSON persistence for match history, per-agent statistics, and
    /// base-1200 / K=32 Elo ratings (Sections 5.2.1 & 5.2.2).
    ///
    /// Guarantees durability via atomic write-and-swap (`.tmp` -> backup rotation `.bak.1..3` ->
    /// swap) and automatic backup fallback recovery if the primary file is missing or corrupted.
    public sealed class Systems_MatchLedgerStore : MonoBehaviour
    {
        public const int CURRENT_SCHEMA_VERSION = 2;
        public const int MAX_BACKUPS = 3;

        [Serializable]
        public sealed class AgentLedgerEntry
        {
            public string agentId;
            public double elo = Systems_EloCalculator.BASE_RATING;
            public int wins;
            public int losses;
            public int draws;
            public int currentStreak;
            public int bestStreak;
            public float totalDamageDelta;
            public int totalScoreDelta;
        }

        [Serializable]
        public sealed class MatchHistoryEntry
        {
            public string matchId;
            public string timestampUtc;
            public string agentA;
            public string agentB;
            public string winnerId;
            public int scoreA;
            public int scoreB;
            public float damageDeltaA;
            public double eloDeltaA;
            public double eloDeltaB;
        }

        [Serializable]
        public sealed class LedgerDocument
        {
            public int schema_version = CURRENT_SCHEMA_VERSION;
            public List<AgentLedgerEntry> agents = new List<AgentLedgerEntry>();
            public List<MatchHistoryEntry> history = new List<MatchHistoryEntry>();
        }

        public sealed class LoadResult
        {
            public LedgerDocument Document;
            public bool RecoveredFromBackup;
            public bool Migrated;
            public string SourcePath;
        }

        public string SaveFilePath { get; private set; }
        public LedgerDocument Current { get; private set; }

        private void Awake()
        {
            SaveFilePath = Path.Combine(Application.persistentDataPath, "posumo_match_ledger.json");
            Current = LoadOrRecover(SaveFilePath).Document;
        }

        private void OnEnable() => Systems_MatchLifecycleHooks.OnMatchComplete += HandleMatchComplete;

        private void OnDisable() => Systems_MatchLifecycleHooks.OnMatchComplete -= HandleMatchComplete;

        private void HandleMatchComplete(Systems_MatchLifecycleHooks.MatchCompletePayload payload)
        {
            if (Current == null) Current = new LedgerDocument();
            RecordMatch(
                Current,
                payload.MatchId,
                payload.FighterA,
                payload.FighterB,
                payload.WinnerId,
                payload.ScoreA,
                payload.ScoreB,
                damageDeltaA: 0f);
            if (!string.IsNullOrEmpty(SaveFilePath))
            {
                SaveAtomic(SaveFilePath, Current);
            }
        }

        /// Records a match into `doc`, updating wins/losses/streaks/deltas and base-1200 K=32 Elo.
        public static MatchHistoryEntry RecordMatch(
            LedgerDocument doc,
            string matchId,
            string agentA,
            string agentB,
            string winnerId,
            int scoreA,
            int scoreB,
            float damageDeltaA = 0f)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            AgentLedgerEntry a = GetOrCreateAgent(doc, agentA);
            AgentLedgerEntry b = GetOrCreateAgent(doc, agentB);

            bool isDraw = string.IsNullOrEmpty(winnerId);
            bool aWon = !isDraw && string.Equals(winnerId, agentA, StringComparison.OrdinalIgnoreCase);
            double sA = isDraw ? 0.5 : (aWon ? 1.0 : 0.0);

            // Skip mirror rating mutation while still logging history.
            bool mirror = string.Equals(agentA, agentB, StringComparison.OrdinalIgnoreCase);
            Systems_EloCalculator.EloOutcome elo = mirror
                ? new Systems_EloCalculator.EloOutcome(a.elo, b.elo, 0.0, 0.0, 0.5)
                : Systems_EloCalculator.Compute(a.elo, b.elo, sA, Systems_EloCalculator.DEFAULT_K);

            if (!mirror)
            {
                a.elo = elo.NewRatingA;
                b.elo = elo.NewRatingB;
                a.totalDamageDelta += damageDeltaA;
                b.totalDamageDelta -= damageDeltaA;
                a.totalScoreDelta += scoreA - scoreB;
                b.totalScoreDelta += scoreB - scoreA;

                if (isDraw)
                {
                    a.draws++;
                    b.draws++;
                    a.currentStreak = 0;
                    b.currentStreak = 0;
                }
                else if (aWon)
                {
                    a.wins++;
                    b.losses++;
                    a.currentStreak = a.currentStreak >= 0 ? a.currentStreak + 1 : 1;
                    b.currentStreak = b.currentStreak <= 0 ? b.currentStreak - 1 : -1;
                    if (a.currentStreak > a.bestStreak) a.bestStreak = a.currentStreak;
                }
                else
                {
                    b.wins++;
                    a.losses++;
                    b.currentStreak = b.currentStreak >= 0 ? b.currentStreak + 1 : 1;
                    a.currentStreak = a.currentStreak <= 0 ? a.currentStreak - 1 : -1;
                    if (b.currentStreak > b.bestStreak) b.bestStreak = b.currentStreak;
                }
            }

            var entry = new MatchHistoryEntry
            {
                matchId = string.IsNullOrEmpty(matchId) ? Guid.NewGuid().ToString("N") : matchId,
                timestampUtc = DateTime.UtcNow.ToString("O"),
                agentA = agentA,
                agentB = agentB,
                winnerId = winnerId ?? string.Empty,
                scoreA = scoreA,
                scoreB = scoreB,
                damageDeltaA = damageDeltaA,
                eloDeltaA = elo.DeltaA,
                eloDeltaB = elo.DeltaB,
            };
            doc.history.Add(entry);
            doc.schema_version = CURRENT_SCHEMA_VERSION;
            return entry;
        }

        /// Atomic write-and-swap with automatic `.bak.1..3` rotation.
        public static void SaveAtomic(string path, LedgerDocument doc)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Save path required.", nameof(path));
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            doc.schema_version = CURRENT_SCHEMA_VERSION;
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tmp = path + ".tmp";
            string json = JsonUtility.ToJson(doc, prettyPrint: true);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var sw = new StreamWriter(fs))
            {
                sw.Write(json);
                sw.Flush();
                fs.Flush(true);
            }

            // Rotate backups (.bak.2 -> .bak.3, .bak.1 -> .bak.2, current -> .bak.1).
            if (File.Exists(path))
            {
                for (int i = MAX_BACKUPS; i >= 2; i--)
                {
                    string prev = BackupPath(path, i - 1);
                    string next = BackupPath(path, i);
                    if (File.Exists(prev)) File.Copy(prev, next, overwrite: true);
                }
                File.Copy(path, BackupPath(path, 1), overwrite: true);
            }

            // Atomic replace / move into place.
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            File.Move(tmp, path);
        }

        /// Loads the primary ledger, migrating older schema versions and automatically recovering
        /// from rotated `.bak.1..3` files if the primary is missing or corrupted.
        public static LoadResult LoadOrRecover(string path)
        {
            var candidates = new List<(string FilePath, bool IsBackup)> { (path, false) };
            for (int i = 1; i <= MAX_BACKUPS; i++)
            {
                candidates.Add((BackupPath(path, i), true));
            }

            foreach ((string candidate, bool isBackup) in candidates)
            {
                if (!File.Exists(candidate)) continue;
                if (TryParseAndMigrate(File.ReadAllText(candidate), out LedgerDocument doc, out bool migrated))
                {
                    return new LoadResult
                    {
                        Document = doc,
                        RecoveredFromBackup = isBackup,
                        Migrated = migrated,
                        SourcePath = candidate,
                    };
                }
            }

            return new LoadResult
            {
                Document = new LedgerDocument(),
                RecoveredFromBackup = false,
                Migrated = false,
                SourcePath = null,
            };
        }

        /// Parses JSON and migrates v0/v1 schemas cleanly to `CURRENT_SCHEMA_VERSION` (v2).
        public static bool TryParseAndMigrate(string json, out LedgerDocument doc, out bool migrated)
        {
            doc = null;
            migrated = false;
            if (string.IsNullOrWhiteSpace(json)) return false;
            string trimmed = json.TrimStart();
            if (!trimmed.StartsWith("{", StringComparison.Ordinal)) return false;

            try
            {
                LedgerDocument parsed = JsonUtility.FromJson<LedgerDocument>(json);
                if (parsed == null) return false;
                if (parsed.agents == null) parsed.agents = new List<AgentLedgerEntry>();
                if (parsed.history == null) parsed.history = new List<MatchHistoryEntry>();

                if (parsed.schema_version < CURRENT_SCHEMA_VERSION)
                {
                    // v1 -> v2 migration: lift legacy base-1000 ratings up by +200 into base-1200 space
                    // if schema_version was 1 and ensure schema_version is explicitly stamped.
                    if (parsed.schema_version == 1)
                    {
                        for (int i = 0; i < parsed.agents.Count; i++)
                        {
                            parsed.agents[i].elo = Systems_EloCalculator.SanitizeRating(parsed.agents[i].elo + 200.0);
                        }
                    }
                    parsed.schema_version = CURRENT_SCHEMA_VERSION;
                    migrated = true;
                }

                // Sanitize every rating against corruption.
                for (int i = 0; i < parsed.agents.Count; i++)
                {
                    parsed.agents[i].elo = Systems_EloCalculator.SanitizeRating(parsed.agents[i].elo);
                }

                doc = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static AgentLedgerEntry GetOrCreateAgent(LedgerDocument doc, string agentId)
        {
            AgentLedgerEntry existing = doc.agents.FirstOrDefault(
                e => string.Equals(e.agentId, agentId, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return existing;

            var created = new AgentLedgerEntry
            {
                agentId = agentId,
                elo = Systems_EloCalculator.BASE_RATING,
            };
            doc.agents.Add(created);
            return created;
        }

        public static string BackupPath(string path, int index) => $"{path}.bak.{index}";
    }
}
