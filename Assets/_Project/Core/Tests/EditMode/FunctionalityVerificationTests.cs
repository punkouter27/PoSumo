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
        public void UiLayoutSettingsAndRules_Verification()
        {
            SettingsSheet_RestoresDisplayAndGameplayHooks();
            ResponsiveBreakpoints_SwitchBetweenLandscapeAndPortrait();
            SpacePauseGuard_DisablesSpacePauseWhenP1IsHumanControlled();
            HudButtons_AreNotKeyboardFocusableSoGameplayKeysNeverPause();
            FormatRulesSummary_MatchesLiveTuningAndGrammar();
            DemoMode_HoldsOnChampionScreenBeforeRestartingTournament();
        }

        [Test]
        public void SeedingInferenceAndAssetIntegrity_Verification()
        {
            MatchSeeding_ParsesUrlAndProducesDeterministicRoundSeeds();
            ComputeBoutSeed_IsDeterministicAndDistinctPerBracketSlot();
            InferenceBackend_LatencyPercentilesAndBudgetGuardWork();
            InferenceClock_ForwardsSamplesToInferenceBackendPercentiles();
            SweatDropletTexture_HasSoftTransparentCorners();
            WebGlSpriteMaskModule_IsPreservedByManifestAndLinkXml();
            SharedUnitQuadMesh_BuildsCleanFourVertexQuadWithoutPrimitiveCollider();
        }

        [Test]
        public void GameplayControlsStallAndTouchDown_Verification()
        {
            StallWatchdog_EscalatesFatigueOnlyPastThreshold();
            MatchModeAndPlayerController_RespectHumanFlagsStaminaAndLimp();
            PlayerPilotObjective_RewardsCommandMatchingBalanceBraceAndShove();
            TouchDownHold_IgnoresSingleFrameGrazeAndRequiresSustainedDown();
        }

        private void SettingsSheet_RestoresDisplayAndGameplayHooks()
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

        private void ResponsiveBreakpoints_SwitchBetweenLandscapeAndPortrait()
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

        private void MatchSeeding_ParsesUrlAndProducesDeterministicRoundSeeds()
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

        private void InferenceBackend_LatencyPercentilesAndBudgetGuardWork()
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

        private void StallWatchdog_EscalatesFatigueOnlyPastThreshold()
        {
            float normal = Systems_GameMatchManager.EvaluateStallFatigueMultiplier(3f, 0f, 0.35f);
            Assert.AreEqual(1f, normal, 1e-4f);

            float stalled = Systems_GameMatchManager.EvaluateStallFatigueMultiplier(20f, 12f, 0.35f);
            Assert.Greater(stalled, 1.5f);
            Assert.LessOrEqual(stalled, 2.4f);
        }

        private void MatchModeAndPlayerController_RespectHumanFlagsStaminaAndLimp()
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

            // 1P accepts both A/D and Left/Right; 2P isolates A/D (P1) and Left/Right (P2).
            Assert.AreEqual(1f, Systems_PlayerController.ResolveHorizontalKeys(0, Systems_MatchMode.PlayMode.OnePlayer, false, false, false, true), 1e-5f);
            Assert.AreEqual(-1f, Systems_PlayerController.ResolveHorizontalKeys(0, Systems_MatchMode.PlayMode.OnePlayer, false, false, true, false), 1e-5f);
            Assert.AreEqual(0f, Systems_PlayerController.ResolveHorizontalKeys(0, Systems_MatchMode.PlayMode.TwoPlayer, false, false, false, true), 1e-5f);
            Assert.AreEqual(-1f, Systems_PlayerController.ResolveHorizontalKeys(1, Systems_MatchMode.PlayMode.TwoPlayer, false, false, true, false), 1e-5f);

            // Soft speed taper prevents flinging when already moving at max gentle speed.
            var gentle = new Systems_PlayerController.ControlInput { MoveX = 1f };
            var atSpeed = Systems_PlayerController.ComputeControlForces(in gentle, 1, 1f, true, false, true, true, currentVelX: Systems_PlayerController.MAX_GENTLE_SPEED);
            Assert.AreEqual(0f, atSpeed.TorsoForce.x, 1e-4f);

            Systems_MatchMode.ClearQuickMatch();
        }

        private void PlayerPilotObjective_RewardsCommandMatchingBalanceBraceAndShove()
        {
            var pilot = new Reward_PlayerPilot();
            var walkCmd = new Reward_PlayerPilot.PilotCommand { MoveX = 1f };
            var braceCmd = new Reward_PlayerPilot.PilotCommand { Brace = true };
            var shoveCmd = new Reward_PlayerPilot.PilotCommand { Shove = true };

            Assert.AreEqual(Reward_PlayerPilot.GENTLE_WALK_SPEED, Reward_PlayerPilot.TargetFacingSpeed(in walkCmd, 1f), 1e-4f);
            Assert.AreEqual(-Reward_PlayerPilot.GENTLE_WALK_SPEED, Reward_PlayerPilot.TargetFacingSpeed(in walkCmd, -1f), 1e-4f);
            Assert.AreEqual(0f, Reward_PlayerPilot.TargetFacingSpeed(in braceCmd, 1f), 1e-4f);
            Assert.Less(Reward_PlayerPilot.TargetTorsoHeight(in braceCmd), Reward_PlayerPilot.TargetTorsoHeight(in walkCmd));

            var matched = new Reward_Context(
                1f, 0f, new Vector2(0f, 0.96f), new Vector2(1.1f, 0f), 0.96f,
                1f, 0.25f, 0f, 0f, 0f, 0f, false, false, 0f, 3f);
            var wrongDir = new Reward_Context(
                1f, 0f, new Vector2(0f, 0.96f), new Vector2(-1.1f, 0f), 0.96f,
                1f, 0.25f, 0f, 0f, 0f, 0f, false, false, 0f, 3f);
            Assert.Greater(
                pilot.EvaluatePure(in walkCmd, in matched, 0f, true, 0f, 0f, 0.002f),
                pilot.EvaluatePure(in walkCmd, in wrongDir, 0f, true, 0f, 0f, 0f));

            var standing = new Reward_Context(
                1f, 0f, new Vector2(0f, 0.96f), Vector2.zero, 0.96f,
                1f, 0.25f, 0f, 0f, 0f, 0f, false, false, 0f, 3f);
            Assert.Greater(
                pilot.EvaluatePure(in shoveCmd, in standing, 0f, true, 0f, 2.0f, 0f),
                pilot.EvaluatePure(in shoveCmd, in standing, 0f, true, 0f, 0f, 0f));
        }

        private void SpacePauseGuard_DisablesSpacePauseWhenP1IsHumanControlled()
        {
            Assert.IsTrue(Systems_GameMatchManager.ShouldSpaceTogglePause(isMatchOver: false, p1HumanControlled: false));
            Assert.IsFalse(Systems_GameMatchManager.ShouldSpaceTogglePause(isMatchOver: false, p1HumanControlled: true));
            Assert.IsFalse(Systems_GameMatchManager.ShouldSpaceTogglePause(isMatchOver: true, p1HumanControlled: false));
        }

        private void HudButtons_AreNotKeyboardFocusableSoGameplayKeysNeverPause()
        {
            Assert.IsFalse(Systems_UiKit.MenuButton(() => { }).focusable);
            Assert.IsFalse(Systems_UiKit.PauseButton(() => { }).focusable);
            Assert.IsFalse(Systems_UiKit.PrimaryButton("FIGHT", () => { }).focusable);
            Assert.IsFalse(Systems_UiKit.ChipButton("2P", () => { }, 48).focusable);
        }

        private void FormatRulesSummary_MatchesLiveTuningAndGrammar()
        {
            var tuning = ScriptableObject.CreateInstance<Systems_GameTuning>();
            try
            {
                tuning.touchDownLoses = true;
                tuning.shrinkStartSeconds = 0f;
                tuning.stalemateFatigueBoost = 0.35f;
                string single = Systems_GameMatchManager.FormatRulesSummary(tuning, 1);
                StringAssert.Contains("soles touch the clay", single);
                StringAssert.Contains("Single-round bout", single);
                StringAssert.DoesNotContain("1 rounds", single);
                StringAssert.DoesNotContain("mat closes in", single);

                tuning.shrinkStartSeconds = 8f;
                string multi = Systems_GameMatchManager.FormatRulesSummary(tuning, 3);
                StringAssert.Contains("mat closes in", multi);
                StringAssert.Contains("First to 3 rounds", multi);
            }
            finally
            {
                Object.DestroyImmediate(tuning);
            }
        }

        private void ComputeBoutSeed_IsDeterministicAndDistinctPerBracketSlot()
        {
            int b0a = Systems_GameMatchManager.ComputeBoutSeed(42, 0);
            int b0b = Systems_GameMatchManager.ComputeBoutSeed(42, 0);
            int b1 = Systems_GameMatchManager.ComputeBoutSeed(42, 1);
            Assert.AreEqual(b0a, b0b);
            Assert.AreNotEqual(b0a, b1);
            Assert.Greater(b0a, 0);
        }

        private void InferenceClock_ForwardsSamplesToInferenceBackendPercentiles()
        {
            Systems_InferenceClock.ResetWindow();
            Systems_InferenceClock.Add(1.25f);
            Systems_InferenceClock.Add(2.50f);
            Systems_InferenceBackend.RecomputeLatencyPercentiles();
            Assert.GreaterOrEqual(Systems_InferenceBackend.LatencyMaxMs, 2.50f);
            Assert.Greater(Systems_InferenceBackend.LatencyP50Ms, 0f);
            Systems_InferenceClock.ResetWindow();
        }

        private void SweatDropletTexture_HasSoftTransparentCorners()
        {
            Texture2D tex = Systems_BodySurface.SweatDropletTexture();
            Assert.IsNotNull(tex);
            Assert.Less(tex.GetPixel(0, 0).a, 0.05f, "Sweat sprite corners must be transparent (no pale squares).");
            Assert.Greater(tex.GetPixel(tex.width / 2, tex.height / 2).a, 0.8f);
        }

        private void WebGlSpriteMaskModule_IsPreservedByManifestAndLinkXml()
        {
            string projectRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, ".."));
            string manifestPath = System.IO.Path.Combine(projectRoot, "Packages", "manifest.json");
            string linkXmlPath = System.IO.Path.Combine(Application.dataPath, "_Project", "link.xml");

            string manifest = System.IO.File.ReadAllText(manifestPath);
            Assert.IsTrue(
                manifest.Contains("\"com.unity.modules.tilemap\""),
                "Unity 6's native SpriteMask module depends on Tilemap; removing com.unity.modules.tilemap strips SpriteMask in WebGL and breaks fighter construction.");

            Assert.IsTrue(System.IO.File.Exists(linkXmlPath), "Assets/_Project/link.xml must exist to preserve runtime-only Unity modules.");
            string linkXml = System.IO.File.ReadAllText(linkXmlPath);
            Assert.IsTrue(
                linkXml.Contains("UnityEngine.SpriteMaskModule"),
                "Assets/_Project/link.xml must preserve UnityEngine.SpriteMaskModule.");
        }

        private void TouchDownHold_IgnoresSingleFrameGrazeAndRequiresSustainedDown()
        {
            float hold = 0f;
            Assert.IsFalse(Systems_GameMatchManager.AdvanceDownHold(true, false, 0.5f, ref hold));
            Assert.AreEqual(0f, hold, 1e-5f);

            // Brief 20 ms graze during clash must not instantly end the bout.
            Assert.IsFalse(Systems_GameMatchManager.AdvanceDownHold(true, true, 0.02f, ref hold));
            // Standing back up resets the hold timer.
            Assert.IsFalse(Systems_GameMatchManager.AdvanceDownHold(false, true, 0.02f, ref hold));
            Assert.AreEqual(0f, hold, 1e-5f);

            // Continuous grounded contact >= DOWN_CONFIRM_SECONDS confirms knockdown loss.
            bool lost = false;
            for (int step = 0; step < 15; step++)
            {
                lost = Systems_GameMatchManager.AdvanceDownHold(true, true, 0.02f, ref hold);
                if (lost) break;
            }
            Assert.IsTrue(lost);
        }

        private void SharedUnitQuadMesh_BuildsCleanFourVertexQuadWithoutPrimitiveCollider()
        {
            Mesh m = Systems_ProceduralVenue.SharedUnitQuadMesh();
            Assert.IsNotNull(m);
            Assert.AreEqual(4, m.vertexCount);
            Assert.AreEqual(6, m.triangles.Length);
            Assert.AreEqual(4, m.uv.Length);
        }

        private void DemoMode_HoldsOnChampionScreenBeforeRestartingTournament()
        {
            Assert.AreEqual(0f, Systems_DemoMode.InitialBracketHoldSeconds(false), 1e-5f);
            Assert.GreaterOrEqual(
                Systems_DemoMode.InitialBracketHoldSeconds(true),
                8f,
                "Finished tournament Champion screen must stay visible before Demo Mode starts a new tournament.");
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
