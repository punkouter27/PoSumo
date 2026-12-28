using System.Text;
using Unity.MLAgents;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace PoSumo
{
    /// The in-game diagnostics overlay every Po game carries: `Tab` — or the 44pt
    /// "DIAG" corner button, the door a phone has no Tab key for — toggles an opaque
    /// panel with
    ///
    ///     FPS ................ frames over the last refresh window
    ///     Episode reward ..... each fighter's cumulative reward this episode
    ///     Inference latency .. rolling mean of the decision steps (Systems_InferenceClock)
    ///     Curriculum stage ... the school the fighters run in and the bracket stage
    ///     Sim speed .......... BENCHMARK SIM SPEED runs the live arena flat out
    ///                          for a few seconds (Systems_SimBenchmark)
    ///
    /// It lives on one DontDestroyOnLoad object built at startup (with
    /// Systems_DemoMode beside it), draws through its OWN UIDocument on the game's
    /// PanelSettings at a sorting order above every HUD document, and so works the
    /// same on the bracket and in the arena without either scene knowing about it.
    /// Tuning (panel, refresh rate, latency window) is on DemoModeSettings.asset.
    public sealed class Systems_DiagOverlay : MonoBehaviour
    {
        private static readonly Color PanelBg = new Color32(0x12, 0x18, 0x26, 0xFF);
        private static readonly Color PanelLine = new Color32(0x2E, 0x38, 0x52, 0xFF);
        private static readonly Color TextHi = new Color32(0xE6, 0xE9, 0xF2, 0xFF);
        private static readonly Color TextMuted = new Color32(0x9A, 0xA3, 0xB5, 0xFF);
        private static readonly Color Accent = new Color32(0x63, 0x66, 0xF1, 0xFF);

        public static Systems_DiagOverlay Instance { get; private set; }

        /// True while the panel is open.
        public bool Visible { get; private set; }

        private Systems_DemoModeSettings _settings;
        private UIDocument _document;
        private VisualElement _root;
        private Button _button;
        private VisualElement _panel;
        private Label _fps, _reward, _latency, _stage, _aiPhys, _demo, _bench;
        private Button _benchButton;
        private Button _debugButton;
        private readonly StringBuilder _sb = new StringBuilder(160);

        private int _frames;
        private float _elapsed;
        private float _refreshTimer;
        private float _shownFps;
        private bool _hiddenByDemo;
        private bool _lastTouchButtonShown;

        // Local simulation speed benchmark state (uses Systems_TimeScaleArbiter.Layer.Benchmark).
        private bool _benchRunning;
        private float _benchElapsedReal;
        private int _benchFixedTicks;
        private int _benchDecisionsStart;
        private int _benchAgentCount;
        private string _benchResultText = "press the button during a bout";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (Instance != null || Application.isBatchMode) return;
            // Training scenes run headless envs for the trainer: no overlay, no demo.
            if (SceneManager.GetActiveScene().name.StartsWith("SCN_TRAIN")) return;
            var go = new GameObject("PoSumoDiagnostics");
            DontDestroyOnLoad(go);
            go.AddComponent<Systems_DiagOverlay>();
            go.AddComponent<Systems_DemoMode>();
        }

        private void Awake()
        {
            Instance = this;
            _settings = Resources.Load<Systems_DemoModeSettings>(Systems_DemoModeSettings.RESOURCE_PATH);
            if (_settings == null)
            {
                _settings = ScriptableObject.CreateInstance<Systems_DemoModeSettings>();
            }
            Systems_InferenceClock.Window = _settings.latencyWindow;

            // The document goes on an inactive child so its panel settings are in
            // place before UIDocument.OnEnable builds the tree.
            var host = new GameObject("DiagOverlayDocument");
            host.SetActive(false);
            host.transform.SetParent(transform, false);
            _document = host.AddComponent<UIDocument>();
            _document.panelSettings = _settings.overlayPanelSettings;
            _document.sortingOrder = _settings.overlaySortingOrder;
            host.SetActive(true);
            Build();
        }

        private void OnDisable()
        {
            StopBenchmark(restoreOnly: true);
        }

        private void OnDestroy()
        {
            StopBenchmark(restoreOnly: true);
            if (Instance == this) Instance = null;
        }

        /// True when a touch / mobile / narrow portrait viewport needs an on-screen DIAG button (Po Game Standard C12).
        public static bool ShouldShowCornerButton()
        {
            if (Application.isMobilePlatform) return true;
#if ENABLE_INPUT_SYSTEM
            if (Touchscreen.current != null) return true;
#endif
            return Screen.height > Screen.width && Screen.width > 0;
        }

        /// The root of this overlay's document, so demo mode can leave it shown
        /// while it hides every other HUD document.
        public UIDocument Document => _document;

        private void Build()
        {
            _root = _document.rootVisualElement;
            if (_root == null) return;
            _root.Clear();
            _root.pickingMode = PickingMode.Ignore;
            _root.style.position = Position.Absolute;
            _root.style.left = 0;
            _root.style.right = 0;
            _root.style.top = 0;
            _root.style.bottom = 0;

            // TOP-LEFT corner: the title used to sit here; the page draws the name now.
            _button = new Button(Toggle) { text = "DIAG", name = "DiagToggle" };
            _button.style.position = Position.Absolute;
            _button.style.left = Systems_UiKit.SPACE_2;
            _button.style.top = Systems_UiKit.SPACE_2;
            _button.style.width = 72;
            _button.style.height = Systems_UiKit.TOUCH_MIN;
            _button.style.marginLeft = 0;
            _button.style.marginTop = 0;
            _button.style.fontSize = Systems_UiKit.FONT_MICRO;
            _button.style.unityFontStyleAndWeight = FontStyle.Bold;
            _button.style.color = TextHi;
            _button.style.backgroundColor = PanelBg;
            SetBorder(_button, PanelLine, 1, 8);
            _button.focusable = false;
            SyncButtonVisibility(force: true);
            _root.Add(_button);

            _panel = new VisualElement { name = "DiagPanel" };
            _panel.style.position = Position.Absolute;
            _panel.style.left = Systems_UiKit.SPACE_2;
            _panel.style.top = Systems_UiKit.SPACE_2 + Systems_UiKit.TOUCH_MIN + Systems_UiKit.SPACE_2;
            _panel.style.minWidth = 340;
            _panel.style.maxWidth = Length.Percent(90);
            _panel.style.paddingLeft = 16;
            _panel.style.paddingRight = 16;
            _panel.style.paddingTop = 12;
            _panel.style.paddingBottom = 12;
            _panel.style.backgroundColor = PanelBg;
            SetBorder(_panel, PanelLine, 1, 10);
            _panel.pickingMode = PickingMode.Ignore;

            Label title = Line("DIAGNOSTICS  ·  TAB", Systems_UiKit.FONT_MICRO, Accent, true);
            title.style.marginBottom = 6;
            _panel.Add(title);
            _fps = Row("FPS");
            _reward = Row("Episode reward");
            _latency = Row("Inference latency");
            _stage = Row("Curriculum stage");
            _aiPhys = Row("AI & physics");
            _demo = Row("Demo mode");
            _bench = Row("Sim speed");
            _bench.text = _benchResultText;
            _benchButton = new Button(RunBenchmark) { text = "BENCHMARK SIM SPEED", name = "BenchmarkButton" };
            _benchButton.style.marginTop = 8;
            _benchButton.style.marginLeft = 0;
            _benchButton.style.height = Systems_UiKit.TOUCH_MIN;
            _benchButton.style.fontSize = Systems_UiKit.FONT_MICRO;
            _benchButton.style.unityFontStyleAndWeight = FontStyle.Bold;
            _benchButton.style.color = TextHi;
            _benchButton.style.backgroundColor = PanelBg;
            SetBorder(_benchButton, Accent, 1, 8);
            _benchButton.focusable = false;
            _panel.Add(_benchButton);

            _debugButton = new Button(() =>
            {
                SetVisible(false);
                FindAnyObjectByType<Systems_AgentDebug>()?.Toggle();
            }) { text = "FIGHTER DEBUG (F3)", name = "DiagFighterDebugButton" };
            _debugButton.style.marginTop = 6;
            _debugButton.style.marginLeft = 0;
            _debugButton.style.height = Systems_UiKit.TOUCH_MIN;
            _debugButton.style.fontSize = Systems_UiKit.FONT_MICRO;
            _debugButton.style.unityFontStyleAndWeight = FontStyle.Bold;
            _debugButton.style.color = TextMuted;
            _debugButton.style.backgroundColor = PanelBg;
            SetBorder(_debugButton, PanelLine, 1, 8);
            _debugButton.focusable = false;
            _panel.Add(_debugButton);

            _panel.style.display = DisplayStyle.None;
            _root.Add(_panel);
        }

        private Label Row(string caption)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Column;
            row.style.marginTop = 4;
            row.pickingMode = PickingMode.Ignore;
            row.Add(Line(caption.ToUpperInvariant(), Systems_UiKit.FONT_MICRO, TextMuted, false));
            Label value = Line("--", Systems_UiKit.FONT_BODY, TextHi, true);
            row.Add(value);
            _panel.Add(row);
            return value;
        }

        private static Label Line(string text, int size, Color color, bool bold)
        {
            Label label = Systems_UiKit.Text(text, size, color, bold);
            label.pickingMode = PickingMode.Ignore;
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        private static void SetBorder(VisualElement e, Color color, float width, float radius)
        {
            e.style.borderLeftColor = color;
            e.style.borderRightColor = color;
            e.style.borderTopColor = color;
            e.style.borderBottomColor = color;
            e.style.borderLeftWidth = width;
            e.style.borderRightWidth = width;
            e.style.borderTopWidth = width;
            e.style.borderBottomWidth = width;
            e.style.borderTopLeftRadius = radius;
            e.style.borderTopRightRadius = radius;
            e.style.borderBottomLeftRadius = radius;
            e.style.borderBottomRightRadius = radius;
        }

        public void Toggle() => SetVisible(!Visible);

        private void RunBenchmark()
        {
            if (_benchRunning)
            {
                StopBenchmark(restoreOnly: false);
                return;
            }
            Agent_Biped[] fighters = FindObjectsByType<Agent_Biped>();
            if (fighters.Length == 0)
            {
                _benchResultText = "start a bout first to benchmark sim speed";
                if (_bench != null) _bench.text = _benchResultText;
                return;
            }
            _benchRunning = true;
            _benchElapsedReal = 0f;
            _benchFixedTicks = 0;
            _benchDecisionsStart = Systems_InferenceClock.Samples;
            _benchAgentCount = fighters.Length;
            float scale = _settings != null ? Mathf.Max(1f, _settings.benchmarkTimeScale) : 20f;
            Systems_TimeScaleArbiter.Set(Systems_TimeScaleArbiter.Layer.Benchmark, scale);
            if (_benchButton != null) _benchButton.text = "STOP BENCHMARK";
            _benchResultText = $"running ({_settings.benchmarkSeconds:0.0}s at {scale:0}x timeScale)...";
            if (_bench != null) _bench.text = _benchResultText;
            _refreshTimer = float.MaxValue;
        }

        private void StopBenchmark(bool restoreOnly)
        {
            if (!_benchRunning) return;
            _benchRunning = false;
            Systems_TimeScaleArbiter.Clear(Systems_TimeScaleArbiter.Layer.Benchmark);
            if (_benchButton != null) _benchButton.text = "BENCHMARK SIM SPEED";
            if (restoreOnly) return;

            float secs = Mathf.Max(0.05f, _benchElapsedReal);
            float physPerSec = _benchFixedTicks / secs;
            int decisions = Mathf.Max(0, Systems_InferenceClock.Samples - _benchDecisionsStart);
            float decPerSec = decisions / secs;
            float envStepsPerSec = physPerSec * Mathf.Max(1, _benchAgentCount);
            _benchResultText =
                $"{physPerSec:0} phys/s · {envStepsPerSec:0} env/s · {decPerSec:0} dec/s ({secs:0.1}s, local sim speed)\n" +
                $"{SystemInfo.processorType} ({SystemInfo.processorCount} cores) · {SystemInfo.graphicsDeviceName}";
            if (_bench != null) _bench.text = _benchResultText;
        }

        private void FixedUpdate()
        {
            if (_benchRunning)
            {
                _benchFixedTicks++;
            }
        }

        public void SetVisible(bool visible)
        {
            if (Visible == visible) return;
            Visible = visible;
            if (Visible)
            {
                var dbg = FindAnyObjectByType<Systems_AgentDebug>();
                if (dbg != null) dbg.SetVisible(false);
            }
            if (_panel != null) _panel.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            _refreshTimer = float.MaxValue;   // refresh on the next frame
        }

        /// Demo mode hides the corner button with the rest of the HUD, then restores its natural responsive state.
        public void SetButtonShown(bool shown)
        {
            _hiddenByDemo = !shown;
            SyncButtonVisibility(force: true);
        }

        private void SyncButtonVisibility(bool force)
        {
            bool show = !_hiddenByDemo && ShouldShowCornerButton();
            if (!force && show == _lastTouchButtonShown) return;
            _lastTouchButtonShown = show;
            if (_button != null) _button.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void Update()
        {
            Systems_InferenceClock.EnsureHooked();

            // The panel is rebuilt when a scene change took the document's tree away.
            if (_document != null && _document.rootVisualElement != _root) Build();
            SyncButtonVisibility(force: false);

            if (_benchRunning)
            {
                _benchElapsedReal += Time.unscaledDeltaTime;
                float duration = _settings != null ? Mathf.Max(0.5f, _settings.benchmarkSeconds) : 3f;
                if (_benchElapsedReal >= duration)
                {
                    StopBenchmark(restoreOnly: false);
                }
                else if (_bench != null)
                {
                    _bench.text = $"benchmarking... {_benchElapsedReal:0.1}/{duration:0.1}s ({_benchFixedTicks} ticks)";
                }
            }

#if ENABLE_INPUT_SYSTEM
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.tabKey.wasPressedThisFrame) Toggle();
#endif
            _frames++;
            _elapsed += Time.unscaledDeltaTime;
            _refreshTimer += Time.unscaledDeltaTime;
            if (_elapsed >= 0.5f)
            {
                _shownFps = _frames / _elapsed;
                _frames = 0;
                _elapsed = 0f;
            }
            if (!Visible || _refreshTimer < _settings.overlayRefreshSeconds) return;
            _refreshTimer = 0f;
            Refresh();
        }

        private void Refresh()
        {
            _fps.text = _shownFps > 0f ? Mathf.RoundToInt(_shownFps).ToString() : "--";

            _sb.Clear();
            Agent_Biped[] fighters = FindObjectsByType<Agent_Biped>();
            for (int i = 0; i < fighters.Length; i++)
            {
                if (_sb.Length > 0) _sb.Append("   ");
                Agent_Biped f = fighters[i];
                _sb.Append(f.character != null ? f.character.behaviorName : f.name)
                   .Append(' ').Append(f.GetCumulativeReward().ToString("+0.000;-0.000;0.000"));
            }
            _reward.text = _sb.Length > 0 ? _sb.ToString() : "no fighters in this scene";

            _latency.text = Systems_InferenceClock.Samples > 0
                ? $"{Systems_InferenceClock.AverageMs:0.00} ms avg · p95 {Systems_InferenceBackend.LatencyP95Ms:0.00} ms ({Mathf.Min(Systems_InferenceClock.Samples, Systems_InferenceClock.Window)} dec)"
                : "-- (no decision yet)";

            _stage.text = StageText(fighters);

            if (_aiPhys != null)
            {
                Systems_GameMatchManager mgr = Systems_GameMatchManager.Instance;
                Systems_PolicyDirector dir = FindAnyObjectByType<Systems_PolicyDirector>();
                int nan = 0;
                for (int i = 0; i < fighters.Length; i++) nan += fighters[i].NanInfCount;
                string phase = dir != null ? $"{dir.PhaseA}/{dir.PhaseB}" : "menu";
                string stall = mgr != null ? $"stall {mgr.StalemateSeconds:0.0}s · osc {mgr.OscillationRate:0.0}Hz" : "idle";
                _aiPhys.text = $"{Systems_InferenceBackend.ActiveBackendSummary} · {phase} · {stall} · NaN {nan}";
            }

            Systems_DemoMode demo = Systems_DemoMode.Instance;
            _demo.text = demo == null ? "off"
                : demo.Active ? "ON  (any input exits)"
                : $"in {Mathf.CeilToInt(demo.SecondsUntilDemo)} s idle";
        }

        /// The runtime game has no trainer curriculum (inference only), so the
        /// stage reported is the school the brains were graduated into and run in,
        /// plus where the bracket stands; a trainer-driven env adds its lesson.
        private static string StageText(Agent_Biped[] fighters)
        {
            var sb = new StringBuilder(96);
            string school = fighters.Length > 0 ? fighters[0].mode.ToString().ToUpperInvariant() : "BRACKET";
            sb.Append(school).Append(" school");
            if (Systems_TournamentState.Active && !Systems_TournamentState.IsComplete)
            {
                sb.Append(" · ").Append(Systems_TournamentState.RoundName(Systems_TournamentState.CurrentMatch))
                  .Append(" (bout ").Append(Systems_TournamentState.BoutsPlayed + 1)
                  .Append('/').Append(Systems_TournamentState.BoutCount).Append(')');
            }
            else if (Systems_TournamentState.IsComplete)
            {
                sb.Append(" · tournament complete");
            }
            if (Academy.IsInitialized && Academy.Instance.IsCommunicatorOn)
            {
                // The trainer's curriculum lives in environment parameters whose
                // lessons step down over a run (Training/configs/*Real02.yaml).
                var ep = Academy.Instance.EnvironmentParameters;
                sb.Append(" · stand_assist ").Append(ep.GetWithDefault("stand_assist", 0f).ToString("0.00"))
                  .Append(" · obs_delay_max ").Append(Mathf.RoundToInt(ep.GetWithDefault("obs_delay_max", 0f)));
            }
            else
            {
                sb.Append(" · inference only");
            }
            return sb.ToString();
        }
    }
}
