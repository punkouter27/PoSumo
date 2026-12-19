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
        /// The 2x4 GRID of the eight slots:
        /// every seeded fighter as a tile in seed order, empty slots as BYE tiles.
        /// Its own tab because the BRACKET pane has no height to spare (zero-scroll).
        private const int TAB_GRID = 1;
        private const int TAB_RECORD = 2;
        private const int GRID_SIDE = 4;
        private const int GRID_FACE = 56;
        private readonly List<VisualElement> _gridTiles = new List<VisualElement>();
        private VisualElement _paneGrid;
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
        /// The fighter debug panel behind the telemetry stream; held so TAB can toggle it.
        private Systems_AgentDebug _agentDebug;
        /// The footer's MENU > TACHIAI > FIGHT > RESULT strip (MENU lit here).
        private readonly Label[] _stageCells = new Label[4];
        /// Promotion banner. Shown once, on the first Refresh after returning from
        /// a match that moved somebody up or down the banzuke. Lives on the
        /// BRACKET pane — that is where the player lands coming back from a bout.
        private Label _rankNews;
        private VisualElement _dragGhost;
        private Label _statusLabel;
        private Button _actionButton;
        private Button _resetButton;
        private Button _autoButton;
        private Label _hint;
        /// The seeding hint, shown only while the draw is editable.
        private VisualElement _seedingGroup;

        /// RESUME, and what it would resume into. A bracket in progress is saved
        /// to disk (Systems_TournamentState), so an app kill mid-tournament comes
        /// back to this screen with the offer up. Peeked once in Start; cleared
        /// the moment the player resumes it or starts a new bracket over it.
        private Button _resumeButton;
        private bool _hasSaved;
        private Systems_TournamentState.SavedSummary _saved;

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

            // A bracket the app was killed in the middle of. OFFERED, never
            // applied: the screen opens on the fresh draw above with RESUME beside
            // START, so anything that presses the action button on a new session
            // (BracketTestHarness does) still starts a new bracket. Not looked for
            // when we are coming back from a bout — that bracket is the live one.
            _hasSaved = !BracketLocked
                        && Systems_TournamentState.TryPeekSaved(_roster, out _saved);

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
            AddTab(tabRow, TAB_GRID, "GRID");
            AddTab(tabRow, TAB_RECORD, "RECORD");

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
            _paneGrid = MakePane();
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
            _paneBracket.Add(_seedingGroup);
            _hint = Systems_UiKit.Text("drag a fighter onto another to swap them",
                                       Systems_UiKit.FONT_SMALL, Systems_UiKit.TextLow);
            _hint.style.unityTextAlign = TextAnchor.MiddleCenter;
            _hint.style.marginBottom = Systems_UiKit.SPACE_1;
            _seedingGroup.Add(_hint);

            _seedSlots.Clear();
            _winnerSlots.Clear();
            BuildTree();

            BuildSpotlight();

            // ---- Pane 2: GRID (2x4, the eight slots by seed) ------------------
            BuildGrid();

            // ---- Pane 3: RECORD (career/banzuke + rules) ------------------------
            //
            // The old inline CAREER button, the top-3 standings block and the
            // career overlay's ScrollView are all folded in here (screen merging,
            // checklist #1): Systems_CareerScreen builds its segmented
            // BANZUKE/FIGHTERS view straight into this pane, and the rules
            // footnote closes it. (A BOT LADDER card sat between the two until
            // the heuristic Bot was removed on 2026-10-04.)
            _content = _paneRecord;
            _careerScreen = new Systems_CareerScreen(_paneRecord);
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

            // The state flow, MENU lit: the same strip the arena's bottom sheet
            // carries (Systems_HudSheet), so MENU > TACHIAI > FIGHT > RESULT reads
            // as one path across both screens.
            footer.Add(Systems_HudSheet.BuildStrip(_stageCells));
            Systems_HudSheet.Paint(_stageCells, Systems_HudSheet.STAGE_MENU);

            _statusLabel = Systems_UiKit.Text("", Systems_UiKit.FONT_LEAD, Systems_UiKit.Gold);
            _statusLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            _statusLabel.style.whiteSpace = WhiteSpace.Normal;
            _statusLabel.style.marginTop = Systems_UiKit.SPACE_2;
            footer.Add(_statusLabel);

            // ONE ROW, not a stack (density, checklist #2): the primary action
            // shares the row with whichever secondary is up. RESHUFFLE (seeding
            // only) and AUTO (running only) are display-gated to be mutually
            // exclusive in Refresh, so the row holds 1, never 3 — and the footer
            // came down by one full control (~64pt) at every aspect.
            var buttonRow = Systems_UiKit.Row();
            buttonRow.style.marginTop = Systems_UiKit.SPACE_2;
            footer.Add(buttonRow);

            _actionButton = Systems_UiKit.PrimaryButton("", OnAction);
            _actionButton.style.flexGrow = 1;
            _actionButton.style.flexBasis = 0;
            buttonRow.Add(_actionButton);

            // Only offered while the draw is still editable. It was previously
            // always visible, which made it both redundant and dangerous: on a
            // finished bracket it did exactly what NEW TOURNAMENT does (OnAction
            // forwards to OnReset when complete), and between two matches of a
            // running bracket — this screen is shown for _betweenMatchSeconds
            // after every bout — one tap silently destroyed the tournament in
            // progress with no confirmation.
            // RESEED (was RESHUFFLE): the draw is seeded by rating now, so this
            // puts it back on the rating chart after any drag-swaps.
            _resetButton = Systems_UiKit.GhostButton("RESEED", OnReset);
            _resetButton.style.flexGrow = 1;
            _resetButton.style.flexBasis = 0;
            _resetButton.style.marginLeft = Systems_UiKit.SPACE_1;

            // RESUME sits between the two, and only while a saved bracket is on
            // offer. It is the one state in which this row holds three controls,
            // so the primary's caption shortens to START NEW while it is up (see
            // Refresh) — "START TOURNAMENT" does not fit a third of the row.
            _resumeButton = Systems_UiKit.GhostButton("RESUME", OnResume);
            _resumeButton.style.flexGrow = 1;
            _resumeButton.style.flexBasis = 0;
            _resumeButton.style.marginLeft = Systems_UiKit.SPACE_1;
            _resumeButton.style.color = Systems_UiKit.Gold;
            buttonRow.Add(_resumeButton);
            buttonRow.Add(_resetButton);

            // Manual play has always existed — `_autoPlay` is a serialized field
            // and the action button already reads "PLAY MATCH" when it is off —
            // but there was no way to reach it without the Inspector. So a player
            // who pressed START was committed to watching all seven bouts run
            // themselves with no pause, no skip and no way back except QUIT MATCH
            // from inside a bout. Shown only while a bracket is running, because
            // that is the only time the distinction means anything. Compact label:
            // the row splits ~190pt a side at 4:3 and FONT_LEAD, so the old
            // two-clause caption would clip (status line still carries detail).
            _autoButton = Systems_UiKit.GhostButton("", ToggleAuto);
            _autoButton.style.flexGrow = 1;
            _autoButton.style.flexBasis = 0;
            _autoButton.style.marginLeft = Systems_UiKit.SPACE_1;
            buttonRow.Add(_autoButton);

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
            _promotionCeremony = new Systems_PromotionCeremony(_root);

            Systems_SafeArea.Attach(transform, screen, _promotionCeremony.SafeAreaTarget, settingsSafe);

            _root.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            _root.RegisterCallback<PointerUpEvent>(OnPointerUp);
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
                "Push your opponent out of the ring. The mat closes in until someone goes."
                + (_tuning != null && _tuning.tournamentPointsToWin >= 1
                    ? $" First to {_tuning.tournamentPointsToWin} rounds wins a bracket match."
                    : string.Empty));
            // The same switch the footer's AUTO button flips while a bracket is
            // running; here it can be set BEFORE pressing START as well.
            _settings.AddGameplayToggle("PLAY MATCHES AUTOMATICALLY", () => _autoPlay, ToggleAuto);
            if (_agentDebug != null)
            {
                _settings.AddDisplayAction("FIGHTER DEBUG (TAB KEY)", "OPEN", OpenDebugFromSettings);
            }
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
            if (tab != TAB_BRACKET && tab != TAB_GRID && tab != TAB_RECORD)
            {
                return;
            }
            _activeTab = tab;
            if (_paneBracket != null)
            {
                _paneBracket.style.display = tab == TAB_BRACKET ? DisplayStyle.Flex : DisplayStyle.None;
            }
            if (_paneGrid != null)
            {
                _paneGrid.style.display = tab == TAB_GRID ? DisplayStyle.Flex : DisplayStyle.None;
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
            Label rules = Systems_UiKit.Text(
                "WIN A ROUND BY PUTTING YOUR OPPONENT OFF THE DOHYO. "
                + "THE MAT SHRINKS UNTIL SOMEBODY FALLS.",
                Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow);
            rules.style.whiteSpace = WhiteSpace.Normal;
            rules.style.unityTextAlign = TextAnchor.MiddleCenter;
            rules.style.marginTop = Systems_UiKit.SPACE_3;
            rules.style.paddingLeft = Systems_UiKit.SPACE_3;
            rules.style.paddingRight = Systems_UiKit.SPACE_3;
            rules.NoPick();
            _content.Add(rules);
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
