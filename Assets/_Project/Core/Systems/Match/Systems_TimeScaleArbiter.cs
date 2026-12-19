using UnityEngine;

namespace PoSumo
{
    /// <summary>
    /// Single owner of <see cref="Time.timeScale"/>. Callers claim or release a named
    /// priority layer instead of overwriting the global scalar directly, so pause,
    /// benchmarks, hitstop/slow-mo finishes, and sim-speed presets never clobber one another.
    /// Never alters <see cref="Time.fixedDeltaTime"/> (locked at 0.02 s for brain parity).
    /// </summary>
    public static class Systems_TimeScaleArbiter
    {
        public enum Layer
        {
            SimSpeed = 0,
            SlowMo = 1,
            Hitstop = 2,
            Benchmark = 3,
            Pause = 4,
        }

        private const int LAYER_COUNT = 5;
        private static readonly bool[] _active = new bool[LAYER_COUNT];
        private static readonly float[] _values = new float[LAYER_COUNT];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetAll()
        {
            ClearAll();
        }

        /// <summary>Sets or updates a layer's requested timeScale and reapplies the highest active layer.</summary>
        public static void Set(Layer layer, float scale)
        {
            int idx = (int)layer;
            _active[idx] = true;
            _values[idx] = Mathf.Max(0f, scale);
            Apply();
        }

        /// <summary>Releases a layer's claim and falls back to the next highest active layer (or 1.0).</summary>
        public static void Clear(Layer layer)
        {
            int idx = (int)layer;
            if (!_active[idx]) return;
            _active[idx] = false;
            _values[idx] = 1f;
            Apply();
        }

        /// <summary>Clears every layer (e.g. on scene transition back to the bracket) and restores 1.0.</summary>
        public static void ClearAll()
        {
            for (int i = 0; i < LAYER_COUNT; i++)
            {
                _active[i] = false;
                _values[i] = 1f;
            }
            Time.timeScale = 1f;
        }

        /// <summary>Current effective timeScale determined by the highest active layer.</summary>
        public static float EffectiveScale
        {
            get
            {
                for (int i = LAYER_COUNT - 1; i >= 0; i--)
                {
                    if (_active[i]) return _values[i];
                }
                return 1f;
            }
        }

        private static void Apply()
        {
            Time.timeScale = EffectiveScale;
        }
    }
}
