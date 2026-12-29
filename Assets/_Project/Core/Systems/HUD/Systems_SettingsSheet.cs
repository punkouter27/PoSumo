using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// Single-panel settings sheet (flattened from the old 3-tab AUDIO / DISPLAY / GAMEPLAY
    /// modal) opened from the top-right menu button on both the bracket and arena screens.
    public sealed class Systems_SettingsSheet
    {
        private const int LEVEL_STEPS = 10;
        private const string MUTE_KEY = "posumo.muted";
        private const string COMMENTARY_KEY = "posumo.commentary";

        private readonly VisualElement _controls;
        private readonly VisualElement _footer;
        private Button _muteButton;
        private Button _hapticsButton;
        private Button _commentaryButton;

        /// The sheet itself. Hand it to the host's modal layer.
        public VisualElement Card { get; }

        /// Play-by-play commentary chyron preference (OFF by default for a clean arena).
        public static bool CommentaryEnabled
        {
            get => PlayerPrefs.GetInt(COMMENTARY_KEY, 0) == 1;
            set
            {
                PlayerPrefs.SetInt(COMMENTARY_KEY, value ? 1 : 0);
                PlayerPrefs.Save();
            }
        }

        public Systems_SettingsSheet(string title, string rules)
        {
            Card = Systems_UiKit.Card(
                new Color(Systems_UiKit.Ink.r, Systems_UiKit.Ink.g, Systems_UiKit.Ink.b, 1f),
                Systems_UiKit.RADIUS_LG);
            Card.style.width = Length.Percent(100);
            Card.style.maxWidth = 520;
            Card.Pad(Systems_UiKit.SPACE_4, Systems_UiKit.SPACE_4);

            Label heading = Systems_UiKit.Text(title, Systems_UiKit.FONT_TITLE, Systems_UiKit.Gold, true);
            heading.style.unityTextAlign = TextAnchor.MiddleCenter;
            Card.Add(heading);

            _controls = Systems_UiKit.Column();
            _controls.style.marginTop = Systems_UiKit.SPACE_2;
            Card.Add(_controls);

            // Audio essentials
            VisualElement soundRow = LabelledRow(_controls, "SOUND");
            _muteButton = Systems_UiKit.ChipButton("", ToggleMute, 96);
            soundRow.Add(_muteButton);
            PaintOnOff(_muteButton, !Muted);

            AddLevelRow(_controls, "MASTER", () => Systems_AudioMix.Master, value => Systems_AudioMix.Master = value);

            // Mobile-only haptics (omitted on WebGL/desktop)
            if (Application.isMobilePlatform)
            {
                VisualElement hapticsRow = LabelledRow(_controls, "VIBRATION");
                _hapticsButton = Systems_UiKit.ChipButton("", ToggleHaptics, 96);
                hapticsRow.Add(_hapticsButton);
                PaintOnOff(_hapticsButton, Systems_FeelFx.HapticsEnabled);
            }

            // Optional play-by-play commentary
            VisualElement commentaryRow = LabelledRow(_controls, "COMMENTARY");
            _commentaryButton = Systems_UiKit.ChipButton("", ToggleCommentary, 96);
            commentaryRow.Add(_commentaryButton);
            PaintOnOff(_commentaryButton, CommentaryEnabled);

            if (!string.IsNullOrEmpty(rules))
            {
                Label rulesText = Systems_UiKit.Text(rules, Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow);
                rulesText.style.whiteSpace = WhiteSpace.Normal;
                rulesText.style.marginTop = Systems_UiKit.SPACE_2;
                rulesText.style.marginBottom = Systems_UiKit.SPACE_1;
                Card.Add(rulesText.NoPick());
            }

            _footer = Systems_UiKit.Column();
            Card.Add(_footer);
        }

        // ---- Host hooks (kept flat in the single controls list) ---------------

        public void AddFooterButton(Button button)
        {
            button.style.marginTop = Systems_UiKit.SPACE_3;
            _footer.Add(button);
        }

        public void AddDisplayToggle(string label, System.Func<bool> read, System.Action toggle)
        {
            if (read == null || toggle == null) return;
            AddToggleRow(_controls, label, read, toggle);
        }

        public void AddDisplayAction(string label, string buttonText, System.Action onClick)
        {
            if (onClick == null) return;
            VisualElement row = LabelledRow(_controls, label);
            row.Add(Systems_UiKit.ChipButton(buttonText, onClick, 96));
        }

        public void AddDisplayInfo(string label, string value)
        {
            VisualElement row = LabelledRow(_controls, label);
            Label text = Systems_UiKit.Text(value, Systems_UiKit.FONT_SMALL, Systems_UiKit.TextLow);
            row.Add(text.NoPick());
        }

        public void AddGameplayToggle(string label, System.Func<bool> read, System.Action toggle)
        {
            if (read == null || toggle == null) return;
            AddToggleRow(_controls, label, read, toggle);
        }

        public void AddGameplayAction(string label, string buttonText, System.Action onClick)
        {
            if (onClick == null) return;
            VisualElement row = LabelledRow(_controls, label);
            row.Add(Systems_UiKit.ChipButton(buttonText, onClick, 96));
        }

        public static void ApplyMutePreference()
        {
            AudioListener.volume = Muted ? 0f : 1f;
        }

        // ---- Controls ---------------------------------------------------------

        private static void AddLevelRow(VisualElement body, string label,
                                        System.Func<float> read, System.Action<float> write)
        {
            VisualElement row = LabelledRow(body, label);

            var boxes = new VisualElement[LEVEL_STEPS];
            VisualElement meter = Systems_UiKit.Row().NoPick();
            meter.style.marginLeft = Systems_UiKit.SPACE_2;
            meter.style.marginRight = Systems_UiKit.SPACE_2;
            for (int boxIndex = 0; boxIndex < LEVEL_STEPS; boxIndex++)
            {
                var box = new VisualElement().NoPick();
                box.style.width = 10;
                box.style.height = 18;
                box.style.marginRight = boxIndex == LEVEL_STEPS - 1 ? 0 : 3;
                box.Round(2);
                boxes[boxIndex] = box;
                meter.Add(box);
            }

            System.Action paint = () =>
            {
                int lit = Mathf.RoundToInt(read() * LEVEL_STEPS);
                for (int boxIndex = 0; boxIndex < LEVEL_STEPS; boxIndex++)
                {
                    boxes[boxIndex].style.backgroundColor =
                        boxIndex < lit ? Systems_UiKit.Gold : Systems_UiKit.Track;
                }
            };
            System.Action<int> step = direction =>
            {
                int boxesLit = Mathf.Clamp(Mathf.RoundToInt(read() * LEVEL_STEPS) + direction,
                                           0, LEVEL_STEPS);
                write(boxesLit / (float)LEVEL_STEPS);
                PlayerPrefs.Save();
                paint();
            };

            row.Add(Systems_UiKit.ChipButton("-", () => step(-1), Systems_UiKit.TOUCH_MIN));
            row.Add(meter);
            row.Add(Systems_UiKit.ChipButton("+", () => step(1), Systems_UiKit.TOUCH_MIN));
            paint();
        }

        private static bool Muted
        {
            get => PlayerPrefs.GetInt(MUTE_KEY, 0) == 1;
            set
            {
                PlayerPrefs.SetInt(MUTE_KEY, value ? 1 : 0);
                PlayerPrefs.Save();
                AudioListener.volume = value ? 0f : 1f;
            }
        }

        private void ToggleMute()
        {
            Muted = !Muted;
            PaintOnOff(_muteButton, !Muted);
        }

        private void ToggleHaptics()
        {
            Systems_FeelFx.HapticsEnabled = !Systems_FeelFx.HapticsEnabled;
            PaintOnOff(_hapticsButton, Systems_FeelFx.HapticsEnabled);
        }

        private void ToggleCommentary()
        {
            CommentaryEnabled = !CommentaryEnabled;
            PaintOnOff(_commentaryButton, CommentaryEnabled);
        }

        private static VisualElement LabelledRow(VisualElement body, string label)
        {
            VisualElement row = Systems_UiKit.Row();
            row.style.marginTop = Systems_UiKit.SPACE_1;
            row.style.minHeight = Systems_UiKit.TOUCH_MIN;
            Label caption = Systems_UiKit.Text(label, Systems_UiKit.FONT_SMALL,
                                               Systems_UiKit.TextMid, true);
            caption.style.flexGrow = 1;
            row.Add(caption.NoPick());
            body.Add(row);
            return row;
        }

        private static VisualElement AddToggleRow(VisualElement body, string label,
                                                  System.Func<bool> read, System.Action toggle)
        {
            VisualElement row = LabelledRow(body, label);
            Button button = null;
            button = Systems_UiKit.ChipButton("", () =>
            {
                toggle();
                PaintOnOff(button, read());
            }, 96);
            row.Add(button);
            PaintOnOff(button, read());
            return row;
        }

        private static void PaintOnOff(Button button, bool on)
        {
            if (button == null) return;
            button.text = on ? "ON" : "OFF";
            button.style.color = on ? Systems_UiKit.Gold : Systems_UiKit.TextLow;
        }
    }
}
