using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PoSumo.Tests
{
    /// End-to-end PlayMode verification for 1P and 2P human controls:
    ///   - Fighters focus purely on balancing at match start (no self-diving / tipping)
    ///   - Left / Right directional input gently moves fighters forward & back while upright
    ///   - Zero NaN/Inf across active fighters and clean session reset
    [Timeout(180000)]
    public sealed class WorkflowE2EPlayTest
    {
        private static void DropCareerRecorders()
        {
            foreach (Systems_CareerRecorder rec in Object.FindObjectsByType<Systems_CareerRecorder>())
            {
                Object.DestroyImmediate(rec.gameObject);
            }
        }

        private static IEnumerator WaitForScoringLive(float timeoutSeconds)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                Systems_GameMatchManager mgr = Object.FindAnyObjectByType<Systems_GameMatchManager>();
                if (mgr != null && mgr.ScoringLive && mgr.wrestlerA != null && mgr.wrestlerB != null)
                {
                    yield break;
                }
                yield return null;
            }
            Assert.Fail("Arena did not reach ScoringLive within timeout.");
        }

        [UnityTest]
        public IEnumerator OnePlayerMode_BalancesAtStartAndMovesGentlyLeftAndRight()
        {
            Systems_MatchMode.ClearQuickMatch();
            yield return SceneManager.LoadSceneAsync("SCN_TOURNAMENT", LoadSceneMode.Single);
            yield return null;

            Systems_TournamentBracket bracket = Object.FindAnyObjectByType<Systems_TournamentBracket>();
            Assert.IsNotNull(bracket, "SCN_TOURNAMENT must contain Systems_TournamentBracket.");
            bracket.ShowOnboarding(false);
            bracket.ToggleQuickMatch();
            yield return null;

            Systems_MatchMode.StartQuickMatch(null, null, Systems_MatchMode.PlayMode.OnePlayer, 42);
            Systems_MatchMode.ShowTouchControlsOverride = true;
            yield return SceneManager.LoadSceneAsync("SCN_SUMO", LoadSceneMode.Single);
            yield return null;
            DropCareerRecorders();

            yield return WaitForScoringLive(20f);

            Systems_GameMatchManager mgr = Object.FindAnyObjectByType<Systems_GameMatchManager>();
            Systems_PlayerController pc = Object.FindAnyObjectByType<Systems_PlayerController>();
            Assert.IsNotNull(pc, "Systems_PlayerController must spawn in 1P mode.");
            Assert.IsNotNull(Object.FindAnyObjectByType<Systems_TouchControlsHud>(), "1P touch pad must spawn with override.");

            Agent_BipedBody bodyA = mgr.wrestlerA.GetComponent<Agent_BipedBody>();
            Assert.IsNotNull(bodyA);

            // 1. Focus on balancing for ~1.0s with zero player input.
            float startX = bodyA.Torso.position.x;
            float settleEnd = Time.realtimeSinceStartup + 1.0f;
            while (Time.realtimeSinceStartup < settleEnd) yield return null;

            Assert.Greater(bodyA.Chest.transform.up.y, 0.70f, "P1 should stay upright & balanced at match start with no input.");
            Assert.Less(Mathf.Abs(bodyA.Torso.position.x - startX), 0.75f, "P1 should stay calmly near start while balancing.");

            // 2. Gently move right (forward) for ~0.8s.
            float beforeRightX = bodyA.Torso.position.x;
            pc.SetVirtualInput(0, 1f, false, false, false, false);
            float rightEnd = Time.realtimeSinceStartup + 0.8f;
            while (Time.realtimeSinceStartup < rightEnd) yield return null;
            float afterRightX = bodyA.Torso.position.x;
            Assert.Greater(afterRightX - beforeRightX, 0.15f, "Right input must move P1 gently forward (+X).");
            Assert.Greater(bodyA.Chest.transform.up.y, 0.60f, "P1 must stay balanced while moving right.");

            // 3. Gently move left (backward) for ~0.9s.
            pc.SetVirtualInput(0, -1f, false, false, false, false);
            float leftEnd = Time.realtimeSinceStartup + 0.9f;
            while (Time.realtimeSinceStartup < leftEnd) yield return null;
            float afterLeftX = bodyA.Torso.position.x;
            pc.SetVirtualInput(0, 0f, false, false, false, false);

            Debug.Log($"[1P_TEST] balanceDrift={beforeRightX - startX:F3}m, upIdle={bodyA.Chest.transform.up.y:F2}, dRight={afterRightX - beforeRightX:F3}m, dLeft={afterLeftX - afterRightX:F3}m");
            Assert.Less(afterLeftX - afterRightX, -0.10f, "Left input must move P1 gently backward (-X).");
            Assert.AreEqual(0, mgr.wrestlerA.NanInfCount);
            Assert.AreEqual(0, mgr.wrestlerB.NanInfCount);
            Assert.AreEqual(42, Systems_GameMatchManager.ActiveSeed);

            Systems_MatchMode.ClearQuickMatch();
            Systems_MatchMode.ShowTouchControlsOverride = false;
        }

        [UnityTest]
        public IEnumerator TwoPlayerMode_BothBalanceCalmlyAtStartAndMoveGentlyLeftAndRight()
        {
            Systems_MatchMode.ClearQuickMatch();
            Systems_MatchMode.StartQuickMatch(null, null, Systems_MatchMode.PlayMode.TwoPlayer, 77);
            yield return SceneManager.LoadSceneAsync("SCN_SUMO", LoadSceneMode.Single);
            yield return null;
            DropCareerRecorders();

            yield return WaitForScoringLive(20f);

            Systems_GameMatchManager mgr = Object.FindAnyObjectByType<Systems_GameMatchManager>();
            Systems_PlayerController pc = Object.FindAnyObjectByType<Systems_PlayerController>();
            Assert.IsNotNull(pc, "Systems_PlayerController must spawn in 2P mode.");

            Agent_BipedBody bodyA = mgr.wrestlerA.GetComponent<Agent_BipedBody>();
            Agent_BipedBody bodyB = mgr.wrestlerB.GetComponent<Agent_BipedBody>();
            float startXA = bodyA.Torso.position.x;
            float startXB = bodyB.Torso.position.x;

            float minUpA = 1f;
            float minUpB = 1f;
            bool everDownA = false;
            bool everDownB = false;

            IEnumerator RunStep(float moveA, float moveB, float durationSeconds)
            {
                pc.SetVirtualInput(0, moveA, false, false, false, false);
                pc.SetVirtualInput(1, moveB, false, false, false, false);
                float endAt = Time.realtimeSinceStartup + durationSeconds;
                while (Time.realtimeSinceStartup < endAt)
                {
                    if (bodyA.Chest != null) minUpA = Mathf.Min(minUpA, bodyA.Chest.transform.up.y);
                    if (bodyB.Chest != null) minUpB = Mathf.Min(minUpB, bodyB.Chest.transform.up.y);
                    if (mgr.wrestlerA.IsDown) everDownA = true;
                    if (mgr.wrestlerB.IsDown) everDownB = true;
                    yield return null;
                }
            }

            // 1. Both human fighters hold balanced upright stance for 1.2s with zero input.
            yield return RunStep(0f, 0f, 1.2f);
            float driftA = bodyA.Torso.position.x - startXA;
            float driftB = bodyB.Torso.position.x - startXB;
            Debug.Log($"[2P_IDLE] driftA={driftA:F3}m minUpA={minUpA:F2} | driftB={driftB:F3}m minUpB={minUpB:F2}");
            Assert.IsTrue(mgr.ScoringLive, "2P bout must stay live while both fighters balance calmly.");
            Assert.Greater(minUpA, 0.80f, "2P P1 must remain upright and balanced with no input.");
            Assert.Greater(minUpB, 0.80f, "2P P2 must remain upright and balanced with no input.");
            Assert.Less(Mathf.Abs(driftA), 0.30f, "2P P1 must not charge forward without input.");
            Assert.Less(Mathf.Abs(driftB), 0.30f, "2P P2 must not charge forward without input.");

            // 2. Multi-cycle back-and-forth movement for both players (3 full reversals + settle).
            var legs = new (string label, float moveA, float moveB, float secs)[]
            {
                ("C1_Out",  -1f, +1f, 0.75f),
                ("C1_In",   +1f, -1f, 0.75f),
                ("C2_Out",  -1f, +1f, 0.75f),
                ("C2_In",   +1f, -1f, 0.75f),
                ("C3_Left", -1f, -1f, 0.65f),
                ("C3_Right",+1f, +1f, 0.65f),
            };

            foreach (var leg in legs)
            {
                float xA0 = bodyA.Torso.position.x;
                float xB0 = bodyB.Torso.position.x;
                yield return RunStep(leg.moveA, leg.moveB, leg.secs);
                float dA = bodyA.Torso.position.x - xA0;
                float dB = bodyB.Torso.position.x - xB0;
                Debug.Log($"[2P_{leg.label}] P1 dX={dA:F3}m up={bodyA.Chest.transform.up.y:F2} | P2 dX={dB:F3}m up={bodyB.Chest.transform.up.y:F2}");

                if (leg.moveA > 0f) Assert.Greater(dA, 0.18f, $"2P P1 must move right on {leg.label}.");
                else Assert.Less(dA, -0.18f, $"2P P1 must move left on {leg.label}.");

                if (leg.moveB > 0f) Assert.Greater(dB, 0.18f, $"2P P2 must move right on {leg.label}.");
                else Assert.Less(dB, -0.18f, $"2P P2 must move left on {leg.label}.");
            }

            // 3. Release inputs and verify both settle upright without falling.
            yield return RunStep(0f, 0f, 0.8f);
            Debug.Log($"[2P_FINAL] live={mgr.ScoringLive} minUpA={minUpA:F2} minUpB={minUpB:F2} downA={everDownA} downB={everDownB}");

            Assert.IsTrue(mgr.ScoringLive, "2P bout must stay live across all back-and-forth cycles (no falls or ring-outs).");
            Assert.IsFalse(everDownA, "2P P1 must never fall during back-and-forth movement.");
            Assert.IsFalse(everDownB, "2P P2 must never fall during back-and-forth movement.");
            Assert.Greater(minUpA, 0.75f, "2P P1 must remain steadily upright across every reversal.");
            Assert.Greater(minUpB, 0.75f, "2P P2 must remain steadily upright across every reversal.");
            Assert.AreEqual(0, mgr.wrestlerA.NanInfCount);
            Assert.AreEqual(0, mgr.wrestlerB.NanInfCount);

            Systems_MatchMode.ClearQuickMatch();
        }
    }
}
