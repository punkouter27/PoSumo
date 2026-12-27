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
            bool offerResume = _hasSaved && !BracketLocked;
            if (_resumeButton != null)
            {
                _resumeButton.style.display = offerResume ? DisplayStyle.Flex : DisplayStyle.None;
            }
            _actionButton.style.fontSize = Systems_UiKit.FONT_LEAD;
            if (_quickButton != null) _quickButton.style.fontSize = Systems_UiKit.FONT_LEAD;
            RefreshSpotlight();

            // The promotion banner and the career view both move after every bout,
            // and this screen is shown again between matches — so both are
            // refreshed here rather than only at build time. The career view only
            // rebuilds when its pane is on screen: no point repainting a hidden
            // pane on every drag (SelectTab rebuilds it on entry anyway).
            RefreshRankNews();
            if (_activeTab == TAB_RECORD)
            {
                _careerScreen?.Rebuild();
            }

            // Only meaningful mid-bracket: before START there is nothing to step
            // through, and once a champion is crowned nothing is left to play.
            bool running = Systems_TournamentState.Active && !Systems_TournamentState.IsComplete;
            if (_autoButton != null)
            {
                _autoButton.style.display = running ? DisplayStyle.Flex : DisplayStyle.None;
                // Compact (checklist #2): the footer row splits its width three
                // ways at FONT_LEAD, and the old two-clause caption clipped. The
                // status line above still says what stepping manually does.
                _autoButton.text = _autoPlay ? "AUTO: ON" : "AUTO: OFF";
            }

            if (Systems_TournamentState.IsComplete)
            {
                var champion = Systems_TournamentState.Champion;
                _statusLabel.text = $"CHAMPION — {champion.behaviorName.ToUpperInvariant()}"
                                    + $"  ·  ELO {Systems_TournamentElo.Get(champion.behaviorName):F0}"
                                    + $"  ·  {Systems_TournamentElo.Titles(champion.behaviorName)} TITLE"
                                    + (Systems_TournamentElo.Titles(champion.behaviorName) == 1 ? "" : "S");
                _statusLabel.style.color = champion.teamColor;
                _actionButton.text = "NEW TOURNAMENT";
                return;
            }

            if (Systems_TournamentState.Active)
            {
                Systems_TournamentState.GetEntrants(Systems_TournamentState.CurrentMatch, out var a, out var b);
                string aName = a != null ? a.behaviorName.ToUpperInvariant() : "?";
                string bName = b != null ? b.behaviorName.ToUpperInvariant() : "?";
                // No arena suffix any more: every bout is on the same clay, so
                // naming it on every line was noise rather than information.
                // BOUTS, not match slots — a bye is a walkover nobody plays.
                _statusLabel.text = $"BOUT {Systems_TournamentState.BoutsPlayed + 1} of " +
                                    $"{Systems_TournamentState.BoutCount} — {aName} v {bName}";
                _statusLabel.style.color = Systems_UiKit.Gold;
                _actionButton.text = _autoPlay ? "PLAYING…" : "PLAY MATCH";
                return;
            }

            // Built from the same constants the bracket actually runs on. The
            // entrant count and the best-of were a hardcoded sentence, so editing
            // tournamentPointsToWin on GameTuning.asset — which is exactly what
            // the project's tuning convention tells you to do — left this screen
            // stating a rule the game no longer followed.
            // SLOTS, fighters and BYES, each counted off the live draw. SEED_COUNT
            // is 16; a roster short of that draws byes and this says how many.
            _statusLabel.style.color = Systems_UiKit.Gold;
            if (offerResume)
            {
                // The saved bracket outranks the draw summary: it is the reason
                // there are three buttons, and the only place that says what
                // RESUME would resume.
                _statusLabel.text = $"saved bracket · bout {_saved.BoutNumber} of {_saved.BoutCount} — " +
                                    $"{_saved.FighterA.ToUpperInvariant()} v {_saved.FighterB.ToUpperInvariant()}";
                _actionButton.text = "NEW";
                return;
            }
            int byes = Systems_TournamentState.ByeCount;
            string byeClause = byes == 0 ? string.Empty : byes == 1 ? " · 1 bye" : $" · {byes} byes";
            // ONE LINE at 720pt, and that is a layout constraint, not a taste:
            // with the bye clause added to the old sentence it wrapped, and the
            // second line took 35pt out of a 4:3 pane that had none to give
            // (HudOverflowAudit, 1200x1600). "single elimination" is what went —
            // a bracket drawn on the screen above already says it.
            _statusLabel.text = $"{Systems_TournamentState.SEED_COUNT} slots · "
                                + $"{Systems_TournamentState.FighterCount} fighters" + byeClause
                                + BestOfClause();
            // START, not START TOURNAMENT. The button shares its row with
            // RESHUFFLE, so it is half the panel wide, and at FONT_TITLE the long
            // caption is wider than that on every phone aspect — it rendered as
            // "TART TOURNAMEN", clipped at both ends. The status line directly
            // above already says what is being started.
            _actionButton.text = "START";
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
            if (_settingsOpen || _quickOpen || _onboardOpen)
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
                if (_quickOpen) ToggleQuickMatch();
                else if (_onboardOpen) ShowOnboarding(false);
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
            if (_onboardOpen) ShowOnboarding(false);
            OnAction();
        }

        private void OnAction()
        {
            if (Systems_TournamentState.IsComplete)
            {
                OnReset();
                return;
            }
            if (!Systems_TournamentState.Active)
            {
                if (!Systems_TournamentState.SeedsReady())
                {
                    _statusLabel.text = "a bracket needs at least two fighters";
                    return;
                }
                // Writes bracket.json over any saved bracket, so the offer to
                // resume the old one is gone the moment a new one starts.
                Systems_TournamentState.BeginTournament();
                _hasSaved = false;
            }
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
            if (_quickOpen) ToggleQuickMatch();
            if (_onboardOpen) ShowOnboarding(false);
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

        /// RESUME, reachable without a pointer — same reason as PressAction.
        public void PressResume() => OnResume();

        /// True while a saved bracket is on offer. Read by the harness and the
        /// screenshot flow; the button itself is the player's view of it.
        public bool ResumeOffered => _hasSaved && !BracketLocked;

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
