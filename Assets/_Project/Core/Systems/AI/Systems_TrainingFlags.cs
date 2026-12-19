using UnityEngine;

namespace PoSumo
{
    /// Command-line switches a TRAINING env player can be launched with
    /// (mlagents-learn `--env-args`, or `env_settings.env_args` in the YAML).
    ///
    /// Exists for one reason: a vector-shape flag such as `balanceObservations`
    /// must be OFF on the character sheet while the shipped brain is the one
    /// without it, and ON in the env that trains its replacement. The env build
    /// snapshots the sheet, so flipping the sheet to build the env and back again
    /// is exactly the kind of manual step that ships a STALE BRAIN. With this the
    /// sheet stays as the game needs it and the config asks for the wider vector.
    ///
    /// Inert in the Editor and in the game, which never pass the arguments — same
    /// rule as `Systems_TrainingFighter`.
    public static class Systems_TrainingFlags
    {
        private const string BALANCE_ARG = "-posumoBalanceObs";
        private const string GRIP_OBS_ARG = "-posumoGripObs";
        private const string LIMB_OBS_ARG = "-posumoLimbObs";
        private const string OPP_META_OBS_ARG = "-posumoOppMetaObs";
        private const string OPP_BALANCE_OBS_ARG = "-posumoOppBalanceObs";
        private const string TENDENCY_OBS_ARG = "-posumoTendencyObs";
        private const string GRIP_ACTIONS_ARG = "-posumoGripActions";
        private const string VARIABLE_LUNGE_ARG = "-posumoVariableLunge";
        private const string NEXT_GEN_ALL_ARG = "-posumoNextGenAll";

        private static bool _resolved;
        private static bool _balance;
        private static bool _gripObs;
        private static bool _limbObs;
        private static bool _oppMetaObs;
        private static bool _oppBalanceObs;
        private static bool _tendencyObs;
        private static bool _gripActions;
        private static bool _variableLunge;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlaySessionStart()
        {
            _resolved = false;
            _balance = false;
            _gripObs = false;
            _limbObs = false;
            _oppMetaObs = false;
            _oppBalanceObs = false;
            _tendencyObs = false;
            _gripActions = false;
            _variableLunge = false;
        }

        /// True when this env player was launched with -posumoBalanceObs (or -posumoNextGenAll).
        public static bool ForceBalanceObservations { get { Resolve(); return _balance; } }
        public static bool ForceBeltGripObservations { get { Resolve(); return _gripObs; } }
        public static bool ForceOpponentLimbObservations { get { Resolve(); return _limbObs; } }
        public static bool ForceOpponentMetaObservations { get { Resolve(); return _oppMetaObs; } }
        public static bool ForceOpponentBalanceObservations { get { Resolve(); return _oppBalanceObs; } }
        public static bool ForceTendencyObservations { get { Resolve(); return _tendencyObs; } }
        public static bool ForceBeltGripActions { get { Resolve(); return _gripActions; } }
        public static bool ForceVariableLunge { get { Resolve(); return _variableLunge; } }

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            if (Application.isEditor) return;
            string[] args = System.Environment.GetCommandLineArgs();
            for (int argIndex = 0; argIndex < args.Length; argIndex++)
            {
                string a = args[argIndex];
                if (string.Equals(a, NEXT_GEN_ALL_ARG, System.StringComparison.OrdinalIgnoreCase))
                {
                    _balance = _gripObs = _limbObs = _oppMetaObs = _oppBalanceObs = _tendencyObs = true;
                    _gripActions = _variableLunge = true;
                    Systems_Log.Info("[TRAINFLAGS] all next-gen observations & actions forced ON for this env");
                    continue;
                }
                if (string.Equals(a, BALANCE_ARG, System.StringComparison.OrdinalIgnoreCase))
                {
                    _balance = true;
                    Systems_Log.Info("[TRAINFLAGS] balance observations forced ON for this env");
                }
                else if (string.Equals(a, GRIP_OBS_ARG, System.StringComparison.OrdinalIgnoreCase)) _gripObs = true;
                else if (string.Equals(a, LIMB_OBS_ARG, System.StringComparison.OrdinalIgnoreCase)) _limbObs = true;
                else if (string.Equals(a, OPP_META_OBS_ARG, System.StringComparison.OrdinalIgnoreCase)) _oppMetaObs = true;
                else if (string.Equals(a, OPP_BALANCE_OBS_ARG, System.StringComparison.OrdinalIgnoreCase)) _oppBalanceObs = true;
                else if (string.Equals(a, TENDENCY_OBS_ARG, System.StringComparison.OrdinalIgnoreCase)) _tendencyObs = true;
                else if (string.Equals(a, GRIP_ACTIONS_ARG, System.StringComparison.OrdinalIgnoreCase)) _gripActions = true;
                else if (string.Equals(a, VARIABLE_LUNGE_ARG, System.StringComparison.OrdinalIgnoreCase)) _variableLunge = true;
            }
        }
    }
}
