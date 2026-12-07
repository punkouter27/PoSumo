using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoSumo
{
    /// Combines:
    ///   - #11 Minimal-Bout Swiss / Information-Gain Elo Tournament Planner
    ///   - #7 Prioritized Self-Play & Elo-Uncertainty Opponent Scorer
    ///
    /// For an 8-fighter roster, full round-robin requires 28 bouts per pass.
    /// Information-gain Swiss pairing converges Elo order in 3-4 rounds (12-16 bouts,
    /// ~50% fewer headless evaluations) by pairing close-Elo / high-uncertainty
    /// opponents while preventing rematches until the pool is exhausted.
    public static class Systems_SwissTournamentPlanner
    {
        public readonly struct FighterStanding
        {
            public readonly string FighterId;
            public readonly float Elo;
            public readonly int Wins;
            public readonly int Losses;

            public int GamesPlayed => Wins + Losses;
            public float WinRate => GamesPlayed > 0 ? (float)Wins / GamesPlayed : 0.5f;
            public float Uncertainty => 1f / Mathf.Sqrt(GamesPlayed + 1f);

            public FighterStanding(string fighterId, float elo, int wins, int losses)
            {
                FighterId = fighterId ?? string.Empty;
                Elo = elo;
                Wins = Math.Max(0, wins);
                Losses = Math.Max(0, losses);
            }
        }

        public readonly struct PlannedPairing
        {
            public readonly string FighterA;
            public readonly string FighterB;
            public readonly float InformationGainScore;

            public PlannedPairing(string fighterA, string fighterB, float infoGain)
            {
                FighterA = fighterA;
                FighterB = fighterB;
                InformationGainScore = infoGain;
            }
        }

        public readonly struct OpponentPriority
        {
            public readonly string OpponentId;
            public readonly float Weight;

            public OpponentPriority(string opponentId, float weight)
            {
                OpponentId = opponentId;
                Weight = weight;
            }
        }

        public static string CanonicalPairKey(string a, string b)
        {
            string left = a ?? string.Empty;
            string right = b ?? string.Empty;
            return string.CompareOrdinal(left, right) <= 0
                ? left + "|" + right
                : right + "|" + left;
        }

        /// Information-gain utility for pairing A vs B: peaks when both have close Elo
        /// (expected score near 0.5 -> maximal Shannon entropy) and high rating uncertainty.
        public static float ScorePairingInfoGain(in FighterStanding a, in FighterStanding b)
        {
            float expectedA = (float)Systems_EloCalculator.ExpectedScore(a.Elo, b.Elo);
            // Binary entropy proxy: 4 * p * (1 - p) in [0, 1], peaking at p = 0.5.
            float entropyProxy = 4f * expectedA * (1f - expectedA);
            float avgUncertainty = 0.5f * (a.Uncertainty + b.Uncertainty);
            return entropyProxy * (0.5f + avgUncertainty);
        }

        /// #11: Generates one deterministic Swiss round maximizing information gain
        /// while avoiding already-played matchups whenever possible.
        public static List<PlannedPairing> GenerateNextRoundPairings(
            IReadOnlyList<FighterStanding> standings,
            ISet<string> playedPairKeys = null)
        {
            var result = new List<PlannedPairing>();
            if (standings == null || standings.Count < 2) return result;

            // Sort deterministically: highest Elo first, then highest wins, then FighterId.
            var sorted = new List<FighterStanding>(standings);
            sorted.Sort((x, y) =>
            {
                int eloCmp = y.Elo.CompareTo(x.Elo);
                if (eloCmp != 0) return eloCmp;
                int winCmp = y.Wins.CompareTo(x.Wins);
                if (winCmp != 0) return winCmp;
                return string.CompareOrdinal(x.FighterId, y.FighterId);
            });

            var used = new bool[sorted.Count];
            for (int i = 0; i < sorted.Count; i++)
            {
                if (used[i]) continue;

                int bestIdx = -1;
                float bestScore = float.NegativeInfinity;
                bool bestIsRematch = true;

                for (int j = i + 1; j < sorted.Count; j++)
                {
                    if (used[j]) continue;
                    string key = CanonicalPairKey(sorted[i].FighterId, sorted[j].FighterId);
                    bool rematch = playedPairKeys != null && playedPairKeys.Contains(key);
                    float gain = ScorePairingInfoGain(sorted[i], sorted[j]);

                    // Strictly prefer non-rematches; break ties by highest information gain.
                    if (!rematch && bestIsRematch)
                    {
                        bestIdx = j;
                        bestScore = gain;
                        bestIsRematch = false;
                    }
                    else if (rematch == bestIsRematch && gain > bestScore)
                    {
                        bestIdx = j;
                        bestScore = gain;
                    }
                }

                if (bestIdx >= 0)
                {
                    used[i] = true;
                    used[bestIdx] = true;
                    result.Add(new PlannedPairing(sorted[i].FighterId, sorted[bestIdx].FighterId, bestScore));
                }
            }

            return result;
        }

        /// #7: Computes normalized prioritized self-play opponent sampling weights for
        /// `focalFighterId`, prioritizing high-uncertainty, close-Elo, and tougher opponents.
        public static List<OpponentPriority> ComputeSelfPlayWeights(
            IReadOnlyList<FighterStanding> standings,
            string focalFighterId)
        {
            var weights = new List<OpponentPriority>();
            if (standings == null || standings.Count == 0) return weights;

            FighterStanding focal = new FighterStanding(focalFighterId, (float)Systems_EloCalculator.BASE_RATING, 0, 0);
            for (int i = 0; i < standings.Count; i++)
            {
                if (string.Equals(standings[i].FighterId, focalFighterId, StringComparison.Ordinal))
                {
                    focal = standings[i];
                    break;
                }
            }

            float total = 0f;
            var raw = new List<OpponentPriority>(standings.Count);
            for (int i = 0; i < standings.Count; i++)
            {
                FighterStanding cand = standings[i];
                if (string.Equals(cand.FighterId, focalFighterId, StringComparison.Ordinal))
                {
                    continue;
                }

                float eloGap = Mathf.Abs(cand.Elo - focal.Elo);
                float closeness = Mathf.Exp(-eloGap / 250f);
                // Slightly boost opponents ranked above focal (win-rate deficit focus).
                float challengeBoost = cand.Elo >= focal.Elo ? 1.25f : 0.90f;
                float uncertaintyBoost = 0.5f + cand.Uncertainty;
                float w = Mathf.Max(0.05f, closeness * challengeBoost * uncertaintyBoost);
                raw.Add(new OpponentPriority(cand.FighterId, w));
                total += w;
            }

            if (total <= 0f) return weights;
            for (int i = 0; i < raw.Count; i++)
            {
                weights.Add(new OpponentPriority(raw[i].OpponentId, raw[i].Weight / total));
            }
            return weights;
        }
    }
}
