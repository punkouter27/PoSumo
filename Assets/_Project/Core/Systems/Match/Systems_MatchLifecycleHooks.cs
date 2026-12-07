using System;
using UnityEngine;

namespace PoSumo
{
    /// Decoupled match lifecycle hooks (`onMatchStart`, `onRoundEnd`, `onMatchComplete`)
    /// (Section 5.1.3). Separates persistence, Elo tracking, analytics, and bracket scheduling
    /// from rendering and audio playback.
    public sealed class Systems_MatchLifecycleHooks : MonoBehaviour
    {
        public readonly struct MatchStartPayload
        {
            public readonly string MatchId;
            public readonly string FighterA;
            public readonly string FighterB;
            public readonly int PointsToWin;
            public readonly bool IsTournament;

            public MatchStartPayload(string matchId, string fighterA, string fighterB, int pointsToWin, bool isTournament)
            {
                MatchId = matchId;
                FighterA = fighterA;
                FighterB = fighterB;
                PointsToWin = pointsToWin;
                IsTournament = isTournament;
            }
        }

        public readonly struct RoundEndPayload
        {
            public readonly string MatchId;
            public readonly int RoundNumber;
            public readonly string WinnerId;
            public readonly string LoserId;
            public readonly bool IsDraw;
            public readonly float DurationSeconds;

            public RoundEndPayload(string matchId, int roundNumber, string winnerId, string loserId, bool isDraw, float durationSeconds)
            {
                MatchId = matchId;
                RoundNumber = roundNumber;
                WinnerId = winnerId;
                LoserId = loserId;
                IsDraw = isDraw;
                DurationSeconds = durationSeconds;
            }
        }

        public readonly struct MatchCompletePayload
        {
            public readonly string MatchId;
            public readonly string FighterA;
            public readonly string FighterB;
            public readonly string WinnerId;
            public readonly string LoserId;
            public readonly int ScoreA;
            public readonly int ScoreB;
            public readonly bool IsDraw;

            public MatchCompletePayload(string matchId, string fighterA, string fighterB, string winnerId, string loserId, int scoreA, int scoreB, bool isDraw)
            {
                MatchId = matchId;
                FighterA = fighterA;
                FighterB = fighterB;
                WinnerId = winnerId;
                LoserId = loserId;
                ScoreA = scoreA;
                ScoreB = scoreB;
                IsDraw = isDraw;
            }
        }

        public static event Action<MatchStartPayload> OnMatchStart;
        public static event Action<RoundEndPayload> OnRoundEnd;
        public static event Action<MatchCompletePayload> OnMatchComplete;

        private Systems_GameMatchManager _manager;
        private string _activeMatchId;
        private int _roundNumber;
        private float _roundStartTime;
        private int _scoreA;
        private int _scoreB;
        private bool _matchStarted;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            OnMatchStart = null;
            OnRoundEnd = null;
            OnMatchComplete = null;
        }

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager == null) return;

            _manager.RoundStarted += HandleRoundStarted;
            _manager.RoundEnded += HandleRoundEnded;
            _manager.MatchEnded += HandleMatchEnded;
        }

        private void OnDisable()
        {
            if (_manager != null)
            {
                _manager.RoundStarted -= HandleRoundStarted;
                _manager.RoundEnded -= HandleRoundEnded;
                _manager.MatchEnded -= HandleMatchEnded;
            }
        }

        public static void EmitMatchStart(MatchStartPayload payload) => OnMatchStart?.Invoke(payload);
        public static void EmitRoundEnd(RoundEndPayload payload) => OnRoundEnd?.Invoke(payload);
        public static void EmitMatchComplete(MatchCompletePayload payload) => OnMatchComplete?.Invoke(payload);

        private void HandleRoundStarted()
        {
            _roundNumber++;
            _roundStartTime = Time.time;
            if (!_matchStarted)
            {
                _matchStarted = true;
                _activeMatchId = Guid.NewGuid().ToString("N");
                string a = _manager.wrestlerA != null ? _manager.wrestlerA.behaviorName : "A";
                string b = _manager.wrestlerB != null ? _manager.wrestlerB.behaviorName : "B";
                EmitMatchStart(new MatchStartPayload(_activeMatchId, a, b, _manager.pointsToWin, false));
            }
        }

        private void HandleRoundEnded(Agent_Biped winner, Agent_Biped loser)
        {
            if (winner == _manager.wrestlerA) _scoreA++;
            else if (winner == _manager.wrestlerB) _scoreB++;

            EmitRoundEnd(new RoundEndPayload(
                _activeMatchId ?? string.Empty,
                _roundNumber,
                winner != null ? winner.behaviorName : null,
                loser != null ? loser.behaviorName : null,
                winner == null,
                Mathf.Max(0f, Time.time - _roundStartTime)));
        }

        private void HandleMatchEnded(Agent_Biped winner)
        {
            string a = _manager.wrestlerA != null ? _manager.wrestlerA.behaviorName : "A";
            string b = _manager.wrestlerB != null ? _manager.wrestlerB.behaviorName : "B";
            string winnerId = winner != null ? winner.behaviorName : null;
            string loserId = winner == null ? null : (winner == _manager.wrestlerA ? b : a);
            EmitMatchComplete(new MatchCompletePayload(
                _activeMatchId ?? string.Empty,
                a,
                b,
                winnerId,
                loserId,
                _scoreA,
                _scoreB,
                winner == null));
            _matchStarted = false;
            _roundNumber = 0;
            _scoreA = 0;
            _scoreB = 0;
        }
    }
}
