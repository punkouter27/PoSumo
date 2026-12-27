using UnityEngine;

namespace PoSumo
{
    /// Session-wide play mode and Quick Match picker state (items #16, #17, #19).
    /// Supports AI v AI (default tournament), 1P v AI (human drives Side A),
    /// and local 2P (human drives both Side A and Side B).
    public static class Systems_MatchMode
    {
        public enum PlayMode
        {
            AiVsAi = 0,
            OnePlayer = 1,
            TwoPlayer = 2,
        }

        public static PlayMode ActiveMode { get; set; } = PlayMode.AiVsAi;
        public static bool QuickMatchActive { get; private set; }
        public static Agent_CharacterDefinition QuickFighterA { get; private set; }
        public static Agent_CharacterDefinition QuickFighterB { get; private set; }
        public static int? QuickSeedOverride { get; private set; }
        public static bool ShowTouchControlsOverride { get; set; }

        public static string ActiveModeLabel =>
            ActiveMode == PlayMode.OnePlayer ? "1P v AI"
            : ActiveMode == PlayMode.TwoPlayer ? "2P VERSUS"
            : "AI v AI";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            ActiveMode = PlayMode.AiVsAi;
            QuickMatchActive = false;
            QuickFighterA = null;
            QuickFighterB = null;
            QuickSeedOverride = null;
            ShowTouchControlsOverride = false;
        }

        public static bool IsHumanControlled(int teamId)
        {
            if (ActiveMode == PlayMode.OnePlayer) return teamId == 0;
            if (ActiveMode == PlayMode.TwoPlayer) return teamId == 0 || teamId == 1;
            return false;
        }

        public static void StartQuickMatch(
            Agent_CharacterDefinition fighterA,
            Agent_CharacterDefinition fighterB,
            PlayMode mode,
            int? seed = null)
        {
            QuickFighterA = fighterA;
            QuickFighterB = fighterB;
            ActiveMode = mode;
            QuickSeedOverride = seed;
            QuickMatchActive = true;
        }

        public static void ClearQuickMatch()
        {
            QuickMatchActive = false;
            QuickFighterA = null;
            QuickFighterB = null;
            QuickSeedOverride = null;
            ActiveMode = PlayMode.AiVsAi;
        }
    }
}
