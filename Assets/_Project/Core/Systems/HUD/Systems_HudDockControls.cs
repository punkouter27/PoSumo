using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// Minimalist single-pill match speed toggle (`1x / 2x`) inside the dock.
    /// Decluttered from the old 7-button bar; X-Ray and Inspector live in Settings.
    public sealed class Systems_HudDockControls : MonoBehaviour
    {
        private Button _speedButton;
        private Systems_HudRoot _hud;

        private void OnEnable() => Systems_SimSpeedController.SpeedChanged += OnSpeedChanged;
        private void OnDisable() => Systems_SimSpeedController.SpeedChanged -= OnSpeedChanged;

        private void Start()
        {
            _hud = FindAnyObjectByType<Systems_HudRoot>();
            if (_hud == null || _hud.Dock == null) return;
            BuildPillBar(_hud.Dock);
            UpdateLabel(Systems_SimSpeedController.ActivePreset);
        }

        private void BuildPillBar(VisualElement dock)
        {
            var bar = new VisualElement { name = "SimSpeedBar" };
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.justifyContent = Justify.Center;
            bar.style.alignItems = Align.Center;
            bar.style.marginTop = 4f;
            bar.style.marginBottom = 4f;

            _speedButton = new Button(() =>
            {
                bool fast = Systems_SimSpeedController.ActivePreset != Systems_SimSpeedController.SpeedPreset.Double;
                Systems_SimSpeedController.ApplyPreset(fast
                    ? Systems_SimSpeedController.SpeedPreset.Double
                    : Systems_SimSpeedController.SpeedPreset.Normal);
                Systems_UiAudioCues.PlayTap(fast ? 1.12f : 0.94f);
            })
            {
                name = "SpeedTogglePill",
                text = "1x",
            };
            _speedButton.style.minWidth = 72f;
            _speedButton.style.minHeight = 44f;
            _speedButton.style.paddingLeft = 14f;
            _speedButton.style.paddingRight = 14f;
            _speedButton.style.fontSize = 12f;
            _speedButton.style.unityFontStyleAndWeight = FontStyle.Bold;
            _speedButton.style.color = new Color(0.92f, 0.93f, 0.97f, 1f);
            _speedButton.style.backgroundColor = new Color(0.11f, 0.14f, 0.22f, 0.92f);
            _speedButton.Round(8);
            bar.Add(_speedButton);

            dock.Add(bar);
        }

        private void OnSpeedChanged(Systems_SimSpeedController.SpeedPreset preset, float _) => UpdateLabel(preset);

        private void UpdateLabel(Systems_SimSpeedController.SpeedPreset preset)
        {
            if (_speedButton == null) return;
            bool fast = preset == Systems_SimSpeedController.SpeedPreset.Double;
            _speedButton.text = fast ? "SPEED: 2x" : "SPEED: 1x";
            _speedButton.style.color = fast ? Systems_UiKit.Gold : new Color(0.92f, 0.93f, 0.97f, 1f);
        }
    }
}
