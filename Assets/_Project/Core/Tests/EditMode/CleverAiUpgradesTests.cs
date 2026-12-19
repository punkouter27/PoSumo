using NUnit.Framework;
using UnityEngine;

namespace PoSumo.Tests.EditMode
{
    public sealed class CleverAiUpgradesTests
    {
        [Test]
        public void OptInObservationAndActionCounts_PreserveShippedDefaultsAndExpandCleanly()
        {
            var go = new GameObject("TestFighter");
            try
            {
                go.AddComponent<Agent_BipedBody>();
                var agent = go.AddComponent<Agent_Biped>();

                // Shipped default: 43 base + 0 opt-in flags, 14 actions.
                Assert.AreEqual(43, agent.ResolvedObservationCount);
                Assert.AreEqual(14, agent.ResolvedActionCount);

                // Shipped 53-obs and 55-obs presets.
                agent.contactObservations = true;
                agent.staminaObservation = true;
                agent.extendedObservations = true;
                agent.intentObservations = true;
                Assert.AreEqual(53, agent.ResolvedObservationCount);

                agent.balanceObservations = true;
                Assert.AreEqual(55, agent.ResolvedObservationCount);

                // Full next-gen vector: 55 + 2 grip + 9 limbs + 3 meta + 2 oppBalance + 4 tendency = 75 obs.
                agent.beltGripObservations = true;
                agent.opponentLimbObservations = true;
                agent.opponentMetaObservations = true;
                agent.opponentBalanceObservations = true;
                agent.tendencyObservations = true;
                Assert.AreEqual(75, agent.ResolvedObservationCount);

                // Full next-gen actions: 14 + 2 grip + 1 variable lunge lift = 17 actions.
                agent.beltGripActions = true;
                agent.variableLunge = true;
                Assert.AreEqual(17, agent.ResolvedActionCount);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ReversalRimReversalAndLeverageFactors_ScoreCleverSituationsAndStayZeroWhenOff()
        {
            var ctx = new Reward_Context(
                facingSign: 1f,
                arenaGroundY: 0f,
                torsoPosition: new Vector2(-1.6f, 0.70f),
                torsoVelocity: new Vector2(0.1f, 0f),
                lastTorsoY: 0.70f,
                upright: 0.95f,
                kneeBend: 0.8f,
                energy: 0.2f,
                effort: 0.04f,
                jerk: 0.01f,
                pendingImpact: 0f,
                isDown: false,
                hasOpponent: true,
                opponentX: -1.1f,
                edgeBehind: 0.45f,
                opponentY: 0.92f,
                opponentVelX: -2.0f,
                opponentUpright: 0.35f,
                opponentIsDown: false,
                pushAdvantageDelta: 0.08f);

            Assert.Greater(Reward_SumoObjective.ReversalFactor(in ctx), 0.3f);
            Assert.Greater(Reward_SumoObjective.RimReversalFactor(in ctx), 0.2f);
            Assert.Greater(Reward_SumoObjective.LeverageFactor(null, in ctx), 0.5f);

            // When fighter is down, none of the cleverness bonuses should fire.
            var downCtx = new Reward_Context(
                facingSign: 1f,
                arenaGroundY: 0f,
                torsoPosition: new Vector2(-1.6f, 0.30f),
                torsoVelocity: Vector2.zero,
                lastTorsoY: 0.30f,
                upright: 0.2f,
                kneeBend: 0.2f,
                energy: 0.1f,
                effort: 0.01f,
                jerk: 0f,
                pendingImpact: 0f,
                isDown: true,
                hasOpponent: true,
                opponentX: -1.1f,
                edgeBehind: 0.45f,
                opponentY: 0.92f,
                opponentVelX: -2.0f,
                opponentUpright: 0.35f,
                opponentIsDown: false,
                pushAdvantageDelta: 0.08f);

            Assert.AreEqual(0f, Reward_SumoObjective.ReversalFactor(in downCtx));
            Assert.AreEqual(0f, Reward_SumoObjective.RimReversalFactor(in downCtx));
            Assert.AreEqual(0f, Reward_SumoObjective.LeverageFactor(null, in downCtx));
        }

        [Test]
        public void SignatureKimariteBonus_MatchesCaseInsensitivelyAndIgnoresNonTechniques()
        {
            var match = new Systems_Kimarite.Result("HATAKIKOMI", "slapped down", true);
            var other = new Systems_Kimarite.Result("OSHIDASHI", "pushed out", true);
            var draw = new Systems_Kimarite.Result("HIKIWAKE", "draw", false);

            Assert.AreEqual(0.25f, Reward_SumoObjective.ComputeKimariteBonus("hatakikomi", match, 0.25f), 1e-5f);
            Assert.AreEqual(0f, Reward_SumoObjective.ComputeKimariteBonus("HATAKIKOMI", other, 0.25f));
            Assert.AreEqual(0f, Reward_SumoObjective.ComputeKimariteBonus("HIKIWAKE", draw, 0.25f));
            Assert.AreEqual(0f, Reward_SumoObjective.ComputeKimariteBonus("", match, 0.25f));
        }

        [Test]
        public void KinematicsRingMemory_CarriesRoundContextAndTendencyVector()
        {
            var go = new GameObject("TestRingMemory");
            try
            {
                var mem = go.AddComponent<Systems_KinematicsRingMemory>();
                mem.PushFrame(new Systems_KinematicsRingMemory.KinematicsFrame(0.02f, -0.5f, 1.5f, 0.5f, -3.5f, 4.0f, 2));
                mem.PushFrame(new Systems_KinematicsRingMemory.KinematicsFrame(0.04f, -0.4f, 1.0f, 0.4f, -2.5f, 6.0f, 0));
                mem.RecordRoundCompleted(roundIndex: 1, winnerSlot: 1, kimariteName: "TSUKIDASHI");

                Assert.AreEqual(1, mem.LastRoundContext.RoundIndex);
                Assert.AreEqual(1, mem.LastRoundContext.PrevWinnerSlot);
                Assert.AreEqual("TSUKIDASHI", mem.LastRoundContext.PrevKimariteName);

                mem.GetOpponentTendencyVector(
                    selfSlot: 0,
                    out float oppLungeNorm,
                    out float oppPushBias,
                    out float peakImpactNorm,
                    out float prevRoundOppLungeNorm);

                Assert.Greater(oppLungeNorm, 0f);
                Assert.Less(oppPushBias, 0f);
                Assert.AreEqual(0.6f, peakImpactNorm, 1e-4f);
                Assert.Greater(prevRoundOppLungeNorm, 0f);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void PolicyDirector_SpecialistLookupReturnsNullWhenUnassigned()
        {
            var go = new GameObject("TestPolicyDirector");
            try
            {
                var director = go.AddComponent<Systems_PolicyDirector>();
                Assert.IsFalse(director.enableSpecialistHandover);
                Assert.IsFalse(director.HasSpecialistFor(Systems_PolicyDirector.PolicyPhase.Tachiai));
                Assert.IsNull(director.GetSpecialistModel(Systems_PolicyDirector.PolicyPhase.EdgeDefense));
                Assert.AreEqual(0, director.SpecialistSwapCount);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
