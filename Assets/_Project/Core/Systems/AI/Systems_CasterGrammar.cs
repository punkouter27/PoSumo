using System;
using UnityEngine;

namespace PoSumo
{
    /// #4 Zero-Cost Deterministic Play-by-Play Caster & Kimarite Grammar.
    ///
    /// Planned-feature module (currently test-only; live caster is <see cref="Systems_Caster"/>).
    /// Replaces runtime LLM commentary APIs ($0/mo cloud cost, 0 ms network latency)
    /// with a structured deterministic rule grammar driven by live sumo kinematics
    /// and match telemetry. Produces crisp broadcast lines (<6 words) and authentic
    /// kimarite calls with anti-repeat memory and cooldown gating.
    public sealed class Systems_CasterGrammar : MonoBehaviour
    {
        public enum KimariteKind : byte
        {
            Yorikiri = 0,     // Frontal force-out
            Oshidashi = 1,    // Frontal push-out
            Uwatenage = 2,    // Overarm throw / topple
            Hatakikomi = 3,   // Slap-down / forward collapse
            Tsukiotoshi = 4,  // Thrust-down / heavy impact KO
            Kotenage = 5,     // Armlock / scramble ring-out
        }

        public readonly struct FinishTelemetry
        {
            public readonly bool RingOut;
            public readonly bool WasKnockout;
            public readonly bool WinnerLungedRecently;
            public readonly float WinnerSpeedTowardLoser;
            public readonly float LoserDownwardSpeed;
            public readonly float RimMarginAtFinish;

            public FinishTelemetry(
                bool ringOut,
                bool wasKnockout,
                bool winnerLungedRecently,
                float winnerSpeedTowardLoser,
                float loserDownwardSpeed,
                float rimMarginAtFinish)
            {
                RingOut = ringOut;
                WasKnockout = wasKnockout;
                WinnerLungedRecently = winnerLungedRecently;
                WinnerSpeedTowardLoser = winnerSpeedTowardLoser;
                LoserDownwardSpeed = loserDownwardSpeed;
                RimMarginAtFinish = rimMarginAtFinish;
            }
        }

        private static readonly string[] s_openingTemplates =
        {
            "{0} vs {1} — TACHIAI!",
            "CENTER RING: {0} MEETS {1}!",
            "CLAY IS SET — {0} AND {1}!",
        };

        private static readonly string[] s_rimDangerTemplates =
        {
            "{0} ON THE TAWARA!",
            "NO MAT LEFT FOR {0}!",
            "{0} DIGGING IN AT THE RIM!",
        };

        private static readonly string[] s_comebackTemplates =
        {
            "{0} TURNS THE TIDE!",
            "MASSIVE REVERSAL BY {0}!",
            "{0} REFUSES TO GO OUT!",
        };

        private static readonly string[] s_staminaTemplates =
        {
            "{0} IS GASSING OUT!",
            "HEAVY BREATHING FROM {0}!",
            "{0} RUNNING ON FUMES!",
        };

        private static readonly string[] s_kimariteNames =
        {
            "YORIKIRI",
            "OSHIDASHI",
            "UWATENAGE",
            "HATAKIKOMI",
            "TSUKIOTOSHI",
            "KOTENAGE",
        };

        private int _lastVariantIndex = -1;
        private float _lastCallTime = -10f;
        public float CooldownSeconds = 2.5f;
        public string LastCall { get; private set; } = string.Empty;

        /// Pure rule-based Kimarite classifier derived from finish kinematics.
        public static KimariteKind ClassifyKimarite(in FinishTelemetry t)
        {
            if (t.WasKnockout)
            {
                return KimariteKind.Tsukiotoshi;
            }
            if (t.RingOut)
            {
                if (t.WinnerLungedRecently && t.WinnerSpeedTowardLoser >= 2.2f)
                {
                    return KimariteKind.Oshidashi;
                }
                if (t.RimMarginAtFinish <= 0.35f && t.WinnerSpeedTowardLoser >= 0.8f)
                {
                    return KimariteKind.Yorikiri;
                }
                return KimariteKind.Kotenage;
            }
            if (t.LoserDownwardSpeed >= 3.0f && t.WinnerLungedRecently)
            {
                return KimariteKind.Hatakikomi;
            }
            return KimariteKind.Uwatenage;
        }

        public static string KimariteLabel(KimariteKind kind)
        {
            int idx = (int)kind;
            return idx >= 0 && idx < s_kimariteNames.Length ? s_kimariteNames[idx] : "YORIKIRI";
        }

        /// Formats a deterministic finish call (e.g., "MATT BY OSHIDASHI!").
        public static string FormatFinishCall(string winnerName, in FinishTelemetry t)
        {
            string w = string.IsNullOrWhiteSpace(winnerName) ? "WINNER" : winnerName.Trim().ToUpperInvariant();
            KimariteKind kind = ClassifyKimarite(in t);
            return $"{w} BY {KimariteLabel(kind)}!";
        }

        /// Deterministic seeded variant picker that avoids immediate repetition.
        public string TryComposeCue(string category, string primaryName, string secondaryName, int seed, float nowSeconds)
        {
            if (nowSeconds - _lastCallTime < CooldownSeconds)
            {
                return string.Empty;
            }

            string[] bank;
            switch (category)
            {
                case "opening":
                    bank = s_openingTemplates;
                    break;
                case "rim":
                    bank = s_rimDangerTemplates;
                    break;
                case "comeback":
                    bank = s_comebackTemplates;
                    break;
                case "stamina":
                    bank = s_staminaTemplates;
                    break;
                default:
                    return string.Empty;
            }

            int idx = Math.Abs(seed) % bank.Length;
            if (idx == _lastVariantIndex && bank.Length > 1)
            {
                idx = (idx + 1) % bank.Length;
            }
            _lastVariantIndex = idx;
            _lastCallTime = nowSeconds;

            string p = string.IsNullOrWhiteSpace(primaryName) ? "FIGHTER" : primaryName.Trim().ToUpperInvariant();
            string s = string.IsNullOrWhiteSpace(secondaryName) ? "OPPONENT" : secondaryName.Trim().ToUpperInvariant();
            LastCall = category == "opening"
                ? string.Format(bank[idx], p, s)
                : string.Format(bank[idx], p);
            return LastCall;
        }
    }
}
