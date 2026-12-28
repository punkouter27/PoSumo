using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace PoSumo
{
    public sealed partial class Systems_TournamentBracket : MonoBehaviour
    {
        private void Refresh()
        {
            for (int seedSlotIndex = 0; seedSlotIndex < _seedSlots.Count; seedSlotIndex++)
            {
                int seedIndex = (int)_seedSlots[seedSlotIndex].userData;
                ApplyTreeChip(_seedSlots[seedSlotIndex], Systems_TournamentState.GetSeed(seedIndex), EMPTY_BYE, -1);
            }
            for (int winnerSlotIndex = 0; winnerSlotIndex < _winnerSlots.Count; winnerSlotIndex++)
            {
                int matchIndex = (int)_winnerSlots[winnerSlotIndex].userData;
                // GetAdvancing, not GetWinner: a bye shows who it carries through
                // as soon as the draw exists, not only once START has settled it.
                ApplyTreeChip(_winnerSlots[winnerSlotIndex],
                              Systems_TournamentState.GetAdvancing(matchIndex), EMPTY_UNDECIDED, matchIndex);
            }
            HighlightCurrentBout();
            RefreshBoutNews();

            DisplayStyle seedingControls = BracketLocked ? DisplayStyle.None : DisplayStyle.Flex;
            if (_seedingGroup != null) _seedingGroup.style.display = seedingControls;
            _actionButton.style.fontSize = Systems_UiKit.FONT_LEAD;
            if (Systems_TournamentState.IsComplete)
            {
                _actionButton.text = "NEW TOURNAMENT";
            }
            else if (Systems_TournamentState.Active)
            {
                _actionButton.text = _autoPlay ? "PLAY NOW" : "NEXT BOUT";
            }
            else
            {
                _actionButton.text = "START";
            }
            RefreshSpotlight();

            RefreshRankNews();
            if (_activeTab == TAB_RECORD)
            {
                _careerScreen?.Rebuild();
            }

            if (Systems_TournamentState.IsComplete)
            {
                var champion = Systems_TournamentState.Champion;
                int titles = Systems_TournamentElo.Titles(champion.behaviorName);
                _statusLabel.text = $"CHAMPION — {champion.behaviorName.ToUpperInvariant()}"
                                    + $"  ·  ELO {Systems_TournamentElo.Get(champion.behaviorName):F0}"
                                    + $"  ·  {titles} TITLE"
                                    + (titles == 1 ? "" : "S");
                _statusLabel.style.color = champion.teamColor;
                return;
            }

            if (Systems_TournamentState.Active)
            {
                Systems_TournamentState.GetEntrants(Systems_TournamentState.CurrentMatch, out var a, out var b);
                string aName = a != null ? a.behaviorName.ToUpperInvariant() : "?";
                string bName = b != null ? b.behaviorName.ToUpperInvariant() : "?";
                _statusLabel.text = $"BOUT {Systems_TournamentState.BoutsPlayed + 1} of " +
                                    $"{Systems_TournamentState.BoutCount} — {aName} v {bName}";
                _statusLabel.style.color = Systems_UiKit.Gold;
                return;
            }

            _statusLabel.style.color = Systems_UiKit.Gold;
            _statusLabel.text = $"{Systems_TournamentState.FighterCount}-PLAYER TOURNAMENT  ·  ELO RANKED";
        }

        /// Once the bracket is seeded and running, matches chain on their own —
        /// the user seeds the field, then watches the whole tournament play out.
        private float _lastBracketAspect = -1f;

        private void Update()
        {
            ReadKeys();
            float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 1.77f;
            if (Mathf.Abs(aspect - _lastBracketAspect) > 0.05f)
            {
                _lastBracketAspect = aspect;
                ApplyResponsiveBracketLayout(Screen.width, Screen.height);
            }
            // An open modal holds the bracket: auto-play launching the
            // next bout out from under a player who is half way through changing
            // a setting or picking a Quick Match would throw the modal away.
            if (_settingsOpen || _quickMatchOpen || _onboardingOpen)
            {
                _autoTimer = 0f;
                return;
            }
            if (!_autoPlay) return;
            if (!Systems_TournamentState.Active || Systems_TournamentState.IsComplete) return;
            _autoTimer += Time.deltaTime;
            if (_autoTimer >= _betweenMatchSeconds)
            {
                _autoTimer = 0f;
                LaunchCurrentMatch();
            }
        }

        /// F3 toggles the fighter debug panel — the DBG chip's own Toggle, as in
        /// the arena — and Escape (the Android back key) closes an open settings
        /// sheet: back dismisses what the menu button opened. The static keyboard
        /// device, like Systems_GameMatchManager; there is no action asset.
        private void ReadKeys()
        {
#if ENABLE_INPUT_SYSTEM
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
            {
                return;
            }
            // F3, as in the arena: TAB is the diagnostics overlay's (Systems_DiagOverlay).
            if (keyboard.f3Key.wasPressedThisFrame && _agentDebug != null)
            {
                _agentDebug.Toggle();
            }
            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                if (_onboardingOpen) ShowOnboarding(false);
                else if (_quickMatchOpen) ToggleQuickMatch();
                else if (_settingsOpen) ToggleSettings();
            }
#endif
        }

        /// The START / PLAY MATCH / RESET action, reachable without a pointer.
        ///
        /// The button is a UI Toolkit `clicked` callback, so until this existed the
        /// only way to begin a tournament was a real tap: MatchTestHarness could
        /// chain exhibition matches but could not touch the bracket at all, which
        /// left the path the shipped game always takes — boot into SCN_TOURNAMENT,
        /// press START — with no automated coverage. That is how two
        /// NullReferenceExceptions per bout survived in it unnoticed.
        public void PressAction()
        {
            OnAction();
        }

        private void OnAction()
        {
            // Mid-tournament: advance to the current bout instead of wiping progress
            // (fixes soft-lock when PLAY MATCHES AUTOMATICALLY is OFF).
            if (Systems_TournamentState.Active && !Systems_TournamentState.IsComplete)
            {
                _autoTimer = 0f;
                LaunchCurrentMatch();
                return;
            }
            if (Systems_TournamentState.IsComplete)
            {
                OnReset();
            }
            if (!Systems_TournamentState.SeedsReady())
            {
                _statusLabel.text = "a bracket needs at least two fighters";
                return;
            }
            _autoTimer = 0f;
            Systems_TournamentState.BeginTournament();
            _hasSaved = false;
            LaunchCurrentMatch();
        }

        /// Restore the bracket the app was closed in the middle of. From here it
        /// is an ordinary running bracket: auto-play launches its next bout after
        /// the usual pause, or PLAY MATCH does with AUTO off.
        private void OnResume()
        {
            bool resumed = Systems_TournamentState.TryResume(_roster);
            _hasSaved = false;
            _autoTimer = 0f;
            Refresh();
            if (!resumed)
            {
                _statusLabel.text = "the saved bracket could not be restored";
            }
            else
            {
                Systems_Log.Info($"[TOURNAMENT] resumed saved bracket at bout " +
                                 $"{Systems_TournamentState.BoutsPlayed + 1}/{Systems_TournamentState.BoutCount}");
            }
        }

        /// Demo mode (Systems_DemoMode): the bracket plays itself. Auto-play goes
        /// on, an open settings sheet closes, and an idle or finished bracket is
        /// started exactly as START would — so the showcase is real bouts.
        public void BeginDemo()
        {
            if (_settingsOpen)
            {
                ToggleSettings();
            }
            if (!_autoPlay)
            {
                _autoPlay = true;
                _autoTimer = 0f;
                Refresh();
            }
            if (!Systems_TournamentState.Active || Systems_TournamentState.IsComplete)
            {
                OnAction();
            }
        }

        /// Kept for API compatibility; simplified UI always offers NEW only.
        public void PressResume() => OnResume();

        /// Always false in the simplified NEW-only flow.
        public bool ResumeOffered => false;

        private void LaunchCurrentMatch()
        {
            SceneManager.LoadScene(ARENA_SCENE);
        }

        /// " · best of N per match", derived from the tuning asset. Omitted rather
        /// than guessed when no asset is assigned, so the line can never be wrong.
        private string BestOfClause()
        {
            if (_tuning == null || _tuning.tournamentPointsToWin < 1)
            {
                return string.Empty;
            }
            return $" · best of {_tuning.tournamentPointsToWin * 2 - 1} per match";
        }

        /// Flip between watching the bracket play itself and stepping it by hand.
        /// Resets the between-match timer so turning AUTO back on does not fire a
        /// match instantly with whatever the timer had already accumulated.
        private void ToggleAuto()
        {
            _autoPlay = !_autoPlay;
            _autoTimer = 0f;
            Refresh();
        }

        private void OnReset()
        {
            Systems_TournamentState.ResetAll();
            // Wipe accumulated bruises and KO blood so a new bracket starts on
            // clean bodies. Systems_BodyDamage.ClearAll has documented that this
            // is its call site since it was written, but nothing ever called it:
            // damage is keyed by behaviour name in a static store that only clears
            // at play-session start, so every fighter carried the previous
            // tournament's blood into the next one — and into exhibition matches.
            Systems_BodyDamage.ClearAll();
            Systems_RingBlood.ClearAll();
            Systems_ClayWear.ClearAll();
            Systems_TournamentState.AutoSeed(_roster);
            Refresh();
        }
    }
}
