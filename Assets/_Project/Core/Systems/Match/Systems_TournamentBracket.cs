using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace PoSumo
{
    /// March-Madness style bracket screen for a single-elimination tournament
    /// in an 8-slot frame, drawn as a TREE: four seeds down
    /// the left edge and four down the right, each round one column further in,
    /// and the final with the champion in the centre. The bracket auto-seeds each
    /// character ONCE by tournament Elo on the chart (1v8, 4v5, 2v7, 3v6)
    /// and leaves the bottom seeds as BYES; the user can
    /// drag one seed onto another to swap them before starting. Pressing START
    /// plays the whole bracket unattended: each real bout is played in SCN_SUMO,
    /// the winner is filled in on return, and the next bout launches after a
    /// short pause. A bye advances its fighter without loading the arena.
    ///
    /// Every chip carries the fighter's TOURNAMENT Elo (Systems_TournamentElo,
    /// separate from the career rating), and a decided bout's winner chip shows
    /// the points it took.
    ///
    /// UI Toolkit, built in code — same approach as the fight HUD, so there is no
    /// UXML/USS asset to keep in sync.
    public sealed partial class Systems_TournamentBracket : MonoBehaviour
    {
        [Tooltip("Characters available as entrants. Each is seeded exactly once; with fewer than 8 the spare slots are byes.")]
        [SerializeField] private Agent_CharacterDefinition[] _roster;
        [SerializeField] private PanelSettings _panelSettings;
        [Tooltip("Shared match tuning. Only used to state the correct best-of on this screen, so the status line cannot drift from the rule the matches actually run.")]
        [SerializeField] private Systems_GameTuning _tuning;
        // Every bout is fought in SCN_SUMO. The bracket used to rotate across
        // SCN_SUMO / SCN_SUMO_ICE / SCN_SUMO_STICKY; the ice and sticky arenas are
        // gone, so there is nothing to cycle.
        //
        // Deliberately a const and NOT a [SerializeField] string[]. SCN_TOURNAMENT
        // serializes its own copy of every serialized field, and this project has
        // been bitten three times by a stale scene value silently overriding the
        // code default (enableWalkIn, maxOrtho, wideOrtho). A const cannot drift,
        // and it makes the old serialized array in the scene file inert.
        private const string ARENA_SCENE = "SCN_SUMO";

        /// SCN_TOURNAMENT shipped without an AudioListener — only SCN_SUMO has one
        /// — and since the bracket is build index 0 the game always BOOTS into the
        /// silent scene, logging a "no audio listener" warning on the first screen
        /// the player ever sees. Added here rather than in the scene file so it
        /// cannot be lost to a scene re-save, and deliberately NOT persistent:
        /// LoadScene(ARENA_SCENE) is Single mode, so this dies with the scene and
        /// never fights the arena's own listener.
        private static void EnsureAudioListener()
        {
            if (FindAnyObjectByType<AudioListener>() != null)
            {
                return;
            }
            Camera target = Camera.main;
            if (target != null)
            {
                target.gameObject.AddComponent<AudioListener>();
                return;
            }
            new GameObject("AudioListener").AddComponent<AudioListener>();
        }
        [Tooltip("Play the whole bracket unattended once it is seeded, pausing on this screen between matches.")]
        [SerializeField] private bool _autoPlay = true;
        [Tooltip("Seconds the updated bracket is shown before the next match starts.")]
        [SerializeField] private float _betweenMatchSeconds = 2.5f;

        private float _autoTimer;

        // Chips are ELASTIC now, and this is the floor rather than the size.
        //
        // Every chip used to be pinned to exactly 164pt, which had to satisfy two
        // conditions at once that only just fitted: wide enough for "STANDARD" at
        // FONT_SMALL bold beside a 42pt portrait (~92 + 42 + padding), and narrow
        // enough that four of them in the palette row cleared the ~696pt of usable
        // width a 720pt panel has after its gutters. 4*164+32 = 688 — 8pt of slack,
        // which the ScrollView's own scroller then ate, so the palette margins had
        // already been shaved to 2pt to buy it back.
        //
        // It also left the bracket visibly off-centre: three pinned chips plus the
        // separators came to ~538pt inside a ~696pt column, so every row sat in the
        // left three-quarters of a screen whose title was centred.
        //
        // With flexGrow the row divides whatever width it is given, so it fills the
        // panel on any aspect ratio and cannot overflow at any of them. This value
        // survives as minWidth (the name still needs the room) and as the fixed
        // width of the floating drag ghost, which is absolutely positioned and has
        // no row to take its share from.
        //
        // 164 -> 150, and it is now a FLOOR THAT NEVER BINDS, which is the point.
        //
        // MEASURED, because the arithmetic that produced 164 was against the wrong
        // number: a live 1170x2532 capture puts the usable content column at about
        // 578pt, not the ~696 a 720pt reference panel implies. Three 164pt chips
        // plus the separators came to ~549 against a round card's ~553pt interior —
        // inside it by four points, which is why it looked fine and why one step up
        // the type scale (190) immediately clipped the winner chip off the card.
        //
        // At 150 the floor sits well under the ~165pt flexGrow actually hands each
        // chip, so the row is sized by the space available rather than by a
        // constant that has to be re-derived every time a font or an icon changes.
        // A floor that binds is a floor that overflows.
        private const int SLOT_SIZE = 150;

        private readonly List<VisualElement> _seedSlots = new List<VisualElement>();
        private readonly List<VisualElement> _winnerSlots = new List<VisualElement>();
        private VisualElement _root;
        /// Everything on the screen except the drag ghost. The ghost stays on
        /// `_root` so its absolute pointer coordinates are not offset by the
        /// active pane.
        private VisualElement _content;
        /// The two tab panes and their host: BRACKET (title area, palette and
        /// rounds) and RECORD (promotion news, career/banzuke, rules).
        /// Replaces the ScrollView — the zero-scroll constraint (checklist #3)
        /// means every pane fits the viewport, and the overflow audit polices it.
        private const int TAB_BRACKET = 0;
        private const int TAB_RECORD = 1;
        private int _activeTab = TAB_BRACKET;
        private readonly List<Button> _tabButtons = new List<Button>();
        private VisualElement _paneHost;
        private VisualElement _paneBracket;
        private VisualElement _paneRecord;
        private Systems_CareerScreen _careerScreen;
        private Systems_PromotionCeremony _promotionCeremony;

        /// The tree (column headers + the seven columns), and the label that
        /// reports the last decided bout with the Elo it moved.
        private VisualElement _tree;
        private Label _boutNews;

        /// The settings bottom sheet (top-right menu button) and the two layers
        /// it is shown on — see BuildSettings.
        private Systems_SettingsSheet _settings;
        private VisualElement _settingsScrim, _settingsLayer;
        private bool _settingsOpen;

        /// Quick Match (AI v AI / 1P v AI / 2P VERSUS) modal and Controls modal.
        private VisualElement _quickMatchScrim, _quickMatchLayer, _quickMatchCard;
        private bool _quickMatchOpen;
        private Systems_MatchMode.PlayMode _quickMode = Systems_MatchMode.PlayMode.OnePlayer;
        private int _quickIndexA;
        private int _quickIndexB = 1;
        private int _quickSeed = 42;
        private bool _quickUseCustomSeed;
        private readonly Button[] _quickModeButtons = new Button[3];
        private Label _quickFighterALabel, _quickFighterBLabel, _quickSeedLabel, _quickControlsHint;

        private VisualElement _onboardingScrim, _onboardingLayer, _onboardingCard;
        private bool _onboardingOpen;

        /// The fighter debug panel behind the telemetry stream; held so F3 can toggle it.
        private Systems_AgentDebug _agentDebug;
        /// Promotion banner. Shown once, on the first Refresh after returning from
        /// a match that moved somebody up or down the banzuke. Lives on the
        /// BRACKET pane — that is where the player lands coming back from a bout.
        private Label _rankNews;
        private VisualElement _dragGhost;
        private int _dragHoverSlot = -1;
        private Label _statusLabel;
        private VisualElement _footer;
        private Button _actionButton;
        private Button _quickMatchButton;
        /// The seeding group container (kept for layout toggle while bracket is locked).
        private VisualElement _seedingGroup;
        private Label _rulesFootnote;

        /// Legacy saved-bracket offer flag (always false in the simplified NEW-only flow).
        private bool _hasSaved;

        // SPOTLIGHT — the free height below the FINAL card, put to use.
        //
        // Once a bracket is running the palette and its hint are hidden, and on a
        // tall phone roughly half the pane was blank below the last round card;
        // the champion screen was the same blank with a one-line status under it.
        // This card fills it with the thing the player is actually waiting on:
        // the two fighters of the next bout, or the champion — face, rank, record.
        //
        // It is shown ONLY WHEN IT FITS (see FitSpotlight). At 4:3 the three round
        // cards already use the whole pane, and the zero-scroll rule means a card
        // that does not fit must not exist rather than squeeze its neighbours.
        // SPOTLIGHT_HEIGHT is the BUDGET the fit test reserves, not the card's
        // height — the card sizes to its content (~270pt: caption, 84pt face,
        // three text lines, padding). A fixed height was tried twice and both
        // times squeezed the content it was meant to hold: at 236 the record line
        // drew below the card, at 280 the row was still 3pt over and
        // HudOverflowAudit failed the bracket harness on it. A constant budget
        // keeps the fit test against a number rather than against a layout that
        // has not happened yet, without pinning the card to it.
        private const int SPOTLIGHT_HEIGHT = 296;
        private const int SPOTLIGHT_FACE = 84;
        private VisualElement _spotlight;
        private Label _spotlightCaption;
        private Label _spotlightVs;
        private bool _spotlightWanted;
        private readonly VisualElement[] _spotlightSide = new VisualElement[2];
        private readonly VisualElement[] _spotlightFace = new VisualElement[2];
        private readonly Label[] _spotlightName = new Label[2];
        private readonly Label[] _spotlightRank = new Label[2];
        private readonly Label[] _spotlightRecord = new Label[2];

        // Drag bookkeeping. _dragSeedIndex is -1 when dragging from the roster
        // palette instead of an existing seed slot.
        private bool _dragging;
        private int _dragSeedIndex = -1;
        private Agent_CharacterDefinition _dragCharacter;

        private void Start()
        {
            EnsureAudioListener();

            if (_roster == null || _roster.Length == 0)
            {
                Debug.LogError("Systems_TournamentBracket: no roster assigned.");
                return;
            }

            // Returning from a match mid-tournament: keep the existing bracket.
            // Otherwise this is a fresh visit, so draw a new field.
            if (!Systems_TournamentState.SeedsReady())
            {
                // Seeded by tournament Elo onto the standard chart (1v16, 8v9,
                // 4v13, 5v12, 2v15, 7v10, 3v14, 6v11); BYEs take the bottom seeds.
                // It was a salted shuffle until 2026-11-22.
                Systems_TournamentState.AutoSeed(_roster);
            }

            // Simplified NEW-only UI: never nag to resume an old saved bracket.
            _hasSaved = false;

            BuildUi();
            Refresh();
        }

        private void BuildUi()
        {
            var doc = gameObject.AddComponent<UIDocument>();
            if (_panelSettings != null) doc.panelSettings = _panelSettings;
            _root = doc.rootVisualElement;
            _root.style.flexGrow = 1;
            _root.style.backgroundColor = new Color(0.05f, 0.045f, 0.05f, 1f);

            // `_root` is deliberately UNPADDED and the safe-area inset moved one
            // level in, onto `screen` and the career overlay's own modal layer.
            //
            // The rule (see Assets/_Project/UI/README.md) is that an absolutely
            // positioned child resolves its offsets against its parent's PADDING
            // box. The career screen's scrim is an absolute child that has to reach
            // the physical edges of the display, so it cannot hang off an inset
            // parent — under the inset it stops at the notch and leaves an undimmed
            // strip top and bottom.
            //
            // Moving the inset off `_root` also fixes a latent bug in the drag
            // ghost, which is likewise absolute on `_root` and positioned from raw
            // pointer coordinates: while `_root` carried the inset, the ghost was
            // displaced by exactly the notch height on any device that has one.
            var screen = new VisualElement();
            screen.style.flexGrow = 1;
            _root.Add(screen);
            // Systems_SafeArea takes several targets precisely so the content layer
            // and the modal layer can be inset without the scrim between them being.
            // The screen's own gutters cannot live on an inset element either — the
            // watcher overwrites all four paddings, and on a device with no notch
            // (every desktop, and the editor Game view) that means zero padding on
            // all sides. The gutters belong one level further in again.

            // TAB ROW + PANE HOST — replaces the ScrollView (zero-scroll,
            // checklist #3). The tab row carries the TOP chrome reservation the
            // old scroll viewport carried: a margin takes the band out of flow, so
            // the FPS readout and title can never overlap a tab. The BOTTOM band
            // belongs to the pinned footer below, exactly as before. Each pane is
            // a plain column sized to fit the viewport — HudOverflowAudit (run by
            // BracketTestHarness) is what proves it fits at every aspect.
            var tabRow = Systems_UiKit.Row();
            tabRow.style.marginTop = Systems_UiKit.TOUCH_MIN + Systems_UiKit.SPACE_3;
            tabRow.style.paddingLeft = Systems_UiKit.SPACE_3;
            tabRow.style.paddingRight = Systems_UiKit.SPACE_3;
            tabRow.style.flexShrink = 0;
            screen.Add(tabRow);
            // Added in tab-id order: SelectTab indexes the buttons by id.
            AddTab(tabRow, TAB_BRACKET, "BRACKET");
            AddTab(tabRow, TAB_RECORD, "ELO");

            _paneHost = Systems_UiKit.Column();
            _paneHost.style.flexGrow = 1;
            _paneHost.style.minHeight = 0;
            screen.Add(_paneHost);

            // SCREEN CHROME — the five fixed corners, identical here and in the
            // arena: title, frame rate, menu, DBG, build version.
            //
            // This replaces a lone build stamp that used to be pinned top-left here
            // and existed on NO other screen, so the version was visible on the boot
            // screen and nowhere during a bout. One component owning all five
            // corners on both screens is what stops that kind of split reappearing.
            //
            // On `screen`, NOT `_root` and NOT `_content`, for the reasons the old
            // stamp was:
            //  - `_content` is inside the ScrollView, so chrome would scroll off.
            //  - `_root` is deliberately un-inset (see above), so on a notched
            //    device a top-left absolute child lands UNDER the cutout.
            //  - `screen` carries the safe-area inset, and absolute offsets resolve
            //    against the parent's PADDING box, so 0,0 here is the first safe
            //    pixel.
            // Added after the ScrollView so it draws over the content, and the layer
            // is NoPick so it cannot eat a pointer-down meant for the fighter
            // palette behind it.
            // Built here but PARENTED LAST, after the pinned footer below, so it
            // draws over it. Added at this point in the method it sat under the
            // footer and the DBG chip came out half-hidden behind RESHUFFLE.
            // Attaching children to an unparented element is fine — they come with
            // it when it is added.
            var chromeLayer = new VisualElement().Fill().NoPick();
            // The debug PANEL gets its own layer (arena parity): it is a
            // full-screen overlay, not a corner item, and HudOverflowAudit's
            // corner contract asserts the chrome layer holds exactly the five
            // corners — measured live 2026-09-22: sharing put the panel in as a
            // sixth child and failed the gate on the first run.
            var debugLayer = new VisualElement().Fill().NoPick();
            Systems_AgentDebug bracketDebug = Systems_AgentDebug.Attach(transform, debugLayer, null);
            _agentDebug = bracketDebug;
            Systems_ScreenChrome bracketChrome = Systems_ScreenChrome.Attach(
                transform, chromeLayer,
                // The TR menu opens the settings sheet, here exactly as in the
                // arena — one button, one meaning, on both screens. It used to
                // jump to the RECORD tab, which already has a tab of its own one
                // row below, so the menu was a second door to the same room and
                // the bracket had no settings at all. Resolved on press: the
                // sheet is built at the end of this method.
                ToggleSettings,
                bracketDebug != null ? (System.Action)bracketDebug.Toggle : null,
                AppendBrainTelemetry);
            if (bracketDebug != null)
            {
                bracketDebug.BindChrome(bracketChrome);
            }

            // ---- Pane 1: BRACKET (banner + hint + palette + rounds) ----------
            //
            // No hero "TOURNAMENT" title: Systems_ScreenChrome owns TL — Title
            // per the enforced anchor contract, so the screen had TWO titles
            // stacked (checklist #4), and the hero was 46pt of vertical budget
            // the 4:3 panel does not have. The promotion banner sits at the top
            // so a player returning from a bout sees it without switching panes.
            _paneBracket = MakePane();
            _paneRecord = MakePane();
            _content = _paneBracket;
            // The blocks of this pane SHARE its free height instead of stacking at
            // the top. On a 4:3 panel there is none and this changes nothing; on a
            // tall phone it was a column packed into the top half above a blank
            // bottom half. Every block is still flex-shrink 0 (LockChildren), so
            // this only ever distributes slack — it cannot compress anything.
            //
            // The justify itself is written by FitSpotlight, once the heights are
            // known, and ONLY while there is slack to share. SpaceEvenly with
            // negative free space does not fall back to stacking: it spreads the
            // DEFICIT, so every block slides up over the one above it. Measured at
            // 1200x1600 with the pane 35pt over — each round header was drawn on
            // top of the previous card and the hint over the tab row.

            _rankNews = Systems_UiKit.Text("", Systems_UiKit.FONT_SMALL, Systems_UiKit.Gold, true);
            _rankNews.style.unityTextAlign = TextAnchor.MiddleCenter;
            _rankNews.style.whiteSpace = WhiteSpace.Normal;
            _rankNews.style.display = DisplayStyle.None;
            _content.Add(_rankNews);

            _boutNews = Systems_UiKit.Text("", Systems_UiKit.FONT_SMALL, Systems_UiKit.TextHi, true);
            _boutNews.style.unityTextAlign = TextAnchor.MiddleCenter;
            _boutNews.style.whiteSpace = WhiteSpace.Normal;
            _boutNews.style.display = DisplayStyle.None;
            _content.Add(_boutNews);

            // The palette (a 2-up grid of every fighter, dragged onto a slot) went
            // on 2026-11-10. It existed to put fighters INTO the draw, and every
            // fighter has been seeded exactly once since 2026-10-04 — so all a
            // palette drop could ever do was swap two seeds, which dragging one
            // seed chip onto another already does. At sixteen fighters it would
            // also have been eight rows tall.
            _seedingGroup = Systems_UiKit.Column();
            Label dragHint = Systems_UiKit.Caption(
                "DRAG ANY FIGHTER TO SWAP MATCHUPS",
                Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow, false);
            dragHint.style.marginBottom = Systems_UiKit.SPACE_1;
            dragHint.NoPick();
            _seedingGroup.Add(dragHint);
            _paneBracket.Add(_seedingGroup);

            _seedSlots.Clear();
            _winnerSlots.Clear();
            BuildTree();

            BuildSpotlight();

            // ---- Pane 2: RECORDS (career/banzuke + rules) ----------------------
            //
            // The old inline CAREER button, the top-3 standings block and the
            // career overlay's ScrollView are all folded in here (screen merging,
            // checklist #1): Systems_CareerScreen builds its segmented
            // BANZUKE/FIGHTERS view straight into this pane, and the rules
            // footnote closes it. (A BOT LADDER card sat between the two until
            // the heuristic Bot was removed on 2026-10-04.)
            _content = _paneRecord;
            _careerScreen = new Systems_CareerScreen(_paneRecord, _roster);
            BuildRulesNote();

            // flex-shrink 0 on every pane child (was one pass over the scroll
            // content): a pane column taller than the viewport must OVERFLOW
            // visibly so HudOverflowAudit flags it, never compress silently.
            LockChildren(_paneBracket);
            LockChildren(_paneRecord);
            // The spotlight's fit depends on heights that only exist after a
            // layout pass, and on blocks that Refresh shows and hides. Hiding one
            // moves its siblings, so listening on the pane AND its blocks catches
            // the first layout, every resize and every state change.
            _paneBracket.RegisterCallback<GeometryChangedEvent>(OnBracketPaneGeometry);
            for (int childIndex = 0; childIndex < _paneBracket.childCount; childIndex++)
            {
                if (_paneBracket[childIndex] != _spotlight)
                {
                    _paneBracket[childIndex].RegisterCallback<GeometryChangedEvent>(OnBracketPaneGeometry);
                }
            }
            SelectTab(TAB_BRACKET);

            // The status line and the action buttons live OUTSIDE the pane host,
            // pinned to the bottom of the panel. A primary action must never
            // depend on the aspect ratio — at 16:9 a button inside the content
            // column once sat ~130px below the fold of a screen that otherwise
            // looked complete.
            var footer = new VisualElement();
            _footer = footer;
            footer.style.paddingLeft = Systems_UiKit.SPACE_3;
            footer.style.paddingRight = Systems_UiKit.SPACE_3;
            // Clears the bottom chrome band — the DBG chip on the left and the
            // build stamp on the right. This footer IS the bottom of the screen, so
            // it is the element that has to make room for them; measured at
            // 1080x2400 without this, RESHUFFLE was drawn straight across the DBG
            // chip. One touch target plus its own inset, the same reservation
            // Systems_HudRoot.ReserveChrome makes for the arena's dock.
            footer.style.paddingBottom = Systems_UiKit.SPACE_3
                                       + Systems_UiKit.TOUCH_MIN + Systems_UiKit.SPACE_2;
            footer.style.flexShrink = 0;

            // Footer: status line + side-by-side Tournament action & Quick Match (1P/2P).
            _statusLabel = Systems_UiKit.Text("", Systems_UiKit.FONT_LEAD, Systems_UiKit.Gold);
            _statusLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            _statusLabel.style.whiteSpace = WhiteSpace.Normal;
            _statusLabel.style.marginTop = Systems_UiKit.SPACE_2;
            footer.Add(_statusLabel);

            VisualElement actionRow = Systems_UiKit.Row();
            actionRow.style.marginTop = Systems_UiKit.SPACE_2;
            actionRow.style.width = Length.Percent(100);

            _actionButton = Systems_UiKit.PrimaryButton("START", OnAction);
            _actionButton.style.flexGrow = 1.35f;
            _actionButton.style.flexBasis = 0;
            actionRow.Add(_actionButton);

            _quickMatchButton = Systems_UiKit.GhostButton("1P / 2P MATCH", ToggleQuickMatch);
            _quickMatchButton.name = "QuickMatchButton";
            _quickMatchButton.style.flexGrow = 1f;
            _quickMatchButton.style.flexBasis = 0;
            _quickMatchButton.style.marginLeft = Systems_UiKit.SPACE_2;
            actionRow.Add(_quickMatchButton);

            footer.Add(actionRow);

            screen.Add(footer);

            // Debug panel first, chrome last, so the five corners draw above both
            // the panes, the pinned footer AND the debug panel. Both layers are
            // NoPick, so being on top costs the controls underneath nothing.
            screen.Add(debugLayer);
            screen.Add(chromeLayer);

            // Floating ghost that follows the pointer during a drag.
            _dragGhost = MakeGhostChip(null);
            _dragGhost.style.display = DisplayStyle.None;
            _root.Add(_dragGhost);

            // Added to `_root` LAST so it draws over the footer and the ghost. It
            // is a modal: while it is open nothing behind it should be reachable,
            // and UI Toolkit resolves both draw and pick order by document order
            // here. (The career view is no longer a modal — it was built into the
            // RECORD pane back in BuildUi.)
            //
            // The ceremony stays a full-screen overlay: it is the FALLBACK
            // announcement for a rank change the arena's result card never showed
            // (a reveal that never ran), and it must draw over everything when it
            // does fire.
            //
            // The settings sheet goes in just under it, built the same way: a
            // layer INSIDE this document, never a second UIDocument.
            VisualElement settingsSafe = BuildSettings();
            VisualElement quickMatchSafe = BuildQuickMatchModal();
            VisualElement onboardingSafe = BuildOnboardingModal();
            _promotionCeremony = new Systems_PromotionCeremony(_root);

            Systems_SafeArea.Attach(
                transform, screen, _promotionCeremony.SafeAreaTarget,
                settingsSafe, quickMatchSafe, onboardingSafe);

            ApplyResponsiveBracketLayout(Screen.width, Screen.height);

            _root.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            _root.RegisterCallback<PointerUpEvent>(OnPointerUp);
        }

        private void ApplyResponsiveBracketLayout(float widthPx, float heightPx)
        {
            Systems_ResponsiveHudPolish.BreakpointSpec spec =
                Systems_ResponsiveHudPolish.ResolveBreakpoint(widthPx, heightPx);
            bool landscape = spec.Mode == Systems_ResponsiveHudPolish.LayoutMode.Landscape;
            StyleLength maxW = landscape
                ? new StyleLength(spec.MaxContentWidthPx)
                : new StyleLength(StyleKeyword.None);

            if (_paneHost != null)
            {
                _paneHost.style.width = Length.Percent(100);
                _paneHost.style.alignSelf = Align.Center;
                _paneHost.style.maxWidth = maxW;
            }
            if (_footer != null)
            {
                _footer.style.width = Length.Percent(100);
                _footer.style.alignSelf = Align.Center;
                _footer.style.maxWidth = maxW;
            }
            ApplyResponsiveTreeMetrics(portrait: !landscape);
            _careerScreen?.SetCompactPortrait(!landscape);
        }

        public void ToggleQuickMatch()
        {
            if (_quickMatchLayer == null) return;
            if (_settingsOpen) ToggleSettings();
            if (_onboardingOpen) ShowOnboarding(false);
            _quickMatchOpen = !_quickMatchOpen;
            DisplayStyle display = _quickMatchOpen ? DisplayStyle.Flex : DisplayStyle.None;
            _quickMatchScrim.style.display = display;
            _quickMatchLayer.style.display = display;
            if (_quickMatchOpen)
            {
                RefreshQuickMatchUi();
                _quickMatchScrim.FadeIn(Systems_UiKit.MOTION_FAST);
                _quickMatchCard.RiseIn(48f);
            }
        }

        public void LaunchQuickMatch()
        {
            if (_roster == null || _roster.Length == 0) return;
            Agent_CharacterDefinition fighterA = _roster[Mathf.Clamp(_quickIndexA, 0, _roster.Length - 1)];
            Agent_CharacterDefinition fighterB = _roster[Mathf.Clamp(_quickIndexB, 0, _roster.Length - 1)];
            int? seed = _quickUseCustomSeed ? _quickSeed : (int?)null;
            Systems_MatchMode.StartQuickMatch(fighterA, fighterB, _quickMode, seed);
            if (_quickMatchOpen)
            {
                _quickMatchOpen = false;
                if (_quickMatchScrim != null) _quickMatchScrim.style.display = DisplayStyle.None;
                if (_quickMatchLayer != null) _quickMatchLayer.style.display = DisplayStyle.None;
            }
            if (Systems_TournamentState.Active)
            {
                Systems_TournamentState.Stop();
            }
            SceneManager.LoadScene(ARENA_SCENE);
        }

        public void ShowOnboarding(bool show)
        {
            if (_onboardingLayer == null) return;
            if (show && _settingsOpen) ToggleSettings();
            if (show && _quickMatchOpen) ToggleQuickMatch();
            _onboardingOpen = show;
            DisplayStyle display = show ? DisplayStyle.Flex : DisplayStyle.None;
            _onboardingScrim.style.display = display;
            _onboardingLayer.style.display = display;
            if (show)
            {
                _onboardingScrim.FadeIn(Systems_UiKit.MOTION_FAST);
                _onboardingCard.RiseIn(48f);
            }
        }

        private VisualElement BuildQuickMatchModal()
        {
            _quickMatchScrim = new VisualElement().Fill();
            _quickMatchScrim.style.backgroundColor = Systems_UiKit.Backdrop;
            _quickMatchScrim.style.display = DisplayStyle.None;
            _quickMatchScrim.RegisterCallback<PointerDownEvent>(_ => ToggleQuickMatch());
            _root.Add(_quickMatchScrim);

            _quickMatchLayer = new VisualElement().Fill().NoPick();
            _quickMatchLayer.style.display = DisplayStyle.None;
            _root.Add(_quickMatchLayer);

            VisualElement gutter = new VisualElement().NoPick();
            gutter.style.flexGrow = 1;
            gutter.style.justifyContent = Justify.FlexEnd;
            gutter.style.alignItems = Align.Center;
            gutter.style.paddingLeft = Systems_UiKit.SPACE_4;
            gutter.style.paddingRight = Systems_UiKit.SPACE_4;
            gutter.style.paddingBottom = Systems_UiKit.SPACE_4;
            _quickMatchLayer.Add(gutter);

            _quickMatchCard = Systems_UiKit.Card(
                new Color(Systems_UiKit.Ink.r, Systems_UiKit.Ink.g, Systems_UiKit.Ink.b, 1f),
                Systems_UiKit.RADIUS_LG);
            _quickMatchCard.name = "QuickMatchModal";
            _quickMatchCard.style.width = Length.Percent(100);
            _quickMatchCard.style.maxWidth = 520;
            _quickMatchCard.Pad(Systems_UiKit.SPACE_4, Systems_UiKit.SPACE_4);

            Label heading = Systems_UiKit.Caption("QUICK MATCH", Systems_UiKit.FONT_TITLE, Systems_UiKit.Gold, true);
            _quickMatchCard.Add(heading);

            VisualElement modeRow = Systems_UiKit.Row();
            modeRow.style.marginTop = Systems_UiKit.SPACE_3;
            string[] modeNames = { "AI v AI", "1P v AI", "2P VERSUS" };
            for (int i = 0; i < 3; i++)
            {
                var mode = (Systems_MatchMode.PlayMode)i;
                Button btn = Systems_UiKit.ChipButton(modeNames[i], () =>
                {
                    _quickMode = mode;
                    RefreshQuickMatchUi();
                }, 0);
                btn.name = $"QuickModeBtn_{i}";
                btn.style.flexGrow = 1;
                btn.style.flexBasis = 0;
                btn.style.fontSize = Systems_UiKit.FONT_MICRO;
                btn.style.marginLeft = i == 0 ? 0 : Systems_UiKit.SPACE_1;
                _quickModeButtons[i] = btn;
                modeRow.Add(btn);
            }
            _quickMatchCard.Add(modeRow);

            _quickIndexA = 0;
            _quickIndexB = _roster != null && _roster.Length > 1 ? 1 : 0;

            _quickFighterALabel = AddFighterPickerRow(_quickMatchCard, "SIDE A (P1)", -1, delta =>
            {
                if (_roster == null || _roster.Length == 0) return;
                _quickIndexA = (_quickIndexA + delta + _roster.Length) % _roster.Length;
                RefreshQuickMatchUi();
            });
            _quickFighterBLabel = AddFighterPickerRow(_quickMatchCard, "SIDE B (P2)", 1, delta =>
            {
                if (_roster == null || _roster.Length == 0) return;
                _quickIndexB = (_quickIndexB + delta + _roster.Length) % _roster.Length;
                RefreshQuickMatchUi();
            });

            // Reproducible seed row (#17)
            VisualElement seedRow = Systems_UiKit.Row();
            seedRow.style.marginTop = Systems_UiKit.SPACE_2;
            seedRow.style.minHeight = Systems_UiKit.TOUCH_MIN;
            Label seedCap = Systems_UiKit.Text("MATCH SEED", Systems_UiKit.FONT_SMALL, Systems_UiKit.TextMid, true);
            seedCap.style.flexGrow = 1;
            seedRow.Add(seedCap.NoPick());
            seedRow.Add(Systems_UiKit.ChipButton("-", () =>
            {
                _quickUseCustomSeed = true;
                _quickSeed = Mathf.Max(1, _quickSeed - 1);
                RefreshQuickMatchUi();
            }, Systems_UiKit.TOUCH_MIN));
            _quickSeedLabel = Systems_UiKit.Caption("AUTO", Systems_UiKit.FONT_SMALL, Systems_UiKit.Gold, true);
            _quickSeedLabel.style.minWidth = 84;
            _quickSeedLabel.style.marginLeft = Systems_UiKit.SPACE_1;
            _quickSeedLabel.style.marginRight = Systems_UiKit.SPACE_1;
            seedRow.Add(_quickSeedLabel.NoPick());
            seedRow.Add(Systems_UiKit.ChipButton("+", () =>
            {
                _quickUseCustomSeed = true;
                _quickSeed++;
                RefreshQuickMatchUi();
            }, Systems_UiKit.TOUCH_MIN));
            Button seedToggle = Systems_UiKit.ChipButton("AUTO", () =>
            {
                _quickUseCustomSeed = !_quickUseCustomSeed;
                if (_quickUseCustomSeed && _quickSeed <= 0) _quickSeed = 42;
                RefreshQuickMatchUi();
            }, 64);
            seedToggle.style.marginLeft = Systems_UiKit.SPACE_1;
            seedToggle.style.fontSize = Systems_UiKit.FONT_MICRO;
            seedRow.Add(seedToggle);
            _quickMatchCard.Add(seedRow);

            _quickControlsHint = Systems_UiKit.Caption("", Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow, false);
            _quickControlsHint.style.whiteSpace = WhiteSpace.Normal;
            _quickControlsHint.style.marginTop = Systems_UiKit.SPACE_2;
            _quickMatchCard.Add(_quickControlsHint.NoPick());

            Button fightBtn = Systems_UiKit.PrimaryButton("FIGHT", LaunchQuickMatch);
            fightBtn.name = "QuickMatchFightBtn";
            fightBtn.style.marginTop = Systems_UiKit.SPACE_3;
            _quickMatchCard.Add(fightBtn);

            VisualElement footerRow = Systems_UiKit.Row();
            footerRow.style.marginTop = Systems_UiKit.SPACE_2;
            Button controlsBtn = Systems_UiKit.GhostButton("CONTROLS", () => ShowOnboarding(true));
            controlsBtn.style.flexGrow = 1;
            controlsBtn.style.flexBasis = 0;
            Button cancelBtn = Systems_UiKit.GhostButton("CLOSE", ToggleQuickMatch);
            cancelBtn.style.flexGrow = 1;
            cancelBtn.style.flexBasis = 0;
            cancelBtn.style.marginLeft = Systems_UiKit.SPACE_2;
            footerRow.Add(controlsBtn);
            footerRow.Add(cancelBtn);
            _quickMatchCard.Add(footerRow);

            gutter.Add(_quickMatchCard);
            RefreshQuickMatchUi();
            return _quickMatchLayer;
        }

        private static Label AddFighterPickerRow(VisualElement host, string caption, int sideTag, System.Action<int> step)
        {
            VisualElement row = Systems_UiKit.Row();
            row.style.marginTop = Systems_UiKit.SPACE_2;
            row.style.minHeight = Systems_UiKit.TOUCH_MIN;
            Label cap = Systems_UiKit.Text(caption, Systems_UiKit.FONT_SMALL, Systems_UiKit.TextMid, true);
            cap.style.flexGrow = 1;
            row.Add(cap.NoPick());

            row.Add(Systems_UiKit.ChipButton("<", () => step(-1), Systems_UiKit.TOUCH_MIN));
            Label name = Systems_UiKit.Caption("—", Systems_UiKit.FONT_SMALL, Systems_UiKit.TextHi, true);
            name.name = sideTag < 0 ? "QuickFighterALabel" : "QuickFighterBLabel";
            name.style.minWidth = 112;
            name.style.marginLeft = Systems_UiKit.SPACE_1;
            name.style.marginRight = Systems_UiKit.SPACE_1;
            row.Add(name.NoPick());
            row.Add(Systems_UiKit.ChipButton(">", () => step(1), Systems_UiKit.TOUCH_MIN));
            host.Add(row);
            return name;
        }

        private void RefreshQuickMatchUi()
        {
            for (int i = 0; i < _quickModeButtons.Length; i++)
            {
                if (_quickModeButtons[i] == null) continue;
                bool active = i == (int)_quickMode;
                _quickModeButtons[i].style.color = active ? Systems_UiKit.Gold : Systems_UiKit.TextHi;
                _quickModeButtons[i].style.borderBottomWidth = active ? 3 : 0;
                _quickModeButtons[i].style.borderBottomColor = Systems_UiKit.Gold;
            }
            if (_roster != null && _roster.Length > 0)
            {
                Agent_CharacterDefinition a = _roster[Mathf.Clamp(_quickIndexA, 0, _roster.Length - 1)];
                Agent_CharacterDefinition b = _roster[Mathf.Clamp(_quickIndexB, 0, _roster.Length - 1)];
                if (_quickFighterALabel != null && a != null)
                {
                    _quickFighterALabel.text = a.behaviorName.ToUpperInvariant();
                    _quickFighterALabel.style.color = a.teamColor;
                }
                if (_quickFighterBLabel != null && b != null)
                {
                    _quickFighterBLabel.text = b.behaviorName.ToUpperInvariant();
                    _quickFighterBLabel.style.color = b.teamColor;
                }
            }
            if (_quickSeedLabel != null)
            {
                _quickSeedLabel.text = _quickUseCustomSeed ? $"#{_quickSeed}" : "AUTO";
            }
            if (_quickControlsHint != null)
            {
                _quickControlsHint.text = _quickMode == Systems_MatchMode.PlayMode.OnePlayer
                    ? "P1: A/D Move · W Drive · S Brace · Space Shove · E Throw (Gamepad & Mobile Touch supported)"
                    : _quickMode == Systems_MatchMode.PlayMode.TwoPlayer
                        ? "P1: WASD + Space/E   |   P2: Arrows + Enter/RShift (or Gamepads 1 & 2)"
                        : "Both fighters are driven live by their trained neural-network policies.";
            }
        }

        private VisualElement BuildOnboardingModal()
        {
            _onboardingScrim = new VisualElement().Fill();
            _onboardingScrim.style.backgroundColor = Systems_UiKit.Backdrop;
            _onboardingScrim.style.display = DisplayStyle.None;
            _onboardingScrim.RegisterCallback<PointerDownEvent>(_ => ShowOnboarding(false));
            _root.Add(_onboardingScrim);

            _onboardingLayer = new VisualElement().Fill().NoPick();
            _onboardingLayer.style.display = DisplayStyle.None;
            _root.Add(_onboardingLayer);

            VisualElement gutter = new VisualElement().NoPick();
            gutter.style.flexGrow = 1;
            gutter.style.justifyContent = Justify.Center;
            gutter.style.alignItems = Align.Center;
            gutter.style.paddingLeft = Systems_UiKit.SPACE_4;
            gutter.style.paddingRight = Systems_UiKit.SPACE_4;
            _onboardingLayer.Add(gutter);

            _onboardingCard = Systems_UiKit.Card(
                new Color(Systems_UiKit.Ink.r, Systems_UiKit.Ink.g, Systems_UiKit.Ink.b, 1f),
                Systems_UiKit.RADIUS_LG);
            _onboardingCard.name = "ControlsModal";
            _onboardingCard.style.width = Length.Percent(100);
            _onboardingCard.style.maxWidth = 520;
            _onboardingCard.Pad(Systems_UiKit.SPACE_4, Systems_UiKit.SPACE_4);

            _onboardingCard.Add(Systems_UiKit.Caption("CONTROLS & SHORTCUTS", Systems_UiKit.FONT_TITLE, Systems_UiKit.Gold, true));

            AddControlLine(_onboardingCard, "PLAYER 1 (1P / 2P)", "A / D Move · W Drive · S Brace · Space Shove · E Throw · Gamepad 1 · Touch Pad");
            AddControlLine(_onboardingCard, "PLAYER 2 (2P VERSUS)", "Left / Right Move · Up Drive · Down Brace · Enter / RCtrl Shove · RShift Throw · Gamepad 2");
            AddControlLine(_onboardingCard, "ARENA SHORTCUTS", "Esc / P Pause · Tab Diagnostics · F2 Camera · F3 Fighter Debug · F4 Biomech X-Ray · R Rematch");
            AddControlLine(_onboardingCard, "RULES", Systems_GameMatchManager.FormatRulesSummary(_tuning, _tuning != null ? _tuning.tournamentPointsToWin : 1));

            Button closeBtn = Systems_UiKit.PrimaryButton("GOT IT", () => ShowOnboarding(false));
            closeBtn.style.marginTop = Systems_UiKit.SPACE_4;
            _onboardingCard.Add(closeBtn);

            gutter.Add(_onboardingCard);
            return _onboardingLayer;
        }

        private static void AddControlLine(VisualElement host, string heading, string body)
        {
            Label cap = Systems_UiKit.Text(heading, Systems_UiKit.FONT_MICRO, Systems_UiKit.Gold, true);
            cap.style.marginTop = Systems_UiKit.SPACE_2;
            host.Add(cap.NoPick());
            Label desc = Systems_UiKit.Text(body, Systems_UiKit.FONT_SMALL, Systems_UiKit.TextMid, false);
            desc.style.whiteSpace = WhiteSpace.Normal;
            desc.style.marginTop = 2;
            host.Add(desc.NoPick());
        }

        /// The settings bottom sheet, as two sibling layers on `_root`: a full-bleed
        /// scrim, and above it a safe-area-inset layer holding the sheet.
        ///
        /// Two layers and not one for the rule in `Assets/_Project/UI/README.md`:
        /// an absolute child resolves its offsets against its parent's PADDING
        /// box, so a scrim under the inset stops at the notch and leaves an
        /// undimmed strip top and bottom. The returned layer is the one the
        /// safe-area watcher pads; the gutters therefore live one level further
        /// in, because the watcher overwrites all four paddings on its target.
        private VisualElement BuildSettings()
        {
            _settingsScrim = new VisualElement().Fill();
            _settingsScrim.style.backgroundColor = Systems_UiKit.Backdrop;
            _settingsScrim.style.display = DisplayStyle.None;
            // A tap on the dimmed screen dismisses the sheet. The sheet itself is
            // a sibling drawn above, so a tap ON it never reaches this.
            _settingsScrim.RegisterCallback<PointerDownEvent>(_ => ToggleSettings());
            _root.Add(_settingsScrim);

            _settingsLayer = new VisualElement().Fill().NoPick();
            _settingsLayer.style.display = DisplayStyle.None;
            _root.Add(_settingsLayer);

            // Bottom-anchored like the arena's dialogs: nearer the thumb, and the
            // same place the same sheet appears mid-bout.
            VisualElement gutter = new VisualElement().NoPick();
            gutter.style.flexGrow = 1;
            gutter.style.justifyContent = Justify.FlexEnd;
            gutter.style.alignItems = Align.Center;
            gutter.style.paddingLeft = Systems_UiKit.SPACE_5;
            gutter.style.paddingRight = Systems_UiKit.SPACE_5;
            gutter.style.paddingBottom = Systems_UiKit.SPACE_5;
            _settingsLayer.Add(gutter);

            _settings = new Systems_SettingsSheet(
                "SETTINGS",
                Systems_GameMatchManager.FormatRulesSummary(
                    _tuning,
                    _tuning != null && _tuning.tournamentPointsToWin >= 1 ? _tuning.tournamentPointsToWin : 1));
            // The same switch that toggles unattended chaining between bouts.
            _settings.AddGameplayToggle("PLAY MATCHES AUTOMATICALLY", () => _autoPlay, ToggleAuto);
            _settings.AddGameplayAction("CONTROLS & KEYS", "SHOW", () => ShowOnboarding(true));
            _settings.AddGameplayAction("RESET / RESEED BRACKET", "RESET", () =>
            {
                OnReset();
                if (_settingsOpen) ToggleSettings();
            });
            _settings.AddDisplayAction("DIAGNOSTICS (TAB)", "OPEN", () =>
            {
                if (_settingsOpen) ToggleSettings();
                Systems_DiagOverlay.Instance?.Toggle();
            });
            _settings.AddDisplayInfo("BUILD", "v" + Application.version + "  ·  " + Systems_BuildStamp.Date);
            _settings.AddFooterButton(Systems_UiKit.PrimaryButton("CLOSE", ToggleSettings));
            gutter.Add(_settings.Card);

            Systems_SettingsSheet.ApplyMutePreference();
            return _settingsLayer;
        }

        /// The top-right menu button, the sheet's CLOSE, a tap on the scrim and
        /// the back key all land here.
        private void ToggleSettings()
        {
            if (_settingsLayer == null)
            {
                return;
            }
            _settingsOpen = !_settingsOpen;
            DisplayStyle display = _settingsOpen ? DisplayStyle.Flex : DisplayStyle.None;
            _settingsScrim.style.display = display;
            _settingsLayer.style.display = display;
            if (_settingsOpen)
            {
                _settingsScrim.FadeIn(Systems_UiKit.MOTION_FAST);
                _settings.Card.RiseIn(48f);
            }
        }

        /// The debug panel sits UNDER the settings layer on this screen, so the
        /// sheet has to get out of its way.
        /// The bottom-left telemetry stream on the bracket: what is driving the
        /// roster and how far the draw has got, e.g.
        /// "16 brains · 4 own · 12 borrowed · bout 3/15". A fighter with no model
        /// is counted as missing — the silent-heuristic failure docs/project-notes.md warns of.
        private void AppendBrainTelemetry(System.Text.StringBuilder sb)
        {
            if (_roster == null)
            {
                return;
            }
            int loaded = 0;
            int borrowed = 0;
            for (int rosterIndex = 0; rosterIndex < _roster.Length; rosterIndex++)
            {
                Agent_CharacterDefinition fighter = _roster[rosterIndex];
                if (fighter == null || fighter.inferenceModel == null)
                {
                    continue;
                }
                loaded++;
                if (!string.IsNullOrEmpty(fighter.borrowedBrainFrom))
                {
                    borrowed++;
                }
            }
            sb.Append(loaded).Append(" brains  ·  ")
              .Append(loaded - borrowed).Append(" own  ·  ")
              .Append(borrowed).Append(" borrowed");
            int missing = _roster.Length - loaded;
            if (missing > 0)
            {
                sb.Append("  ·  ").Append(missing).Append(" MISSING");
            }
            if (Systems_TournamentState.Active)
            {
                sb.Append("  ·  bout ").Append(Systems_TournamentState.BoutsPlayed + 1)
                  .Append('/').Append(Systems_TournamentState.BoutCount);
            }
        }

        private void OpenDebugFromSettings()
        {
            if (_settingsOpen)
            {
                ToggleSettings();
            }
            _agentDebug.Toggle();
        }

        /// A fresh pane in the pane host: a padded column, hidden until its tab
        /// is selected. flexGrow so the visible pane claims the whole area
        /// between the tab row and the pinned footer.
        private VisualElement MakePane()
        {
            var pane = Systems_UiKit.Column();
            pane.style.flexGrow = 1;
            pane.style.paddingTop = Systems_UiKit.SPACE_2;
            pane.style.paddingLeft = Systems_UiKit.SPACE_3;
            pane.style.paddingRight = Systems_UiKit.SPACE_3;
            pane.style.paddingBottom = Systems_UiKit.SPACE_4;
            pane.style.display = DisplayStyle.None;
            _paneHost.Add(pane);
            return pane;
        }

        /// One tab chip. ChipButton so the press feedback comes with it — a
        /// hand-rolled chip is visually dead on press because StyleButton writes
        /// backgroundColor inline.
        private void AddTab(VisualElement row, int tab, string label)
        {
            Button button = Systems_UiKit.ChipButton(label, () => SelectTab(tab), 0);
            button.style.flexGrow = 1;
            button.style.flexBasis = 0;
            button.style.marginLeft = Systems_UiKit.SPACE_1;
            button.style.marginRight = Systems_UiKit.SPACE_1;
            _tabButtons.Add(button);
            row.Add(button);
        }

        /// Shows one pane, hides the other, repaints the selection state.
        /// Retained elements throughout — the buttons are styled, never rebuilt.
        /// The RECORD pane rebuilds the career view on entry so its banzuke and
        /// records are current (the accordion's open row survives via
        /// Systems_CareerScreen's own `_expandedFighter`).
        private void SelectTab(int tab)
        {
            if (tab != TAB_BRACKET && tab != TAB_RECORD)
            {
                return;
            }
            _activeTab = tab;
            if (_paneBracket != null)
            {
                _paneBracket.style.display = tab == TAB_BRACKET ? DisplayStyle.Flex : DisplayStyle.None;
            }
            if (_paneRecord != null)
            {
                _paneRecord.style.display = tab == TAB_RECORD ? DisplayStyle.Flex : DisplayStyle.None;
            }
            for (int buttonIndex = 0; buttonIndex < _tabButtons.Count; buttonIndex++)
            {
                bool selected = buttonIndex == tab;
                Button button = _tabButtons[buttonIndex];
                button.style.color = selected ? Systems_UiKit.Gold : Systems_UiKit.TextHi;
                button.style.borderBottomWidth = selected ? 3 : 0;
                button.style.borderBottomColor = Systems_UiKit.Gold;
            }
            if (tab == TAB_RECORD)
            {
                _careerScreen?.Rebuild();
            }
        }

        /// flex-shrink 0 on every child of a pane. A pane column TALLER than the
        /// viewport would otherwise be silently COMPRESSED (flex-shrink defaults
        /// to 1) — no error, no scroller, just two things painted over each other.
        /// Locking shrink turns that silent squash into a visible overflow, which
        /// is exactly what HudOverflowAudit flags. MEASURED 2026-08-25 at
        /// 1080x1920 before the original version of this pass: the palette laid
        /// its three wrapped lines out to y=210 inside a 139pt row.
        private static void LockChildren(VisualElement content)
        {
            for (int childIndex = 0; childIndex < content.childCount; childIndex++)
            {
                content[childIndex].style.flexShrink = 0;
            }
        }

        /// The only place the rules are stated anywhere on this screen. A player
        /// watching a bout has no way to work out that the mat closing is the
        /// deadline — it reads as two fighters milling about until one falls.
        private void BuildRulesNote()
        {
            _rulesFootnote = Systems_UiKit.Text(
                Systems_GameMatchManager.FormatRulesSummary(
                    _tuning,
                    _tuning != null && _tuning.tournamentPointsToWin >= 1 ? _tuning.tournamentPointsToWin : 1)
                    .ToUpperInvariant(),
                Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow);
            _rulesFootnote.style.whiteSpace = WhiteSpace.Normal;
            _rulesFootnote.style.unityTextAlign = TextAnchor.MiddleCenter;
            _rulesFootnote.style.marginTop = Systems_UiKit.SPACE_3;
            _rulesFootnote.style.paddingLeft = Systems_UiKit.SPACE_3;
            _rulesFootnote.style.paddingRight = Systems_UiKit.SPACE_3;
            _rulesFootnote.NoPick();
            _content.Add(_rulesFootnote);
        }





        /// Announces a promotion or demotion once, on the first Refresh after the
        /// match that caused it. Consume-once on the recorder's side, so it does not
        /// re-announce on every subsequent Refresh of this screen.
        private void RefreshRankNews()
        {
            if (_rankNews == null)
            {
                return;
            }
            if (!Systems_CareerRecorder.TryTakeRankChange(out Systems_CareerRecorder.RankChange change))
            {
                return;
            }

            string fighter = change.Fighter.ToUpperInvariant();
            _rankNews.text = change.Promoted
                ? $"{fighter} PROMOTED TO {change.ToRank}"
                : $"{fighter} DEMOTED TO {change.ToRank}";
            if (change.Promoted && !string.IsNullOrEmpty(change.Note))
            {
                _rankNews.text += $"  ·  {change.Note}";
            }
            _rankNews.style.color = change.Promoted ? Systems_UiKit.Gold : Systems_UiKit.Bad;
            _rankNews.style.display = DisplayStyle.Flex;
            _rankNews.FadeIn();

            // The label STAYS. It is the persistent record on the bracket page; the
            // ceremony is the one-shot moment over the top of it. Removing the label
            // would mean a player who dismissed the ceremony has no way to see what
            // happened, and TryTakeRankChange is consume-once.
            _promotionCeremony?.Show(change, change.FromRank);
            Systems_Log.Info($"[BANZUKE] {fighter} {(change.Promoted ? "PROMOTED" : "DEMOTED")} " +
                             $"{change.FromRank} -> {change.ToRank}");
        }

        // --- tree ------------------------------------------------------------

        /// Compact chip metrics for the tree. Five columns share the available
        /// width on a phone, which is below what the kit's smallest type can fit a name
        /// into beside a portrait. So a tree chip STACKS: portrait over name over
        /// Elo, at a dedicated small size, and the portrait is what shrinks.
        private const int TREE_FONT_NAME = 13;
        private const int TREE_FONT_ELO = 12;
        private const int TREE_FACE = 26;
        private const int TREE_FACE_CHAMPION = 54;
    }
}
