using UnityEngine;

namespace PoSumo
{
    /// Two-state HUD detail toggle: CLEAN (minimal score + stamina) or FULL
    /// (adds commentary, win odds, and body-damage figures).
    public static class Systems_HudDensity
    {
        public enum Level
        {
            Minimal = 0,
            Full = 1,
        }

        private const string PREF_KEY = "posumo.hudDensity";

        private static Level _current = Level.Minimal;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reload()
        {
            int raw = PlayerPrefs.GetInt(PREF_KEY, (int)Level.Minimal);
            _current = raw > 0 ? Level.Full : Level.Minimal;
        }

        public static Level Current
        {
            get => _current;
            set
            {
                if (_current == value) return;
                _current = value;
                PlayerPrefs.SetInt(PREF_KEY, (int)value);
                PlayerPrefs.Save();
            }
        }

        /// The caster's one-line chyron under the scorebug.
        public static bool ShowsCaster => _current == Level.Full;

        /// The win-chance row in the dock.
        public static bool ShowsWinOdds => _current == Level.Full;

        /// The two six-region damage figures in the dock.
        public static bool ShowsDamageFigures => _current == Level.Full;

        public static string Name(Level level) => level == Level.Full ? "FULL" : "CLEAN";
    }
}
