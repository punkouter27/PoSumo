using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// Symmetrical Inline Sim-Speed (`0.5x | 1x | 2x | 4x`) & Instant-Replay Pill Bar tucked
    /// cleanly into the match dock (Polish item #9). All active-pill emphasis uses GPU-composited
    /// `style.scale` + `style.opacity` with zero layout reflow.
    public sealed class Systems_HudDockControls : MonoBehaviour
    {
        private static readonly Systems_SimSpeedController.SpeedPreset[] Presets =
        {
            Systems_SimSpeedController.SpeedPreset.Half,
            Systems_SimSpeedController.SpeedPreset.Normal,
            Systems_SimSpeedController.SpeedPreset.Double,
            Systems_SimSpeedController.SpeedPreset.Quad,
        };

        private static readonly string[] Labels = { "0.5x", "1x", "2x", "4x" };

        private readonly Button[] _speedButtons = new Button[4];
        private Button _replayButton;
        private Systems_HudRoot _hud;
        private Systems_ReplayRecorder _replay;

        private void OnEnable() => Systems_SimSpeedController.SpeedChanged += OnSpeedChanged;

        private void OnDisable() => Systems_SimSpeedController.SpeedChanged -= OnSpeedChanged;

        private void Start()
        {
            _hud = FindAnyObjectByType<Systems_HudRoot>();
            _replay = FindAnyObjectByType<Systems_ReplayRecorder>();
            if (_hud == null || _hud.Dock == null) return;

            BuildPillBar(_hud.Dock);
            HighlightActive(Systems_SimSpeedController.ActivePreset);
        }

        private void BuildPillBar(VisualElement dock)
        {
            var bar = new VisualElement { name = "SimSpeedReplayBar" };
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.flexWrap = Wrap.Wrap;
            bar.style.justifyContent = Justify.Center;
            bar.style.alignItems = Align.Center;
            bar.style.marginTop = 4f;
            bar.style.marginBottom = 4f;

            var speedTag = new Label("SPEED") { name = "SpeedBarLabel" };
            speedTag.style.fontSize = 10f;
            speedTag.style.unityFontStyleAndWeight = FontStyle.Bold;
            speedTag.style.color = new Color(0.60f, 0.65f, 0.76f, 1f);
            speedTag.style.marginRight = 6f;
            speedTag.pickingMode = PickingMode.Ignore;
            bar.Add(speedTag);

            for (int i = 0; i < Presets.Length; i++)
            {
                int idx = i;
                var btn = new Button(() =>
                {
                    Systems_SimSpeedController.ApplyPreset(Presets[idx]);
                    Systems_UiAudioCues.PlayTap(0.9f + idx * 0.12f);
                })
                {
                    name = $"SpeedPill_{Labels[i]}",
                    text = Labels[i],
                };
                StylePill(btn);
                _speedButtons[i] = btn;
                bar.Add(btn);
            }

            _replayButton = new Button(() =>
            {
                if (_replay != null && _replay.HasReplay)
                {
                    _replay.ExportJson(stride: 4);
                    _replayButton.text = "CLIP SAVED";
                    _replayButton.schedule.Execute(() =>
                    {
                        if (_replayButton != null) _replayButton.text = "SAVE CLIP";
                    }).StartingIn(1600);
                    Systems_UiAudioCues.PlayChime(1.1f);
                }
                else
                {
                    _replayButton.text = "NO FRAMES";
                    _replayButton.schedule.Execute(() =>
                    {
                        if (_replayButton != null) _replayButton.text = "SAVE CLIP";
                    }).StartingIn(1200);
                }
            })
            {
                name = "ReplayPill",
                text = "SAVE CLIP",
            };
            StylePill(_replayButton);
            bar.Add(_replayButton);

            dock.Add(bar);
        }

        private static void StylePill(Button btn)
        {
            btn.style.minWidth = 48f;
            btn.style.minHeight = 40f;
            btn.style.marginLeft = 3f;
            btn.style.marginRight = 3f;
            btn.style.paddingLeft = 8f;
            btn.style.paddingRight = 8f;
            btn.style.fontSize = 11f;
            btn.style.unityFontStyleAndWeight = FontStyle.Bold;
            btn.style.color = new Color(0.90f, 0.91f, 0.95f, 1f);
            btn.style.backgroundColor = new Color(0.11f, 0.14f, 0.22f, 0.92f);
            btn.style.borderTopLeftRadius = 6f;
            btn.style.borderTopRightRadius = 6f;
            btn.style.borderBottomLeftRadius = 6f;
            btn.style.borderBottomRightRadius = 6f;
            btn.style.borderLeftWidth = 1f;
            btn.style.borderRightWidth = 1f;
            btn.style.borderTopWidth = 1f;
            btn.style.borderBottomWidth = 1f;
            btn.style.borderLeftColor = new Color(0.24f, 0.30f, 0.44f, 1f);
            btn.style.borderRightColor = new Color(0.24f, 0.30f, 0.44f, 1f);
            btn.style.borderTopColor = new Color(0.24f, 0.30f, 0.44f, 1f);
            btn.style.borderBottomColor = new Color(0.24f, 0.30f, 0.44f, 1f);
            Systems_UiMotion.ConfigureGpuTransitions(btn, 0.14f);
        }

        private void OnSpeedChanged(Systems_SimSpeedController.SpeedPreset preset, float scale) =>
            HighlightActive(preset);

        private void HighlightActive(Systems_SimSpeedController.SpeedPreset active)
        {
            for (int i = 0; i < _speedButtons.Length; i++)
            {
                if (_speedButtons[i] == null) continue;
                bool isSel = Presets[i] == active;
                Systems_UiMotion.SetScalePop(_speedButtons[i], isSel ? 1.06f : 1.0f, isSel ? 1.0f : 0.72f);
                Color accent = isSel ? new Color(0.39f, 0.40f, 0.95f, 1f) : new Color(0.24f, 0.30f, 0.44f, 1f);
                _speedButtons[i].style.borderLeftColor = accent;
                _speedButtons[i].style.borderRightColor = accent;
                _speedButtons[i].style.borderTopColor = accent;
                _speedButtons[i].style.borderBottomColor = accent;
            }
        }
    }
}
