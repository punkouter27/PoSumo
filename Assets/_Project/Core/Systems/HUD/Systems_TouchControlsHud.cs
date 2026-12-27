using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// Ergonomic bottom-dock touch controls overlay for 1P mode on mobile/portrait
    /// viewports (item #18). Strictly inside the dock safe area, >= 44pt buttons.
    public sealed class Systems_TouchControlsHud : MonoBehaviour
    {
        private Systems_HudRoot _hud;
        private Systems_PlayerController _controller;
        private VisualElement _bar;

        private bool _backHeld;
        private bool _braceHeld;
        private bool _driveHeld;
        private bool _shoveHeld;
        private bool _throwHeld;

        private void Start()
        {
            bool show = Systems_MatchMode.ActiveMode == Systems_MatchMode.PlayMode.OnePlayer
                && (Application.isMobilePlatform
                    || Systems_ResponsiveHudPolish.CurrentLayout == Systems_ResponsiveHudPolish.LayoutMode.Portrait
                    || Systems_MatchMode.ShowTouchControlsOverride);
            if (!show)
            {
                enabled = false;
                return;
            }

            _hud = FindAnyObjectByType<Systems_HudRoot>();
            _controller = FindAnyObjectByType<Systems_PlayerController>();
            if (_hud == null || _hud.Dock == null || _controller == null)
            {
                enabled = false;
                return;
            }
            BuildPad();
        }

        private void BuildPad()
        {
            _bar = new VisualElement { name = "TouchControlsBar" };
            _bar.style.flexDirection = FlexDirection.Row;
            _bar.style.justifyContent = Justify.SpaceBetween;
            _bar.style.alignItems = Align.Center;
            _bar.style.marginTop = 6f;
            _bar.style.paddingLeft = 4f;
            _bar.style.paddingRight = 4f;

            var leftGroup = new VisualElement { name = "TouchMoveGroup" };
            leftGroup.style.flexDirection = FlexDirection.Row;
            leftGroup.Add(HoldButton("TouchBackBtn", "< BACK", down => _backHeld = down));
            var brace = HoldButton("TouchBraceBtn", "BRACE", down => _braceHeld = down);
            brace.style.marginLeft = 6f;
            var drive = HoldButton("TouchDriveBtn", "DRIVE >", down => _driveHeld = down);
            drive.style.marginLeft = 6f;
            leftGroup.Add(brace);
            leftGroup.Add(drive);

            var rightGroup = new VisualElement { name = "TouchActionGroup" };
            rightGroup.style.flexDirection = FlexDirection.Row;
            rightGroup.Add(HoldButton("TouchShoveBtn", "SHOVE", down => _shoveHeld = down, accent: true));
            var thr = HoldButton("TouchThrowBtn", "THROW", down => _throwHeld = down, accent: true);
            thr.style.marginLeft = 6f;
            rightGroup.Add(thr);

            _bar.Add(leftGroup);
            _bar.Add(rightGroup);
            _hud.Dock.Add(_bar);
        }

        private Button HoldButton(string name, string text, System.Action<bool> setter, bool accent = false)
        {
            var btn = new Button { name = name, text = text };
            btn.style.minWidth = 58f;
            btn.style.minHeight = 44f;
            btn.style.fontSize = 11f;
            btn.style.unityFontStyleAndWeight = FontStyle.Bold;
            btn.style.color = accent ? new Color(0.10f, 0.08f, 0.05f, 1f) : new Color(0.92f, 0.93f, 0.97f, 1f);
            btn.style.backgroundColor = accent
                ? new Color(0.96f, 0.72f, 0.28f, 0.95f)
                : new Color(0.14f, 0.18f, 0.28f, 0.92f);
            btn.Round(8);
            btn.RegisterCallback<PointerDownEvent>(_ => { setter(true); PushInput(); });
            btn.RegisterCallback<PointerUpEvent>(_ => { setter(false); PushInput(); });
            btn.RegisterCallback<PointerLeaveEvent>(_ => { setter(false); PushInput(); });
            return btn;
        }

        private void PushInput()
        {
            if (_controller == null) return;
            float moveX = (_driveHeld ? 1f : 0f) + (_backHeld ? -1f : 0f);
            _controller.SetVirtualInput(0, moveX, _driveHeld, _braceHeld, _shoveHeld, _throwHeld);
        }

        private void OnDestroy()
        {
            if (_bar != null && _bar.parent != null) _bar.parent.Remove(_bar);
        }
    }
}
