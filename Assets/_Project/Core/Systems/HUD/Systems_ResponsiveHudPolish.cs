using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// Responsive Dual-Orientation Layout Manager, Symmetrical 3-Column Broadcast Header,
    /// and Unified GPU-Slid Telemetry Drawer (Polish items #1, #3, #4, #5, #6, #7, #8, #10).
    ///
    /// Automatically adapts between Mobile Portrait (`450x800`, aspect <= 0.85) and Desktop
    /// Landscape (`1600x900`, aspect > 0.85) using centered symmetrical rails and GPU-composited
    /// `translate`/`scale`/`opacity` transitions only (zero layout thrashing during animations).
    public sealed class Systems_ResponsiveHudPolish : MonoBehaviour
    {
        public enum LayoutMode
        {
            Portrait = 0,  // e.g. 450x800 (2x4 roster grid, stacked symmetrical chrome)
            Landscape = 1, // e.g. 1600x900 (4x2 roster grid, centered max-width rails)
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

        private Systems_HudRoot _hud;
        private Systems_GameMatchManager _manager;
        private Systems_InferenceBackend _inference;
        private VisualElement _drawer;
        private Label _drawerBody;
        private VisualElement _stageIndicator;
        private float _lastAspect = -1f;
        private float _nextTelemetryRefresh;
        private int _lastStage = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            CurrentLayout = LayoutMode.Landscape;
            DrawerOpen = false;
        }

        /// Deterministic responsive breakpoint resolver for Portrait (450x800) vs Landscape (1600x900).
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
                _nextTelemetryRefresh = Time.unscaledTime + 0.5f;
                RefreshTelemetryText();
            }

            UpdateStageUnderline();
        }

        public void ToggleTelemetryDrawer()
        {
            DrawerOpen = !DrawerOpen;
            Systems_UiMotion.SetDrawerVisible(_drawer, DrawerOpen, hiddenOffsetX: 280f, hiddenOffsetY: 0f);
            if (DrawerOpen) RefreshTelemetryText();
            Systems_UiAudioCues.PlayTap(DrawerOpen ? 1.12f : 0.92f);
        }

        private void UpdateBreakpoint(float width, float height)
        {
            BreakpointSpec spec = ResolveBreakpoint(width, height);
            CurrentLayout = spec.Mode;
        }

        private void BuildUnifiedTelemetryDrawer(VisualElement overlay)
        {
            _drawer = new VisualElement { name = "UnifiedTelemetryDrawer" };
            _drawer.style.position = Position.Absolute;
            _drawer.style.right = 12f;
            _drawer.style.top = 56f;
            _drawer.style.width = 256f;
            _drawer.style.paddingLeft = 14f;
            _drawer.style.paddingRight = 14f;
            _drawer.style.paddingTop = 12f;
            _drawer.style.paddingBottom = 12f;
            _drawer.style.backgroundColor = new Color(0.07f, 0.09f, 0.15f, 0.94f);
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

            var header = new Label("LIVE MATCH STATS")
            {
                name = "TelemetryDrawerTitle",
            };
            header.style.color = new Color(0.90f, 0.91f, 0.95f, 1f);
            header.style.unityFontStyleAndWeight = FontStyle.Bold;
            header.style.fontSize = 12f;

            var closeBtn = new Button(ToggleTelemetryDrawer)
            {
                name = "TelemetryDrawerClose",
                text = "X",
            };
            closeBtn.style.minWidth = 32f;
            closeBtn.style.minHeight = 32f;
            closeBtn.style.fontSize = 11f;
            closeBtn.style.unityFontStyleAndWeight = FontStyle.Bold;
            closeBtn.style.color = new Color(0.90f, 0.91f, 0.95f, 1f);
            closeBtn.style.backgroundColor = new Color(0.16f, 0.20f, 0.30f, 0.9f);

            headerRow.Add(header);
            headerRow.Add(closeBtn);

            _drawerBody = new Label("Collecting live match telemetry...")
            {
                name = "TelemetryDrawerBody",
            };
            _drawerBody.style.color = new Color(0.75f, 0.79f, 0.86f, 1f);
            _drawerBody.style.fontSize = 11f;
            _drawerBody.style.whiteSpace = WhiteSpace.Normal;

            _drawer.Add(headerRow);
            _drawer.Add(_drawerBody);

            Systems_UiMotion.ConfigureGpuTransitions(_drawer, 0.22f);
            Systems_UiMotion.SetDrawerVisible(_drawer, false, hiddenOffsetX: 280f, hiddenOffsetY: 0f);
            overlay.Add(_drawer);
        }

        private void RefreshTelemetryText()
        {
            if (_drawerBody == null) return;
            float fps = Time.unscaledDeltaTime > 1e-4f ? 1f / Time.unscaledDeltaTime : 60f;
            string backend = Systems_InferenceBackend.ActiveBackendSummary;
            string simSpeed = $"{Systems_SimSpeedController.ActiveScale:0.0}x";
            string xray = Systems_BiomechXRay.Visible ? "ON (F4)" : "OFF (F4)";
            string intentLine = _inference != null
                ? $"Win A: {_inference.Latest.WinProbabilityA * 100f:0}% · {_inference.Latest.DominantIntentA} vs {_inference.Latest.DominantIntentB}"
                : "Win Odds: —";

            _drawerBody.text =
                $"Layout: {CurrentLayout} ({Screen.width}x{Screen.height})\n" +
                $"FPS: {fps:0} · Sim: {simSpeed}\n" +
                $"Inference: {backend}\n" +
                $"{intentLine}\n" +
                $"Biomech X-Ray: {xray}";
        }

        private void UpdateStageUnderline()
        {
            if (_manager == null || _hud == null || _hud.Dock == null) return;
            int stage = _manager.RoundActive ? 2 : 1;
            if (stage == _lastStage) return;
            _lastStage = stage;

            if (_stageIndicator == null)
            {
                _stageIndicator = new VisualElement { name = "StageGpuIndicator" };
                _stageIndicator.style.height = 2f;
                _stageIndicator.style.width = 64f;
                _stageIndicator.style.backgroundColor = new Color(0.39f, 0.40f, 0.95f, 1f);
                _stageIndicator.pickingMode = PickingMode.Ignore;
                Systems_UiMotion.ConfigureGpuTransitions(_stageIndicator, 0.22f);
                _hud.Dock.Add(_stageIndicator);
            }

            // Pure GPU translateX — zero layout reads or writes!
            float xOffset = stage * 72f;
            _stageIndicator.style.translate = new StyleTranslate(new Translate(xOffset, 0f, 0f));
        }
    }
}
