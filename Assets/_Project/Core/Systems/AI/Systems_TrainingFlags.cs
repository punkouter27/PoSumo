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
        private const string PASSIVE_NECK_ARG = "-posumoPassiveNeck";
        private const string EXTENDED_SELF_COLLISION_ARG = "-posumoExtendedSelfCollision";
        private const string STATIC_KINETIC_FRICTION_ARG = "-posumoStaticKineticFriction";
        private const string ENHANCED_GRAPPLING_ARG = "-posumoEnhancedGrappling";
        private const string REALISM_PHYSICS_ARG = "-posumoRealismPhysics";
        private const string PLAYER_PILOT_ARG = "-posumoPlayerPilot";

        private static bool _resolved;
        private static bool _balance;
        private static bool _gripObs;
        private static bool _limbObs;
        private static bool _oppMetaObs;
        private static bool _oppBalanceObs;
        private static bool _tendencyObs;
        private static bool _gripActions;
        private static bool _variableLunge;
        private static bool _passiveNeck;
        private static bool _extendedSelfCollision;
        private static bool _staticKineticFriction;
        private static bool _enhancedGrappling;
        private static bool _playerPilot;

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
            _passiveNeck = false;
            _extendedSelfCollision = false;
            _staticKineticFriction = false;
            _enhancedGrappling = false;
            _playerPilot = false;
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
        public static bool ForcePassiveNeck { get { Resolve(); return _passiveNeck; } }
        public static bool ForceExtendedSelfCollision { get { Resolve(); return _extendedSelfCollision; } }
        public static bool ForceStaticKineticFriction { get { Resolve(); return _staticKineticFriction; } }
        public static bool ForceEnhancedGrappling { get { Resolve(); return _enhancedGrappling; } }
        /// True when launched with -posumoPlayerPilot (goal-conditioned 1P/2P human-pilot training).
        public static bool ForcePlayerPilot { get { Resolve(); return _playerPilot; } }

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
                else if (string.Equals(a, REALISM_PHYSICS_ARG, System.StringComparison.OrdinalIgnoreCase))
                {
                    _passiveNeck = _extendedSelfCollision = _staticKineticFriction = _enhancedGrappling = true;
                    Systems_Log.Info("[TRAINFLAGS] all realism physics flags forced ON for this env");
                }
                else if (string.Equals(a, PASSIVE_NECK_ARG, System.StringComparison.OrdinalIgnoreCase)) _passiveNeck = true;
                else if (string.Equals(a, EXTENDED_SELF_COLLISION_ARG, System.StringComparison.OrdinalIgnoreCase)) _extendedSelfCollision = true;
                else if (string.Equals(a, STATIC_KINETIC_FRICTION_ARG, System.StringComparison.OrdinalIgnoreCase)) _staticKineticFriction = true;
                else if (string.Equals(a, ENHANCED_GRAPPLING_ARG, System.StringComparison.OrdinalIgnoreCase)) _enhancedGrappling = true;
                else if (string.Equals(a, PLAYER_PILOT_ARG, System.StringComparison.OrdinalIgnoreCase))
                {
                    _playerPilot = true;
                    Systems_Log.Info("[TRAINFLAGS] PlayerPilot goal-conditioned mode forced ON for this env");
                }
            }
        }
    }
}
