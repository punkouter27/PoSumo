using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// GPU-composited UI Toolkit animation & responsive ergonomics utility (Polish items #1–#10).
    ///
    /// Strict performance contract: ONLY mutates `style.translate`, `style.scale`, and
    /// `style.opacity` (compositor-only transform/opacity channels). NEVER reads `layout.*` or
    /// writes `width`/`height`/`margin`/`padding`/`left`/`top` during transitions, eliminating
    /// Yoga layout thrashing across desktop landscape (1600x900) and mobile portrait (450x800).
    public static class Systems_UiMotion
    {
        public const float MIN_TOUCH_TARGET_PX = 44f;
        public const float WCAG_AA_CONTRAST_RATIO = 4.5f;
        public static bool UsesCompositedTransitions => CompositedProps.Count == 3;

        private static readonly List<StylePropertyName> CompositedProps = new List<StylePropertyName>
        {
            new StylePropertyName("translate"),
            new StylePropertyName("scale"),
            new StylePropertyName("opacity"),
        };

        private static readonly List<EasingFunction> EaseOutCubic = new List<EasingFunction>
        {
            new EasingFunction(EasingMode.EaseOutCubic),
        };

        /// Configures GPU-only CSS/USS transition properties (`translate`, `scale`, `opacity`).
        public static void ConfigureGpuTransitions(VisualElement element, float durationSeconds = 0.20f)
        {
            if (element == null) return;
            float dur = Mathf.Clamp(durationSeconds, 0.05f, 0.6f);
            element.style.transitionProperty = new StyleList<StylePropertyName>(CompositedProps);
            element.style.transitionDuration = new StyleList<TimeValue>(
                new List<TimeValue> { new TimeValue(dur, TimeUnit.Second) });
            element.style.transitionTimingFunction = new StyleList<EasingFunction>(EaseOutCubic);
        }

        /// Slides and fades a drawer or chyron using compositor-only `translate` + `opacity`.
        public static void SetDrawerVisible(VisualElement element, bool visible, float hiddenOffsetX = 0f, float hiddenOffsetY = 18f)
        {
            if (element == null) return;
            element.style.opacity = visible ? 1f : 0f;
            element.style.translate = visible
                ? new StyleTranslate(new Translate(0f, 0f, 0f))
                : new StyleTranslate(new Translate(hiddenOffsetX, hiddenOffsetY, 0f));
            element.pickingMode = visible ? PickingMode.Position : PickingMode.Ignore;
        }

        /// Applies a pure-scale pop impulse (e.g., score increment, rim warning, button press).
        public static void SetScalePop(VisualElement element, float scale, float opacity = 1f)
        {
            if (element == null) return;
            float s = Mathf.Clamp(scale, 0.5f, 1.5f);
            element.style.scale = new StyleScale(new Scale(new Vector2(s, s)));
            element.style.opacity = Mathf.Clamp01(opacity);
        }

        /// Applies an eased modal scale + fade (`0.96 -> 1.0`, `opacity 0 -> 1`).
        public static void SetModalVisible(VisualElement element, bool visible)
        {
            if (element == null) return;
            float s = visible ? 1f : 0.96f;
            element.style.scale = new StyleScale(new Scale(new Vector2(s, s)));
            element.style.opacity = visible ? 1f : 0f;
            element.pickingMode = visible ? PickingMode.Position : PickingMode.Ignore;
        }

        /// Enforces the 44x44pt minimum touch target on interactive controls (static setup only).
        public static void EnforceTouchTarget(VisualElement control)
        {
            if (control == null) return;
            control.style.minWidth = MIN_TOUCH_TARGET_PX;
            control.style.minHeight = MIN_TOUCH_TARGET_PX;
        }

        /// Computes WCAG 2.1 relative luminance contrast ratio between two sRGB colors.
        public static float ComputeContrastRatio(Color fg, Color bg)
        {
            float l1 = RelativeLuminance(fg);
            float l2 = RelativeLuminance(bg);
            float hi = Mathf.Max(l1, l2);
            float lo = Mathf.Min(l1, l2);
            return (hi + 0.05f) / (lo + 0.05f);
        }

        private static float RelativeLuminance(Color c)
        {
            float r = Linearize(c.r);
            float g = Linearize(c.g);
            float b = Linearize(c.b);
            return 0.2126f * r + 0.7152f * g + 0.0722f * b;
        }

        private static float Linearize(float channel)
        {
            float v = Mathf.Clamp01(channel);
            return v <= 0.03928f ? v / 12.92f : Mathf.Pow((v + 0.055f) / 1.055f, 2.4f);
        }
    }
}
