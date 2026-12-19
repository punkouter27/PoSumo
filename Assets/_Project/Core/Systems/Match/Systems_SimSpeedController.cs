using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PoSumo
{
    /// Configurable simulation speed controller (Section 5.1.2).
    /// Supports `0.5x`, `1x`, `2x`, `4x`, and headless fast-forward (`FastForward`) by scaling
    /// `Time.timeScale` while strictly preserving `Time.fixedDeltaTime = 0.02f` so fixed-timestep
    /// Box2D physics and ML-Agents decision cadence remain 100% deterministic.
    public sealed class Systems_SimSpeedController : MonoBehaviour
    {
        public enum SpeedPreset
        {
            Half = 0,        // 0.5x
            Normal = 1,      // 1.0x
            Double = 2,      // 2.0x
            Quad = 3,        // 4.0x
            FastForward = 4, // 16.0x headless / tournament fast-forward
        }

        public const float CANONICAL_FIXED_DT = 0.02f;

        public static SpeedPreset ActivePreset { get; private set; } = SpeedPreset.Normal;
        public static float ActiveScale => ScaleForPreset(ActivePreset);
        public static event Action<SpeedPreset, float> SpeedChanged;

        private float _previousFixedDt = CANONICAL_FIXED_DT;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            ActivePreset = SpeedPreset.Normal;
            SpeedChanged = null;
        }

        private void OnEnable()
        {
            _previousFixedDt = Time.fixedDeltaTime > 0f ? Time.fixedDeltaTime : CANONICAL_FIXED_DT;
            ApplyPreset(ActivePreset);
        }

        private void OnDisable()
        {
            Systems_TimeScaleArbiter.Clear(Systems_TimeScaleArbiter.Layer.SimSpeed);
            Time.fixedDeltaTime = _previousFixedDt;
        }

        private void Update()
        {
            if (Keyboard.current == null) return;
            if (Keyboard.current.rightBracketKey.wasPressedThisFrame) StepPreset(+1);
            else if (Keyboard.current.leftBracketKey.wasPressedThisFrame) StepPreset(-1);
        }

        public static float ScaleForPreset(SpeedPreset preset)
        {
            switch (preset)
            {
                case SpeedPreset.Half: return 0.5f;
                case SpeedPreset.Normal: return 1.0f;
                case SpeedPreset.Double: return 2.0f;
                case SpeedPreset.Quad: return 4.0f;
                case SpeedPreset.FastForward: return 16.0f;
                default: return 1.0f;
            }
        }

        /// Applies the preset without modifying `Time.fixedDeltaTime` (preserves physics determinism).
        public static void ApplyPreset(SpeedPreset preset)
        {
            ActivePreset = preset;
            float scale = ScaleForPreset(preset);
            Time.fixedDeltaTime = CANONICAL_FIXED_DT;
            Systems_TimeScaleArbiter.Set(Systems_TimeScaleArbiter.Layer.SimSpeed, scale);
            // Allow enough physics sub-steps per rendered frame at 4x/16x without spiral of death.
            Time.maximumDeltaTime = Mathf.Max(0.1f, CANONICAL_FIXED_DT * Mathf.Ceil(scale) * 2f);
            SpeedChanged?.Invoke(preset, scale);
        }

        public static void StepPreset(int delta)
        {
            int next = Mathf.Clamp((int)ActivePreset + delta, (int)SpeedPreset.Half, (int)SpeedPreset.FastForward);
            ApplyPreset((SpeedPreset)next);
        }

        /// Runs `fixedSteps` deterministic fixed-timestep iterations in headless fast-forward mode
        /// (decoupled from rendering frames; ideal for tournament fast-sim and tests).
        public static int RunHeadlessFastForward(int fixedSteps, Action<int, float> onFixedStep)
        {
            int steps = Mathf.Max(0, fixedSteps);
            for (int i = 0; i < steps; i++)
            {
                onFixedStep?.Invoke(i, CANONICAL_FIXED_DT);
            }
            return steps;
        }
    }
}
