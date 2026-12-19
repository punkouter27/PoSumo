using System;
using System.Collections.Generic;
using System.Linq;

namespace PoSumo
{
    /// Modular deterministic tournament bracket scheduler (Section 5.1.1).
    /// Supports Single-Elimination, Double-Elimination (upper + lower + grand final),
    /// and Free-For-All (multi-entrant scored heats) with deterministic Elo seeding and
    /// automatic BYE walkover resolution. Pure C# — zero Unity scene/audio dependency.
    /// <summary>
    /// Planned-feature module (currently test-only; live bracket uses <see cref="Systems_TournamentState"/>).
    /// </summary>
    public sealed class Systems_BracketScheduler
    {
        public enum Format
        {
            SingleElimination = 0,
            DoubleElimination = 1,
            FreeForAll = 2,
        }

        public enum BracketLane
        {
            Upper = 0,
            Lower = 1,
            GrandFinal = 2,
            FreeForAllHeat = 3,
        }

        public sealed class Entrant
        {
            public string Id { get; }
            public int Seed { get; set; }
            public float Rating { get; }

            public Entrant(string id, float rating = 1200f)
            {
                Id = string.IsNullOrWhiteSpace(id) ? throw new ArgumentException("Entrant id required.", nameof(id)) : id;
                Rating = rating;
            }
        }

        public sealed class ScheduledMatch
        {
            public int MatchId { get; set; }
            public int Round { get; set; }
            public BracketLane Lane { get; set; }
            public List<string> EntrantIds { get; } = new List<string>();
            public string WinnerId { get; set; }
            public string LoserId { get; set; }
            public bool IsBye { get; set; }
            public bool IsComplete => !string.IsNullOrEmpty(WinnerId);
        }

        public Format ActiveFormat { get; }
        public IReadOnlyList<Entrant> SeededEntrants => _entrants;
        public IReadOnlyList<ScheduledMatch> Matches => _matches;
        public string ChampionId { get; private set; }
        public bool IsComplete => !string.IsNullOrEmpty(ChampionId);

        private readonly List<Entrant> _entrants;
        private readonly List<ScheduledMatch> _matches = new List<ScheduledMatch>();
        private readonly Dictionary<string, int> _seedById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _ffaPoints = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _lowerPool = new List<string>();
        private int _nextMatchId = 1;
        private int _upperRound = 1;
        private int _lowerRound = 1;
        private string _upperChampion;
        private string _lowerChampion;
        private bool _grandFinalResetPending;

        public Systems_BracketScheduler(Format format, IEnumerable<Entrant> entrants, int ffaHeatSize = 4)
        {
            ActiveFormat = format;
            _entrants = (entrants ?? Array.Empty<Entrant>())
                .Where(e => e != null)
                .OrderByDescending(e => e.Rating)
                .ThenBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (int i = 0; i < _entrants.Count; i++)
            {
                _entrants[i].Seed = i + 1;
                _seedById[_entrants[i].Id] = i + 1;
                _ffaPoints[_entrants[i].Id] = 0;
            }

            if (_entrants.Count == 0) return;
            if (_entrants.Count == 1)
            {
                ChampionId = _entrants[0].Id;
                return;
            }

            switch (format)
            {
                case Format.SingleElimination:
                case Format.DoubleElimination:
                    BuildInitialEliminationRound();
                    break;
                case Format.FreeForAll:
                    BuildFfaHeats(Math.Max(2, ffaHeatSize));
                    break;
            }
        }

        /// Returns the next unplayed match, or null when the tournament is complete.
        public ScheduledMatch GetNextPendingMatch()
        {
            for (int i = 0; i < _matches.Count; i++)
            {
                if (!_matches[i].IsComplete) return _matches[i];
            }
            return null;
        }

        /// Deterministic power-of-two standard bracket slot order (e.g. 1v8, 4v5, 2v7, 3v6).
        public static int[] BuildSeedOrder(int bracketSize)
        {
            int size = 1;
            while (size < bracketSize) size <<= 1;
            var order = new List<int> { 1 };
            while (order.Count < size)
            {
                int nextSum = order.Count * 2 + 1;
                var expanded = new List<int>(order.Count * 2);
                for (int i = 0; i < order.Count; i++)
                {
                    int s = order[i];
                    expanded.Add(s);
                    expanded.Add(nextSum - s);
                }
                order = expanded;
            }
            return order.ToArray();
        }

        /// Reports a 1v1 match outcome (null winner = draw -> higher seed wins deterministically).
        public void ReportResult(int matchId, string winnerId)
        {
            ScheduledMatch match = _matches.FirstOrDefault(m => m.MatchId == matchId);
            if (match == null || match.IsComplete) return;

            if (ActiveFormat == Format.FreeForAll)
            {
                ReportFfaHeatResult(matchId, new[] { winnerId ?? match.EntrantIds[0] });
                return;
            }

            string a = match.EntrantIds[0];
            string b = match.EntrantIds.Count > 1 ? match.EntrantIds[1] : null;
            string resolvedWinner;
            string resolvedLoser;

            if (string.IsNullOrEmpty(b))
            {
                resolvedWinner = a;
                resolvedLoser = null;
            }
            else if (string.IsNullOrEmpty(winnerId))
            {
                // Draw tie-break goes deterministically to the higher (smaller number) seed.
                bool aHigher = SeedOf(a) <= SeedOf(b);
                resolvedWinner = aHigher ? a : b;
                resolvedLoser = aHigher ? b : a;
            }
            else if (string.Equals(winnerId, a, StringComparison.OrdinalIgnoreCase))
            {
                resolvedWinner = a;
                resolvedLoser = b;
            }
            else
            {
                resolvedWinner = b;
                resolvedLoser = a;
            }

            match.WinnerId = resolvedWinner;
            match.LoserId = resolvedLoser;

            if (ActiveFormat == Format.SingleElimination)
            {
                AdvanceSingleElimination();
            }
            else if (ActiveFormat == Format.DoubleElimination)
            {
                AdvanceDoubleElimination(match);
            }
        }

        /// Reports ordered finishing ranks for a Free-For-All heat (1st gets N pts, 2nd gets N-1, ...).
        public void ReportFfaHeatResult(int matchId, IReadOnlyList<string> rankedEntrantIds)
        {
            ScheduledMatch match = _matches.FirstOrDefault(m => m.MatchId == matchId);
            if (match == null || match.IsComplete || rankedEntrantIds == null || rankedEntrantIds.Count == 0) return;

            int maxPts = match.EntrantIds.Count;
            for (int i = 0; i < rankedEntrantIds.Count; i++)
            {
                string id = rankedEntrantIds[i];
                if (_ffaPoints.ContainsKey(id))
                {
                    _ffaPoints[id] += Math.Max(1, maxPts - i);
                }
            }
            match.WinnerId = rankedEntrantIds[0];
            match.LoserId = rankedEntrantIds[rankedEntrantIds.Count - 1];

            if (_matches.All(m => m.IsComplete))
            {
                ChampionId = _ffaPoints
                    .OrderByDescending(kv => kv.Value)
                    .ThenBy(kv => SeedOf(kv.Key))
                    .First().Key;
            }
        }

        public IReadOnlyDictionary<string, int> GetFfaStandings() => _ffaPoints;

        private void BuildInitialEliminationRound()
        {
            int size = 1;
            while (size < _entrants.Count) size <<= 1;
            int[] slots = BuildSeedOrder(size);

            for (int i = 0; i < slots.Length; i += 2)
            {
                string a = slots[i] <= _entrants.Count ? _entrants[slots[i] - 1].Id : null;
                string b = slots[i + 1] <= _entrants.Count ? _entrants[slots[i + 1] - 1].Id : null;

                var m = new ScheduledMatch
                {
                    MatchId = _nextMatchId++,
                    Round = 1,
                    Lane = BracketLane.Upper,
                };
                if (a != null) m.EntrantIds.Add(a);
                if (b != null) m.EntrantIds.Add(b);
                if (m.EntrantIds.Count == 1)
                {
                    m.IsBye = true;
                    m.WinnerId = m.EntrantIds[0];
                }
                _matches.Add(m);
            }

            if (ActiveFormat == Format.SingleElimination) AdvanceSingleElimination();
            else AdvanceDoubleElimination(null);
        }

        private void BuildFfaHeats(int heatSize)
        {
            for (int i = 0; i < _entrants.Count; i += heatSize)
            {
                var m = new ScheduledMatch
                {
                    MatchId = _nextMatchId++,
                    Round = 1,
                    Lane = BracketLane.FreeForAllHeat,
                };
                for (int j = i; j < Math.Min(_entrants.Count, i + heatSize); j++)
                {
                    m.EntrantIds.Add(_entrants[j].Id);
                }
                if (m.EntrantIds.Count == 1)
                {
                    m.IsBye = true;
                    m.WinnerId = m.EntrantIds[0];
                    _ffaPoints[m.EntrantIds[0]] += heatSize;
                }
                _matches.Add(m);
            }
        }

        private void AdvanceSingleElimination()
        {
            while (true)
            {
                var roundMatches = _matches.Where(m => m.Lane == BracketLane.Upper && m.Round == _upperRound).ToList();
                if (roundMatches.Count == 0 || roundMatches.Any(m => !m.IsComplete)) return;

                if (roundMatches.Count == 1)
                {
                    ChampionId = roundMatches[0].WinnerId;
                    return;
                }

                _upperRound++;
                for (int i = 0; i < roundMatches.Count; i += 2)
                {
                    var next = new ScheduledMatch
                    {
                        MatchId = _nextMatchId++,
                        Round = _upperRound,
                        Lane = BracketLane.Upper,
                    };
                    next.EntrantIds.Add(roundMatches[i].WinnerId);
                    if (i + 1 < roundMatches.Count) next.EntrantIds.Add(roundMatches[i + 1].WinnerId);
                    else
                    {
                        next.IsBye = true;
                        next.WinnerId = next.EntrantIds[0];
                    }
                    _matches.Add(next);
                }
            }
        }

        private void AdvanceDoubleElimination(ScheduledMatch justFinished)
        {
            if (justFinished != null)
            {
                if (justFinished.Lane == BracketLane.Upper && !string.IsNullOrEmpty(justFinished.LoserId))
                {
                    _lowerPool.Add(justFinished.LoserId);
                }
                else if (justFinished.Lane == BracketLane.GrandFinal)
                {
                    // If lower-bracket champion beats upper champion on first Grand Final, schedule bracket reset.
                    if (!_grandFinalResetPending && string.Equals(justFinished.WinnerId, _lowerChampion, StringComparison.OrdinalIgnoreCase))
                    {
                        _grandFinalResetPending = true;
                        var reset = new ScheduledMatch
                        {
                            MatchId = _nextMatchId++,
                            Round = justFinished.Round + 1,
                            Lane = BracketLane.GrandFinal,
                        };
                        reset.EntrantIds.Add(_upperChampion);
                        reset.EntrantIds.Add(_lowerChampion);
                        _matches.Add(reset);
                        return;
                    }

                    ChampionId = justFinished.WinnerId;
                    return;
                }
            }

            // Advance Upper bracket when current upper round finishes.
            var upperCur = _matches.Where(m => m.Lane == BracketLane.Upper && m.Round == _upperRound).ToList();
            if (upperCur.Count > 0 && upperCur.All(m => m.IsComplete) && string.IsNullOrEmpty(_upperChampion))
            {
                if (upperCur.Count == 1)
                {
                    _upperChampion = upperCur[0].WinnerId;
                }
                else
                {
                    _upperRound++;
                    for (int i = 0; i < upperCur.Count; i += 2)
                    {
                        var next = new ScheduledMatch { MatchId = _nextMatchId++, Round = _upperRound, Lane = BracketLane.Upper };
                        next.EntrantIds.Add(upperCur[i].WinnerId);
                        if (i + 1 < upperCur.Count) next.EntrantIds.Add(upperCur[i + 1].WinnerId);
                        else { next.IsBye = true; next.WinnerId = next.EntrantIds[0]; }
                        _matches.Add(next);
                    }
                }
            }

            // Advance Lower bracket once all currently scheduled lower matches are done.
            var activeLower = _matches.Where(m => m.Lane == BracketLane.Lower && !m.IsComplete).ToList();
            if (activeLower.Count == 0 && string.IsNullOrEmpty(_lowerChampion))
            {
                var prevLower = _matches.Where(m => m.Lane == BracketLane.Lower && m.Round == _lowerRound).ToList();
                var survivors = prevLower.Select(m => m.WinnerId).Where(id => !string.IsNullOrEmpty(id)).ToList();
                if (prevLower.Count > 0) _lowerRound++;

                survivors.AddRange(_lowerPool);
                _lowerPool.Clear();

                if (survivors.Count >= 2)
                {
                    for (int i = 0; i < survivors.Count; i += 2)
                    {
                        var lm = new ScheduledMatch { MatchId = _nextMatchId++, Round = _lowerRound, Lane = BracketLane.Lower };
                        lm.EntrantIds.Add(survivors[i]);
                        if (i + 1 < survivors.Count) lm.EntrantIds.Add(survivors[i + 1]);
                        else { lm.IsBye = true; lm.WinnerId = lm.EntrantIds[0]; }
                        _matches.Add(lm);
                    }
                }
                else if (survivors.Count == 1 && !string.IsNullOrEmpty(_upperChampion))
                {
                    _lowerChampion = survivors[0];
                }
                else if (survivors.Count == 1)
                {
                    // Hold lone lower survivor until another upper loser drops in.
                    _lowerPool.Add(survivors[0]);
                }
            }

            // Schedule Grand Final once both Upper and Lower champions are crowned.
            if (!string.IsNullOrEmpty(_upperChampion) && !string.IsNullOrEmpty(_lowerChampion)
                && !_matches.Any(m => m.Lane == BracketLane.GrandFinal))
            {
                var gf = new ScheduledMatch
                {
                    MatchId = _nextMatchId++,
                    Round = _upperRound + 1,
                    Lane = BracketLane.GrandFinal,
                };
                gf.EntrantIds.Add(_upperChampion);
                gf.EntrantIds.Add(_lowerChampion);
                _matches.Add(gf);
            }
        }

        private int SeedOf(string id) => _seedById.TryGetValue(id, out int s) ? s : int.MaxValue;
    }
}
