using UnityEngine;

namespace PoSumo
{
    /// #2 Deterministic Observation Sanitizer & Action-Rate Low-Pass Clamp.
    ///
    /// Pure, zero-allocation guards that sanitize NaN/Inf/out-of-bounds observations
    /// pre-inference and bound per-step motor slew rate without altering the 53/55-obs
    /// or 14-action interface. Also monitors runtime NanInfCount across active fighters.
    public sealed class Systems_ObsActionGuard : MonoBehaviour
    {
        public const float DEFAULT_OBS_CLAMP = 10f;
        public const float DEFAULT_ACTION_CLAMP = 1f;
        public const float DEFAULT_MAX_SLEW_PER_STEP = 0.45f;
        public const float DEFAULT_EMA_ALPHA = 0.75f;

        private Systems_GameMatchManager _manager;
        private float _checkTimer;

        public int ObservedNanInfTotal { get; private set; }
        public bool IsHealthy => ObservedNanInfTotal == 0;

        /// Sanitizes an observation vector in place, replacing NaN/Inf with 0 and
        /// clamping finite values to [-clampAbs, +clampAbs]. Returns the number of
        /// entries that required correction (0 = clean).
        public static int SanitizeObservations(float[] obs, float clampAbs = DEFAULT_OBS_CLAMP)
        {
            if (obs == null || obs.Length == 0) return 0;
            float limit = clampAbs > 0f ? clampAbs : DEFAULT_OBS_CLAMP;
            int corrected = 0;
            for (int i = 0; i < obs.Length; i++)
            {
                float v = obs[i];
                if (float.IsNaN(v) || float.IsInfinity(v))
                {
                    obs[i] = 0f;
                    corrected++;
                }
                else if (v > limit)
                {
                    obs[i] = limit;
                    corrected++;
                }
                else if (v < -limit)
                {
                    obs[i] = -limit;
                    corrected++;
                }
            }
            return corrected;
        }

        /// Applies deterministic low-pass filtering + per-step slew-rate clamping to
        /// an action buffer in place, updating `prevActions` with the clamped output.
        /// Eliminates high-frequency motor chatter without allocating heap memory.
        public static int ClampAndSmoothActions(
            float[] actions,
            float[] prevActions,
            float maxDeltaPerStep = DEFAULT_MAX_SLEW_PER_STEP,
            float alpha = DEFAULT_EMA_ALPHA,
            float actionAbsMax = DEFAULT_ACTION_CLAMP)
        {
            if (actions == null || actions.Length == 0) return 0;
            float a = Mathf.Clamp(alpha, 0.05f, 1f);
            float maxDelta = Mathf.Max(0.01f, maxDeltaPerStep);
            float absMax = Mathf.Max(0.01f, actionAbsMax);
            int clampedCount = 0;

            for (int i = 0; i < actions.Length; i++)
            {
                float raw = actions[i];
                if (float.IsNaN(raw) || float.IsInfinity(raw))
                {
                    raw = 0f;
                    clampedCount++;
                }
                else if (raw > absMax || raw < -absMax)
                {
                    raw = Mathf.Clamp(raw, -absMax, absMax);
                    clampedCount++;
                }

                float filtered = raw;
                if (prevActions != null && i < prevActions.Length)
                {
                    float prev = prevActions[i];
                    if (float.IsNaN(prev) || float.IsInfinity(prev)) prev = 0f;
                    float ema = prev + a * (raw - prev);
                    float delta = ema - prev;
                    if (delta > maxDelta)
                    {
                        filtered = prev + maxDelta;
                        clampedCount++;
                    }
                    else if (delta < -maxDelta)
                    {
                        filtered = prev - maxDelta;
                        clampedCount++;
                    }
                    else
                    {
                        filtered = ema;
                    }
                    filtered = Mathf.Clamp(filtered, -absMax, absMax);
                    prevActions[i] = filtered;
                }

                actions[i] = filtered;
            }

            return clampedCount;
        }

        private void Awake()
        {
            _manager = GetComponentInParent<Systems_GameMatchManager>();
        }

        private void Update()
        {
            _checkTimer += Time.unscaledDeltaTime;
            if (_checkTimer < 0.5f) return;
            _checkTimer = 0f;

            if (_manager == null) _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager == null) return;

            int total = 0;
            if (_manager.wrestlerA != null) total += _manager.wrestlerA.NanInfCount;
            if (_manager.wrestlerB != null) total += _manager.wrestlerB.NanInfCount;
            ObservedNanInfTotal = total;
        }
    }
}
