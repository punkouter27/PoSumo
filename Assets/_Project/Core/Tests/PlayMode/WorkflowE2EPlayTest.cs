using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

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

            // Verify Quick Match no longer exposes the AI v AI button (only 1P v AI and 2P VERSUS).
            var uiDoc = Object.FindAnyObjectByType<UnityEngine.UIElements.UIDocument>();
            Assert.IsNotNull(uiDoc);
            Assert.IsNull(uiDoc.rootVisualElement.Q("QuickModeBtn_0"), "AI v AI option must be removed from Quick Match.");
            Assert.IsNotNull(uiDoc.rootVisualElement.Q("QuickModeBtn_1"), "1P v AI button must be present in Quick Match.");
            Assert.IsNotNull(uiDoc.rootVisualElement.Q("QuickModeBtn_2"), "2P VERSUS button must be present in Quick Match.");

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

            // 1. Focus on balancing cleanly at match start with zero player input (20 fixed ticks = 0.40s).
            float startX = bodyA.Torso.position.x;
            for (int i = 0; i < 20; i++) yield return new WaitForFixedUpdate();

            float upIdle = bodyA.Chest.transform.up.y;
            Assert.Greater(upIdle, 0.75f, "P1 should stay upright & balanced at match start with no input.");
            Assert.Less(Mathf.Abs(bodyA.Torso.position.x - startX), 0.75f, "P1 should stay calmly near start while balancing.");

            // 2. Gently step left (backward away from charging AI) for 40 fixed ticks (0.80s).
            float beforeLeftX = bodyA.Torso.position.x;
            pc.SetVirtualInput(0, -1f, false, false, false, false);
            for (int i = 0; i < 40; i++) yield return new WaitForFixedUpdate();
            float afterLeftX = bodyA.Torso.position.x;
            Assert.Less(afterLeftX - beforeLeftX, -0.15f, "Left input must move P1 gently backward (-X).");
            Assert.Greater(bodyA.Chest.transform.up.y, 0.65f, "P1 must stay balanced while moving left.");

            // 3. Step right + drive forward back into the bout for 45 fixed ticks (0.90s).
            pc.SetVirtualInput(0, 1f, true, false, false, false);
            for (int i = 0; i < 45; i++) yield return new WaitForFixedUpdate();
            float afterRightX = bodyA.Torso.position.x;
            pc.SetVirtualInput(0, 0f, false, false, false, false);

            Debug.Log($"[1P_TEST] balanceDrift={beforeLeftX - startX:F3}m, upIdle={upIdle:F2}, dLeft={afterLeftX - beforeLeftX:F3}m, dRight={afterRightX - afterLeftX:F3}m, upEnd={bodyA.Chest.transform.up.y:F2}");
            Assert.Greater(afterRightX - afterLeftX, 0.12f, "Right input must move P1 gently forward (+X).");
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
            var reg = Resources.Load<Systems_FighterRegistry>(Systems_FighterRegistry.RESOURCE_PATH);
            var matt = reg != null ? reg.Find("Matt") : null;
            var grandma = reg != null ? reg.Find("Grandma") : null;
            Systems_MatchMode.StartQuickMatch(matt, grandma, Systems_MatchMode.PlayMode.TwoPlayer, 77);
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
            float minHipA = 10f;
            float minHipB = 10f;
            int framesTotal = 0;
            int groundedFramesA = 0;
            int groundedFramesB = 0;
            bool everFellA = false;
            bool everFellB = false;

            IEnumerator RunStep(float moveA, float moveB, float durationSeconds)
            {
                pc.SetVirtualInput(0, moveA, false, false, false, false);
                pc.SetVirtualInput(1, moveB, false, false, false, false);
                int ticks = Mathf.Max(1, Mathf.RoundToInt(durationSeconds / Time.fixedDeltaTime));
                for (int t = 0; t < ticks; t++)
                {
                    yield return new WaitForFixedUpdate();
                    float upA = bodyA.Chest != null ? bodyA.Chest.transform.up.y : 1f;
                    float upB = bodyB.Chest != null ? bodyB.Chest.transform.up.y : 1f;
                    float hipA = bodyA.Torso.position.y - mgr.wrestlerA.arenaGroundY;
                    float hipB = bodyB.Torso.position.y - mgr.wrestlerB.arenaGroundY;
                    minUpA = Mathf.Min(minUpA, upA);
                    minUpB = Mathf.Min(minUpB, upB);
                    minHipA = Mathf.Min(minHipA, hipA);
                    minHipB = Mathf.Min(minHipB, hipB);
                    framesTotal++;
                    if (bodyA.FootDownNear || bodyA.FootDownFar) groundedFramesA++;
                    if (bodyB.FootDownNear || bodyB.FootDownFar) groundedFramesB++;
                    // Real fall = torso collapsing low (<0.55m), tipping (<0.55 upright), or ringing out.
                    if (hipA < 0.55f || upA < 0.55f || mgr.wrestlerA.OnFloor) everFellA = true;
                    if (hipB < 0.55f || upB < 0.55f || mgr.wrestlerB.OnFloor) everFellB = true;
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
            Assert.Less(Mathf.Abs(driftA), 0.35f, "2P P1 must not charge forward without input.");
            Assert.Less(Mathf.Abs(driftB), 0.35f, "2P P2 must not charge forward without input.");

            // 2. Multi-cycle back-and-forth movement for both players (3 full reversals + settle).
            var legs = new (string label, float moveA, float moveB, float secs)[]
            {
                ("C1_Out",  -1f, +1f, 0.80f),
                ("C1_In",   +1f, -1f, 0.80f),
                ("C2_Out",  -1f, +1f, 0.80f),
                ("C2_In",   +1f, -1f, 0.80f),
                ("C3_Left", -1f, -1f, 0.80f),
                ("C3_Right",+1f, +1f, 0.80f),
            };

            foreach (var leg in legs)
            {
                float xA0 = bodyA.Torso.position.x;
                float xB0 = bodyB.Torso.position.x;
                yield return RunStep(leg.moveA, leg.moveB, leg.secs);
                float dA = bodyA.Torso.position.x - xA0;
                float dB = bodyB.Torso.position.x - xB0;
                Debug.Log($"[2P_{leg.label}] P1 dX={dA:F3}m up={bodyA.Chest.transform.up.y:F2} | P2 dX={dB:F3}m up={bodyB.Chest.transform.up.y:F2}");

                if (leg.moveA > 0f) Assert.Greater(dA, 0.14f, $"2P P1 must move right on {leg.label}.");
                else Assert.Less(dA, -0.14f, $"2P P1 must move left on {leg.label}.");

                if (leg.moveB > 0f) Assert.Greater(dB, 0.14f, $"2P P2 must move right on {leg.label}.");
                else Assert.Less(dB, -0.14f, $"2P P2 must move left on {leg.label}.");
            }

            // 3. Release inputs and verify both settle upright without falling or hovering.
            yield return RunStep(0f, 0f, 0.8f);
            float groundShareA = framesTotal > 0 ? (float)groundedFramesA / framesTotal : 0f;
            float groundShareB = framesTotal > 0 ? (float)groundedFramesB / framesTotal : 0f;
            Debug.Log($"[2P_FINAL] live={mgr.ScoringLive} minUpA={minUpA:F2} minHipA={minHipA:F2} groundA={groundShareA:P0} | minUpB={minUpB:F2} minHipB={minHipB:F2} groundB={groundShareB:P0}");

            Assert.IsTrue(mgr.ScoringLive, "2P bout must stay live across all back-and-forth cycles (no falls or ring-outs).");
            Assert.IsFalse(everFellA, "2P P1 must never fall during back-and-forth movement.");
            Assert.IsFalse(everFellB, "2P P2 must never fall during back-and-forth movement.");
            Assert.Greater(groundShareA, 0.80f, "2P P1 feet must stay grounded on the clay (no mid-air hovering).");
            Assert.Greater(groundShareB, 0.80f, "2P P2 feet must stay grounded on the clay (no mid-air hovering).");
            Assert.Greater(minUpA, 0.75f, "2P P1 must remain steadily upright across every reversal.");
            Assert.Greater(minUpB, 0.75f, "2P P2 must remain steadily upright across every reversal.");

            // 4. Verify all remaining 2P controls for BOTH P1 & P2: Brace, Drive, Shove, Throw.
            pc.SetVirtualInput(0, 0f, false, true, false, false);
            pc.SetVirtualInput(1, 0f, false, true, false, false);
            for (int t = 0; t < 20; t++) yield return new WaitForFixedUpdate();
            Assert.Greater(bodyA.Chest.transform.up.y, 0.70f, "2P P1 Brace must remain balanced.");
            Assert.Greater(bodyB.Chest.transform.up.y, 0.70f, "2P P2 Brace must remain balanced.");

            float driveStartA = bodyA.Torso.position.x;
            float driveStartB = bodyB.Torso.position.x;
            pc.SetVirtualInput(0, 0f, true, false, false, false);
            pc.SetVirtualInput(1, 0f, true, false, false, false);
            for (int t = 0; t < 25; t++) yield return new WaitForFixedUpdate();
            Assert.Greater(bodyA.Torso.position.x - driveStartA, 0.12f, "2P P1 Drive (W) must surge forward (+X).");
            Assert.Less(bodyB.Torso.position.x - driveStartB, -0.12f, "2P P2 Drive (Up) must surge forward (-X).");

            pc.SetVirtualInput(0, 0f, false, false, true, true);
            pc.SetVirtualInput(1, 0f, false, false, true, true);
            for (int t = 0; t < 5; t++) yield return new WaitForFixedUpdate();
            pc.SetVirtualInput(0, 0f, false, false, false, false);
            pc.SetVirtualInput(1, 0f, false, false, false, false);
            Debug.Log($"[2P_ACTIONS] Shoves A={pc.ShoveCountA} B={pc.ShoveCountB} | Throws A={pc.ThrowCountA} B={pc.ThrowCountB}");
            Assert.GreaterOrEqual(pc.ShoveCountA, 1, "2P P1 Shove (Space) must trigger.");
            Assert.GreaterOrEqual(pc.ShoveCountB, 1, "2P P2 Shove (Enter/RCtrl) must trigger.");
            Assert.GreaterOrEqual(pc.ThrowCountA, 1, "2P P1 Throw (E) must trigger.");
            Assert.GreaterOrEqual(pc.ThrowCountB, 1, "2P P2 Throw (RShift) must trigger.");

            Assert.AreEqual(0, mgr.wrestlerA.NanInfCount);
            Assert.AreEqual(0, mgr.wrestlerB.NanInfCount);

            Systems_MatchMode.ClearQuickMatch();
        }
    }
}
