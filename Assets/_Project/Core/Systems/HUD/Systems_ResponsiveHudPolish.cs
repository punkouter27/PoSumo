using UnityEngine;

namespace PoSumo
{
    /// Lean Dual-Orientation Responsive Layout Manager.
    /// Applies symmetrical centered rails on desktop landscape (1600x900) and
    /// full-bleed layout on mobile portrait (450x800). Redundant F7 Inspector drawer
    /// was consolidated into the single Tab Diagnostics Overlay (Systems_DiagOverlay).
    public sealed class Systems_ResponsiveHudPolish : MonoBehaviour
    {
        public enum LayoutMode
        {
            Portrait = 0,  // e.g. 390x844 / 450x800 (2x4 grid, full-bleed dock)
            Landscape = 1, // e.g. 1440x900 / 1600x900 (4x2 grid, centered 960px rail)
        }

        public static LayoutMode CurrentLayout { get; private set; } = LayoutMode.Landscape;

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
        private float _lastAspect = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            CurrentLayout = LayoutMode.Landscape;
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
            UpdateBreakpoint(Screen.width, Screen.height);
        }

        private void Update()
        {
            float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 1.77f;
            if (Mathf.Abs(aspect - _lastAspect) > 0.05f)
            {
                _lastAspect = aspect;
                UpdateBreakpoint(Screen.width, Screen.height);
            }
        }

        private void UpdateBreakpoint(float width, float height)
        {
            BreakpointSpec spec = ResolveBreakpoint(width, height);
            CurrentLayout = spec.Mode;
            if (_hud != null) _hud.ApplyResponsiveRail(width, height);
        }
    }
}
