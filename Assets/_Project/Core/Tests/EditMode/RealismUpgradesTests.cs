using NUnit.Framework;
using PoSumo;
using UnityEngine;

namespace PoSumo.Tests.EditMode
{
    /// EditMode verification for the 20 graphical & gameplay realism upgrades.
    public sealed class RealismUpgradesTests
    {
        private const float RING = 2.275f;

        private static void InvokeAwake(Agent_BipedBody body)
        {
            var awake = typeof(Agent_BipedBody).GetMethod(
                "Awake",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(awake, "Agent_BipedBody.Awake must exist");
            awake.Invoke(body, null);
        }

        [Test]
        public void PassiveNeck_PreservesTotalBodyMassAndCreatesUnpoweredNeckJoint()
        {
            var baseGo = new GameObject("BaseBody");
            var neckGo = new GameObject("NeckOptIn");
            try
            {
                var baseBody = baseGo.AddComponent<Agent_BipedBody>();
                InvokeAwake(baseBody);

                var neckOpt = neckGo.AddComponent<Agent_BipedBody>();
                neckOpt.enablePassiveNeck = true;
                InvokeAwake(neckOpt);

                Assert.IsNull(baseBody.HeadRigidbody);
                Assert.IsNull(baseBody.NeckJoint);
                Assert.IsNotNull(neckOpt.HeadRigidbody);
                Assert.IsNotNull(neckOpt.NeckJoint);
                Assert.IsFalse(neckOpt.NeckJoint.useMotor);
                Assert.AreEqual(baseBody.TotalMass, neckOpt.TotalMass, 0.01f);
                Assert.AreEqual(43, Agent_Biped.ObservationCount);
                Assert.AreEqual(14, Agent_Biped.ActionCount);
            }
            finally
            {
                Object.DestroyImmediate(baseGo);
                Object.DestroyImmediate(neckGo);
            }
        }

        [Test]
        public void ExtendedSelfCollision_EnablesForearmLegCollisionWithoutBreakingDefault()
        {
            var defaultGo = new GameObject("DefaultCollision");
            var extGo = new GameObject("ExtendedCollision");
            try
            {
                var defBody = defaultGo.AddComponent<Agent_BipedBody>();
                InvokeAwake(defBody);

                var extBody = extGo.AddComponent<Agent_BipedBody>();
                extBody.enableExtendedSelfCollision = true;
                InvokeAwake(extBody);

                Collider2D defForearm = defBody.Parts[11].GetComponent<Collider2D>();
                Collider2D defThigh = defBody.Parts[1].GetComponent<Collider2D>();
                Collider2D extForearm = extBody.Parts[11].GetComponent<Collider2D>();
                Collider2D extThigh = extBody.Parts[1].GetComponent<Collider2D>();

                Assert.IsTrue(Physics2D.GetIgnoreCollision(defForearm, defThigh));
                Assert.IsFalse(Physics2D.GetIgnoreCollision(extForearm, extThigh));
            }
            finally
            {
                Object.DestroyImmediate(defaultGo);
                Object.DestroyImmediate(extGo);
            }
        }

        [Test]
        public void StaticKineticFootFriction_DropsFrictionWhenSliding()
        {
            float plantedStatic = Agent_BipedBody.ComputeFootFriction(planted: true, slipSpeedAbs: 0.02f);
            float plantedSliding = Agent_BipedBody.ComputeFootFriction(planted: true, slipSpeedAbs: 0.65f);
            float airborne = Agent_BipedBody.ComputeFootFriction(planted: false, slipSpeedAbs: 0.0f);

            Assert.Greater(plantedStatic, plantedSliding);
            Assert.AreEqual(1.05f, plantedStatic, 1e-4f);
            Assert.AreEqual(0.68f, plantedSliding, 1e-4f);
            Assert.AreEqual(0.90f, airborne, 1e-4f);
        }

        [Test]
        public void RealisticMode_DefaultsToTrueWhenPrefUnset()
        {
            const string key = "posumo.realisticMode";
            bool hadKey = PlayerPrefs.HasKey(key);
            int prevValue = PlayerPrefs.GetInt(key, 0);
            try
            {
                PlayerPrefs.DeleteKey(key);
                Assert.IsTrue(Systems_RealisticMode.Enabled);
            }
            finally
            {
                if (hadKey) PlayerPrefs.SetInt(key, prevValue);
                else PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }
        }

        [Test]
        public void Kimarite_ClassifiesUtchariUwatenageAndKotenage()
        {
            var utchari = Systems_Kimarite.Classify(new Systems_Kimarite.Input(
                Systems_GameMatchManager.RoundOutcome.RingOut,
                loserEdgeDistance: 2.2f, ringHalfWidth: RING, loserGrounded: false,
                secondsSinceContact: 0.05f, lastContactWasArms: false, lastContactSpeed: 2.5f,
                winnerTorsoHeight: 0.7f, loserFellInward: false,
                winnerHadBeltGrip: true, winnerHadArmGrip: false,
                winnerNearRim: true, loserAirborneThrow: false));
            Assert.AreEqual("UTCHARI", utchari.Name);
            Assert.IsTrue(utchari.IsTechnique);

            var uwatenage = Systems_Kimarite.Classify(new Systems_Kimarite.Input(
                Systems_GameMatchManager.RoundOutcome.DownOut,
                loserEdgeDistance: 1.0f, ringHalfWidth: RING, loserGrounded: true,
                secondsSinceContact: 0.05f, lastContactWasArms: false, lastContactSpeed: 3.0f,
                winnerTorsoHeight: 0.8f, loserFellInward: false,
                winnerHadBeltGrip: true, winnerHadArmGrip: false,
                winnerNearRim: false, loserAirborneThrow: true));
            Assert.AreEqual("UWATENAGE", uwatenage.Name);

            var kotenage = Systems_Kimarite.Classify(new Systems_Kimarite.Input(
                Systems_GameMatchManager.RoundOutcome.DownOut,
                loserEdgeDistance: 1.0f, ringHalfWidth: RING, loserGrounded: true,
                secondsSinceContact: 0.05f, lastContactWasArms: true, lastContactSpeed: 3.0f,
                winnerTorsoHeight: 0.9f, loserFellInward: false,
                winnerHadBeltGrip: false, winnerHadArmGrip: true,
                winnerNearRim: false, loserAirborneThrow: true));
            Assert.AreEqual("KOTENAGE", kotenage.Name);
        }

        [Test]
        public void SkinnedBodyVisualAndSoftBody_IntegrateWithoutErrors()
        {
            var go = new GameObject("SkinnedIntegration");
            try
            {
                var body = go.AddComponent<Agent_BipedBody>();
                InvokeAwake(body);
                var soft = go.AddComponent<Systems_SoftBodyDeformer>();
                soft.body = body;
                soft.ApplyImpactImpulse(body.Torso.position + Vector2.right * 0.2f, Vector2.left, 0.8f);
                soft.StepSimulation(0.016f, 0.6f);
                Vector2 sample = soft.SampleDisplacement(0.5f, 1f);
                Assert.LessOrEqual(sample.magnitude, 0.15f);

                var skinned = go.AddComponent<Systems_SkinnedBodyVisual>();
                skinned.body = body;
                skinned.EnsureBuilt();
                Assert.AreEqual(6, skinned.ActiveMeshCount);
                Assert.IsTrue(skinned.HasNeckBridge);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void EnhancedGrappling_ScalesBreakForceByFatigueAndSupportsArmGrips()
        {
            float inside = Sensor_BeltGrip.ComputeBreakForce(Sensor_BeltGrip.GripKind.BeltInside, null, -1);
            float outside = Sensor_BeltGrip.ComputeBreakForce(Sensor_BeltGrip.GripKind.BeltOutside, null, -1);
            float arm = Sensor_BeltGrip.ComputeBreakForce(Sensor_BeltGrip.GripKind.ArmControl, null, -1);

            Assert.Greater(inside, outside);
            Assert.Greater(outside, arm);
            Assert.AreEqual(420f, arm, 0.1f);
        }

        [Test]
        public void TrainingFlags_RealismPhysicsDefaultsStayFalseInEditor()
        {
            Assert.IsFalse(Systems_TrainingFlags.ForcePassiveNeck);
            Assert.IsFalse(Systems_TrainingFlags.ForceExtendedSelfCollision);
            Assert.IsFalse(Systems_TrainingFlags.ForceStaticKineticFriction);
            Assert.IsFalse(Systems_TrainingFlags.ForceEnhancedGrappling);
        }

        [Test]
        public void SumoArena_RebindBaked_Creates25DTopDeckWhenMissing()
        {
            var go = new GameObject("BakedArenaTest");
            try
            {
                var arena = go.AddComponent<Systems_SumoArena>();
                arena.groundWidth = 6f;
                var rebind = typeof(Systems_SumoArena).GetMethod(
                    "RebindBaked",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.IsNotNull(rebind, "Systems_SumoArena.RebindBaked must exist");
                rebind.Invoke(arena, null);

                Transform topDeck = go.transform.Find("DohyoTopDeck");
                Assert.IsNotNull(topDeck, "RebindBaked should spawn DohyoTopDeck when missing");
                Assert.IsNotNull(topDeck.Find("DohyoBackArc"), "DohyoTopDeck should include DohyoBackArc");
                Assert.IsNull(topDeck.GetComponent<Collider2D>(), "DohyoTopDeck must be visual-only");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
