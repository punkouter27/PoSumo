using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo.Tests.EditMode
{
    /// Targeted EditMode verification covering the 20 functionality, responsive,
    /// AI stability, seeding, and 1P/2P playability upgrades.
    public sealed class FunctionalityVerificationTests
    {
        [Test]
        public void SettingsSheet_RestoresDisplayAndGameplayHooks()
        {
            var sheet = new Systems_SettingsSheet("SETTINGS", "Test rules");
            bool toggleState = false;
            int actionCount = 0;

            sheet.AddDisplayToggle("TEST DISPLAY TOGGLE", () => toggleState, () => toggleState = !toggleState);
            sheet.AddDisplayAction("TEST DISPLAY ACTION", "OPEN", () => actionCount++);
            sheet.AddGameplayToggle("TEST GAMEPLAY TOGGLE", () => toggleState, () => toggleState = !toggleState);
            sheet.AddGameplayAction("TEST HELP", "SHOW", () => actionCount++);

            int buttonCount = CountButtons(sheet.Card);
            Assert.GreaterOrEqual(buttonCount, 7, "Restored Settings hooks must actually populate controls.");
        }

        [Test]
        public void ResponsiveBreakpoints_SwitchBetweenLandscapeAndPortrait()
        {
            var land = Systems_ResponsiveHudPolish.ResolveBreakpoint(1440f, 900f);
            Assert.AreEqual(Systems_ResponsiveHudPolish.LayoutMode.Landscape, land.Mode);
            Assert.AreEqual(4, land.RosterColumns);
            Assert.AreEqual(960f, land.MaxContentWidthPx);

            var port = Systems_ResponsiveHudPolish.ResolveBreakpoint(390f, 844f);
            Assert.AreEqual(Systems_ResponsiveHudPolish.LayoutMode.Portrait, port.Mode);
            Assert.AreEqual(2, port.RosterColumns);
            Assert.AreEqual(440f, port.MaxContentWidthPx);
        }

        [Test]
        public void MatchSeeding_ParsesUrlAndProducesDeterministicRoundSeeds()
        {
            Assert.IsTrue(Systems_GameMatchManager.ParseSeedFromUrl("https://example.com/?seed=1337", out int s1));
            Assert.AreEqual(1337, s1);
            Assert.IsTrue(Systems_GameMatchManager.ParseSeedFromUrl("https://example.com/?foo=bar&seed=99#top", out int s2));
            Assert.AreEqual(99, s2);
            Assert.IsFalse(Systems_GameMatchManager.ParseSeedFromUrl("https://example.com/", out _));

            int r1a = Systems_GameMatchManager.ComputeRoundSeed(42, 1);
            int r1b = Systems_GameMatchManager.ComputeRoundSeed(42, 1);
            int r2 = Systems_GameMatchManager.ComputeRoundSeed(42, 2);
            Assert.AreEqual(r1a, r1b, "Same match seed + round must be deterministic.");
            Assert.AreNotEqual(r1a, r2, "Different rounds must derive distinct sub-seeds.");
        }

        [Test]
        public void InferenceBackend_LatencyPercentilesAndBudgetGuardWork()
        {
            for (int i = 1; i <= 20; i++)
            {
                Systems_InferenceBackend.RecordDecisionLatencyMs(i * 0.1f);
            }
            Systems_InferenceBackend.RecomputeLatencyPercentiles();
            Assert.Greater(Systems_InferenceBackend.LatencyP50Ms, 0.5f);
            Assert.GreaterOrEqual(Systems_InferenceBackend.LatencyP95Ms, Systems_InferenceBackend.LatencyP50Ms);
            Assert.GreaterOrEqual(Systems_InferenceBackend.LatencyMaxMs, Systems_InferenceBackend.LatencyP95Ms);

            // Desktop must never auto-degrade via WebGL guard.
            bool degradedDesktop = Systems_InferenceBackend.EvaluateFrameBudgetGuard(40f, isWebGl: false);
            Assert.IsFalse(degradedDesktop);
        }

        [Test]
        public void StallWatchdog_EscalatesFatigueOnlyPastThreshold()
        {
            float normal = Systems_GameMatchManager.EvaluateStallFatigueMultiplier(3f, 0f, 0.35f);
            Assert.AreEqual(1f, normal, 1e-4f);

            float stalled = Systems_GameMatchManager.EvaluateStallFatigueMultiplier(20f, 12f, 0.35f);
            Assert.Greater(stalled, 1.5f);
            Assert.LessOrEqual(stalled, 2.4f);
        }

        [Test]
        public void MatchModeAndPlayerController_RespectHumanFlagsStaminaAndLimp()
        {
            Systems_MatchMode.ClearQuickMatch();
            Assert.AreEqual(Systems_MatchMode.PlayMode.AiVsAi, Systems_MatchMode.ActiveMode);
            Assert.IsFalse(Systems_MatchMode.IsHumanControlled(0));

            Systems_MatchMode.StartQuickMatch(null, null, Systems_MatchMode.PlayMode.TwoPlayer, 42);
            Assert.IsTrue(Systems_MatchMode.QuickMatchActive);
            Assert.IsTrue(Systems_MatchMode.IsHumanControlled(0));
            Assert.IsTrue(Systems_MatchMode.IsHumanControlled(1));
            Assert.AreEqual(42, Systems_MatchMode.QuickSeedOverride);

            var inp = new Systems_PlayerController.ControlInput
            {
                MoveX = 1f,
                Drive = true,
                Shove = true,
                Throw = true,
            };

            var live = Systems_PlayerController.ComputeControlForces(in inp, 1, 1f, true, false, true, true);
            Assert.Greater(live.TorsoForce.x, 0f);
            Assert.IsTrue(live.TriggeredShove);
            Assert.IsTrue(live.TriggeredThrow);
            Assert.Greater(live.StaminaCost, 0f);

            var limp = Systems_PlayerController.ComputeControlForces(in inp, 1, 1f, true, true, true, true);
            Assert.AreEqual(Vector2.zero, limp.TorsoForce);
            Assert.IsFalse(limp.TriggeredShove);

            var tired = Systems_PlayerController.ComputeControlForces(in inp, 1, 0.02f, true, false, true, true);
            Assert.IsFalse(tired.TriggeredShove);
            Assert.IsFalse(tired.TriggeredThrow);

            Systems_MatchMode.ClearQuickMatch();
        }

        [Test]
        public void SweatDropletTexture_HasSoftTransparentCorners()
        {
            Texture2D tex = Systems_BodySurface.SweatDropletTexture();
            Assert.IsNotNull(tex);
            Assert.Less(tex.GetPixel(0, 0).a, 0.05f, "Sweat sprite corners must be transparent (no pale squares).");
            Assert.Greater(tex.GetPixel(tex.width / 2, tex.height / 2).a, 0.8f);
        }

        private static int CountButtons(VisualElement el)
        {
            if (el == null) return 0;
            int count = el is Button ? 1 : 0;
            for (int i = 0; i < el.childCount; i++) count += CountButtons(el[i]);
            return count;
        }
    }
}
