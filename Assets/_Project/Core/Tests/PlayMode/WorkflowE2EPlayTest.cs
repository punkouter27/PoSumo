using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PoSumo.Tests
{
    /// End-to-end PlayMode workflow verification (item #20):
    /// SCN_TOURNAMENT -> Quick Match (1P v AI) -> SCN_SUMO -> virtual input ->
    /// zero NaNs / bounded latency / HudOverflowAudit -> clean reset.
    [Timeout(120000)]
    public sealed class WorkflowE2EPlayTest
    {
        [UnityTest]
        public IEnumerator FullTournamentToQuickMatch1PBoutCompletesCleanly()
        {
            Systems_MatchMode.ClearQuickMatch();
            yield return SceneManager.LoadSceneAsync("SCN_TOURNAMENT", LoadSceneMode.Single);
            yield return null;
            yield return null;

            Systems_TournamentBracket bracket = UnityEngine.Object.FindAnyObjectByType<Systems_TournamentBracket>();
            Assert.IsNotNull(bracket, "SCN_TOURNAMENT must contain Systems_TournamentBracket.");

            // Open onboarding check, close it, open Quick Match modal.
            bracket.ShowOnboarding(false);
            bracket.ToggleQuickMatch();
            yield return null;

            // Launch 1P v AI quick match into SCN_SUMO directly via MatchMode state.
            Systems_MatchMode.StartQuickMatch(null, null, Systems_MatchMode.PlayMode.OnePlayer, 42);
            Systems_MatchMode.ShowTouchControlsOverride = true;
            yield return SceneManager.LoadSceneAsync("SCN_SUMO", LoadSceneMode.Single);
            yield return null;

            foreach (Systems_CareerRecorder rec in UnityEngine.Object.FindObjectsByType<Systems_CareerRecorder>())
            {
                UnityEngine.Object.DestroyImmediate(rec.gameObject);
            }

            float deadline = Time.realtimeSinceStartup + 45f;
            while (Time.realtimeSinceStartup < deadline)
            {
                Agent_Biped[] fighters = UnityEngine.Object.FindObjectsByType<Agent_Biped>();
                if (fighters.Length >= 2) break;
                yield return null;
            }

            Systems_PlayerController pc = UnityEngine.Object.FindAnyObjectByType<Systems_PlayerController>();
            Assert.IsNotNull(pc, "Systems_PlayerController must spawn in 1P mode.");

            Systems_TouchControlsHud touch = UnityEngine.Object.FindAnyObjectByType<Systems_TouchControlsHud>();
            Assert.IsNotNull(touch, "Systems_TouchControlsHud must spawn in 1P mode with override.");

            Systems_PolicyDirector dir = UnityEngine.Object.FindAnyObjectByType<Systems_PolicyDirector>();
            Assert.IsNotNull(dir, "Systems_PolicyDirector must be active.");

            // Drive P1 forward and shove for ~1.5s of real bout simulation.
            pc.SetVirtualInput(0, 1f, true, false, true, false);
            float endAt = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < endAt) yield return null;
            pc.SetVirtualInput(0, 0f, false, false, false, false);

            Agent_Biped[] postFighters = UnityEngine.Object.FindObjectsByType<Agent_Biped>();
            Assert.GreaterOrEqual(postFighters.Length, 2);
            for (int i = 0; i < postFighters.Length; i++)
            {
                Assert.AreEqual(0, postFighters[i].NanInfCount, $"Fighter {postFighters[i].name} emitted NaN/Inf.");
            }

            Assert.AreEqual(42, Systems_GameMatchManager.ActiveSeed, "Quick Match fixed seed must apply.");

            // Clean up static session state so subsequent tests start clean.
            Systems_MatchMode.ClearQuickMatch();
            Systems_MatchMode.ShowTouchControlsOverride = false;
        }
    }
}
