using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// Responsive Dual-Orientation Layout Manager & Unified 3-Tab GPU-Slid Inspector Drawer
    /// (`MATCH` | `AI & PHYS` | `DIAG`, toggled via `F7` or Settings).
    ///
    /// Consolidates FPS, layout mode, sim speed, win odds, seed, match mode, ONNX latency
    /// p50/p95/max, policy phase, stall watchdog, PhysicsAudit overlaps, and Diagnostics
    /// toggle into one compact drawer using GPU-composited transitions only.
    public sealed class Systems_ResponsiveHudPolish : MonoBehaviour
    {
        public enum LayoutMode
        {
            Portrait = 0,  // e.g. 390x844 / 450x800 (2x4 grid, full-bleed dock)
            Landscape = 1, // e.g. 1440x900 / 1600x900 (4x2 grid, centered 960px rail)
        }

        public static LayoutMode CurrentLayout { get; private set; } = LayoutMode.Landscape;
        public static bool DrawerOpen { get; private set; }

        public readonly struct BreakpointSpec
        {
            public readonly LayoutMode Mode;
            public readonly int RosterColumns;
            public readonly float MaxContentWidthPx;
            public readonly float HorizontalPaddingPx;

            public BreakpointSpec(LayoutMode mode, int cols, float maxWidth, float pad)
            {
                Mode = mode;
                RosterColumns = cols;
                MaxContentWidthPx = maxWidth;
                HorizontalPaddingPx = pad;
            }
        }

        private const int TAB_MATCH = 0;
        private const int TAB_AI = 1;
        private const int TAB_DIAG = 2;

        private Systems_HudRoot _hud;
        private Systems_GameMatchManager _manager;
        private Systems_InferenceBackend _inference;
        private Systems_PolicyDirector _director;
        private VisualElement _drawer;
        private Label _drawerBody;
        private readonly Button[] _tabButtons = new Button[3];
        private VisualElement _stageIndicator;
        private int _activeTab;
        private float _lastAspect = -1f;
        private float _nextTelemetryRefresh;
        private int _lastStage = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            CurrentLayout = LayoutMode.Landscape;
            DrawerOpen = false;
        }

        /// Deterministic responsive breakpoint resolver for Portrait vs Landscape.
        public static BreakpointSpec ResolveBreakpoint(float widthPx, float heightPx)
        {
            float aspect = heightPx > 1f ? widthPx / heightPx : 1.77f;
            if (aspect <= 0.85f)
            {
                return new BreakpointSpec(LayoutMode.Portrait, cols: 2, maxWidth: 440f, pad: 10f);
            }
            return new BreakpointSpec(LayoutMode.Landscape, cols: 4, maxWidth: 960f, pad: 24f);
        }

        private void Start()
        {
            _hud = FindAnyObjectByType<Systems_HudRoot>();
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            _inference = FindAnyObjectByType<Systems_InferenceBackend>();
            _director = FindAnyObjectByType<Systems_PolicyDirector>();

            UpdateBreakpoint(Screen.width, Screen.height);
            if (_hud != null && _hud.Overlay != null)
            {
                BuildUnifiedTelemetryDrawer(_hud.Overlay);
            }
        }

        private void Update()
        {
            float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 1.77f;
            if (Mathf.Abs(aspect - _lastAspect) > 0.05f)
            {
                _lastAspect = aspect;
                UpdateBreakpoint(Screen.width, Screen.height);
            }

            if (Keyboard.current != null && Keyboard.current.f7Key.wasPressedThisFrame)
            {
                ToggleTelemetryDrawer();
            }

            if (DrawerOpen && Time.unscaledTime >= _nextTelemetryRefresh)
            {
                _nextTelemetryRefresh = Time.unscaledTime + 0.4f;
                RefreshTelemetryText();
            }

            UpdateStageUnderline();
        }

        public void ToggleTelemetryDrawer()
        {
            DrawerOpen = !DrawerOpen;
            float offset = _drawer != null ? _drawer.resolvedStyle.width + 24f : 288f;
            if (float.IsNaN(offset) || offset < 200f) offset = 288f;
            Systems_UiMotion.SetDrawerVisible(_drawer, DrawerOpen, hiddenOffsetX: offset, hiddenOffsetY: 0f);
            if (DrawerOpen) RefreshTelemetryText();
            Systems_UiAudioCues.PlayTap(DrawerOpen ? 1.12f : 0.92f);
        }

        private void UpdateBreakpoint(float width, float height)
        {
            BreakpointSpec spec = ResolveBreakpoint(width, height);
            CurrentLayout = spec.Mode;
            if (_hud != null) _hud.ApplyResponsiveRail(width, height);
            if (_drawer != null)
            {
                float maxW = Mathf.Clamp(width * 0.82f, 220f, 272f);
                _drawer.style.width = maxW;
            }
        }

        private void BuildUnifiedTelemetryDrawer(VisualElement overlay)
        {
            _drawer = new VisualElement { name = "UnifiedTelemetryDrawer" };
            _drawer.style.position = Position.Absolute;
            _drawer.style.right = 12f;
            _drawer.style.top = 56f;
            _drawer.style.width = Mathf.Clamp(Screen.width * 0.82f, 220f, 272f);
            _drawer.style.paddingLeft = 12f;
            _drawer.style.paddingRight = 12f;
            _drawer.style.paddingTop = 10f;
            _drawer.style.paddingBottom = 10f;
            _drawer.style.backgroundColor = new Color(0.06f, 0.08f, 0.14f, 0.95f);
            _drawer.style.borderLeftWidth = 1f;
            _drawer.style.borderRightWidth = 1f;
            _drawer.style.borderTopWidth = 1f;
            _drawer.style.borderBottomWidth = 1f;
            _drawer.style.borderLeftColor = new Color(0.39f, 0.40f, 0.95f, 0.85f);
            _drawer.style.borderRightColor = new Color(0.20f, 0.25f, 0.36f, 0.9f);
            _drawer.style.borderTopColor = new Color(0.20f, 0.25f, 0.36f, 0.9f);
            _drawer.style.borderBottomColor = new Color(0.20f, 0.25f, 0.36f, 0.9f);
            _drawer.style.borderTopLeftRadius = 10f;
            _drawer.style.borderTopRightRadius = 10f;
            _drawer.style.borderBottomLeftRadius = 10f;
            _drawer.style.borderBottomRightRadius = 10f;

            var headerRow = new VisualElement { name = "TelemetryDrawerHeader" };
            headerRow.style.flexDirection = FlexDirection.Row;
            headerRow.style.justifyContent = Justify.SpaceBetween;
            headerRow.style.alignItems = Align.Center;
            headerRow.style.marginBottom = 6f;

            var header = new Label("INSPECTOR") { name = "TelemetryDrawerTitle" };
            header.style.color = new Color(0.92f, 0.93f, 0.97f, 1f);
            header.style.unityFontStyleAndWeight = FontStyle.Bold;
            header.style.fontSize = 12f;

            var closeBtn = new Button(ToggleTelemetryDrawer)
            {
                name = "TelemetryDrawerClose",
                text = "X",
            };
            closeBtn.style.minWidth = 36f;
            closeBtn.style.minHeight = 36f;
            closeBtn.style.fontSize = 11f;
            closeBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
            closeBtn.style.color = new Color(0.92f, 0.93f, 0.97f, 1f);
            closeBtn.style.backgroundColor = new Color(0.16f, 0.20f, 0.30f, 0.95f);

            headerRow.Add(header);
            headerRow.Add(closeBtn);
            _drawer.Add(headerRow);

            // 3 compact tabs consolidating match stats, AI/physics, and diag.
            var tabRow = new VisualElement { name = "InspectorTabs" };
            tabRow.style.flexDirection = FlexDirection.Row;
            tabRow.style.marginBottom = 8f;
            string[] tabLabels = { "MATCH", "AI/PHYS", "DIAG" };
            for (int i = 0; i < 3; i++)
            {
                int captured = i;
                var tb = new Button(() => SelectTab(captured))
                {
                    name = $"InspectorTab_{i}",
                    text = tabLabels[i],
                };
                tb.style.flexGrow = 1f;
                tb.style.flexBasis = 0f;
                tb.style.minHeight = 36f;
                tb.style.fontSize = 10f;
                tb.style.unityFontStyleAndWeight = FontStyle.Bold;
                tb.style.marginLeft = i == 0 ? 0f : 3f;
                tb.style.backgroundColor = new Color(0.12f, 0.16f, 0.24f, 1f);
                _tabButtons[i] = tb;
                tabRow.Add(tb);
            }
            _drawer.Add(tabRow);

            _drawerBody = new Label("Collecting live match telemetry...")
            {
                name = "TelemetryDrawerBody",
            };
            _drawerBody.style.color = new Color(0.78f, 0.82f, 0.88f, 1f);
            _drawerBody.style.fontSize = 11f;
            _drawerBody.style.whiteSpace = WhiteSpace.Normal;
            _drawerBody.style.marginBottom = 8f;
            _drawer.Add(_drawerBody);

            // Inline quick toggle buttons (touch-friendly, >= 36pt height).
            var actionRow = new VisualElement { name = "InspectorActions" };
            actionRow.style.flexDirection = FlexDirection.Row;

            var xrayBtn = MakeQuickToggle("InspectorXRayBtn", "X-RAY", () =>
            {
                var xray = FindAnyObjectByType<Systems_BiomechXRay>();
                if (xray != null) xray.Toggle();
                RefreshTelemetryText();
            });
            var dbgBtn = MakeQuickToggle("InspectorDebugBtn", "DEBUG", () =>
            {
                var dbg = FindAnyObjectByType<Systems_AgentDebug>();
                if (dbg != null) dbg.Toggle();
            });
            var diagBtn = MakeQuickToggle("InspectorDiagBtn", "DIAG", () =>
            {
                var diag = FindAnyObjectByType<Systems_DiagOverlay>();
                if (diag != null) diag.Toggle();
            });
            dbgBtn.style.marginLeft = 4f;
            diagBtn.style.marginLeft = 4f;
            actionRow.Add(xrayBtn);
            actionRow.Add(dbgBtn);
            actionRow.Add(diagBtn);
            _drawer.Add(actionRow);

            SelectTab(TAB_MATCH);
            Systems_UiMotion.ConfigureGpuTransitions(_drawer, 0.22f);
            Systems_UiMotion.SetDrawerVisible(_drawer, false, hiddenOffsetX: 288f, hiddenOffsetY: 0f);
            overlay.Add(_drawer);
        }

        private static Button MakeQuickToggle(string name, string text, System.Action onClick)
        {
            var b = new Button(onClick) { name = name, text = text };
            b.style.flexGrow = 1f;
            b.style.flexBasis = 0f;
            b.style.minHeight = 36f;
            b.style.fontSize = 10f;
            b.style.unityFontStyleAndWeight = FontStyle.Bold;
            b.style.color = new Color(0.92f, 0.93f, 0.97f, 1f);
            b.style.backgroundColor = new Color(0.16f, 0.21f, 0.34f, 1f);
            return b;
        }

        private void SelectTab(int tab)
        {
            _activeTab = tab;
            for (int i = 0; i < _tabButtons.Length; i++)
            {
                bool active = i == tab;
                _tabButtons[i].style.color = active
                    ? Systems_UiKit.Gold
                    : new Color(0.75f, 0.79f, 0.86f, 1f);
                _tabButtons[i].style.borderBottomWidth = active ? 2f : 0f;
                _tabButtons[i].style.borderBottomColor = Systems_UiKit.Gold;
            }
            RefreshTelemetryText();
        }

        private void RefreshTelemetryText()
        {
            if (_drawerBody == null) return;
            float fps = Time.unscaledDeltaTime > 1e-4f ? 1f / Time.unscaledDeltaTime : 60f;
            if (_inference == null) _inference = FindAnyObjectByType<Systems_InferenceBackend>();
            if (_director == null) _director = FindAnyObjectByType<Systems_PolicyDirector>();

            if (_activeTab == TAB_MATCH)
            {
                string simSpeed = $"{Systems_SimSpeedController.ActiveScale:0.0}x";
                string intentLine = _inference != null
                    ? $"Win A: {_inference.Latest.WinProbabilityA * 100f:0}% · {_inference.Latest.DominantIntentA} v {_inference.Latest.DominantIntentB}"
                    : "Win Odds: —";
                string modeStr = Systems_MatchMode.ActiveModeLabel;
                _drawerBody.text =
                    $"FPS: {fps:0}  ·  {CurrentLayout} ({Screen.width}x{Screen.height})\n" +
                    $"Mode: {modeStr}  ·  Seed: #{Systems_GameMatchManager.ActiveSeed}\n" +
                    $"Speed: {simSpeed}  ·  X-Ray: {(Systems_BiomechXRay.Visible ? "ON" : "OFF")}\n" +
                    $"{intentLine}";
                return;
            }

            if (_activeTab == TAB_AI)
            {
                string backend = Systems_InferenceBackend.ActiveBackendSummary;
                string lat = $"p50 {Systems_InferenceBackend.LatencyP50Ms:0.00} · p95 {Systems_InferenceBackend.LatencyP95Ms:0.00} · max {Systems_InferenceBackend.LatencyMaxMs:0.00} ms";
                string phases = _director != null ? $"{_director.PhaseA} / {_director.PhaseB} (swaps {_director.SpecialistSwapCount})" : "—";
                string stall = _manager != null
                    ? $"{_manager.StalemateSeconds:0.0}s ({(_manager.IsStalled ? "STALLED" : "active")})"
                    : "—";
                Systems_PhysicsAudit audit = Systems_PhysicsAudit.Current;
                string phys = audit != null
                    ? $"Overlap A/B:{audit.LiveAgentOverlaps} Self:{audit.LiveSelfOverlaps} max:{audit.LiveMaxPenetrationMm:0.0}mm\nSim:{audit.LiveSimulateMeanMs:0.00}ms Tunnel:{audit.LiveTunnelRatio:0.00}"
                    : "Physics Audit: n/a";
                _drawerBody.text =
                    $"Backend: {backend}{(Systems_InferenceBackend.AutoDegradedQuality ? " [AUTO-LOW]" : "")}\n" +
                    $"Latency: {lat}\n" +
                    $"Phase: {phases}\n" +
                    $"Stall: {stall}\n" +
                    phys;
                return;
            }

            // TAB_DIAG
            int nanCount = 0;
            if (_manager != null)
            {
                nanCount = (_manager.wrestlerA != null ? _manager.wrestlerA.NanInfCount : 0)
                         + (_manager.wrestlerB != null ? _manager.wrestlerB.NanInfCount : 0);
            }
            string quality = _manager != null ? _manager.RenderQuality.ToString() : "Auto";
            _drawerBody.text =
                $"Build: v{Application.version} · {Systems_BuildStamp.Date}\n" +
                $"Scene: {UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}\n" +
                $"Quality: {quality}  ·  FPS: {fps:0}\n" +
                $"NaN/Inf: {nanCount}  ·  Budget Miss: {Systems_InferenceBackend.BudgetExceededCount}";
        }

        private void UpdateStageUnderline()
        {
            if (_manager == null || _hud == null || _hud.Dock == null) return;
            int stage = _manager.RoundActive ? 2 : (_manager.MatchOver ? 3 : 1);
            if (stage == _lastStage) return;
            _lastStage = stage;

            if (_stageIndicator == null)
            {
                _stageIndicator = new VisualElement { name = "ActiveStageUnderline" };
                _stageIndicator.style.height = 2f;
                _stageIndicator.style.width = 48f;
                _stageIndicator.style.backgroundColor = new Color(0.96f, 0.72f, 0.28f, 0.95f);
                _stageIndicator.style.alignSelf = Align.Center;
                _stageIndicator.style.marginTop = 2f;
                Systems_UiMotion.ConfigureGpuTransitions(_stageIndicator, 0.20f);
                _hud.Dock.Add(_stageIndicator);
            }

            float targetX = (stage - 1.5f) * 64f;
            _stageIndicator.style.translate = new Translate(targetX, 0f);
        }
    }
}
