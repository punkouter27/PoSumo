using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEngine;

namespace PoSumo.Tests.EditMode
{
    public sealed class AiAutonomyRlTests
    {
        [Test]
        public void AllEightDistilledOnnxPolicies_LoadCleanlyInSentis()
        {
            string[] fighters = { "Matt", "Grandma", "Nick", "Kim", "Porto", "Josh", "Sokol", "Dupee" };
            foreach (string f in fighters)
            {
                string path = $"Assets/_Project/RL_Models/{f}_v01/{f}.onnx";
                var asset = AssetDatabase.LoadAssetAtPath<ModelAsset>(path);
                Assert.IsNotNull(asset, $"Missing distilled ONNX asset: {path}");
                Model runtimeModel = ModelLoader.Load(asset);
                Assert.IsNotNull(runtimeModel, $"Sentis failed to load {path}");
                Assert.GreaterOrEqual(runtimeModel.inputs.Count, 1, $"No inputs in {path}");
                Assert.AreEqual("obs_0", runtimeModel.inputs[0].name, $"Unexpected input name in {path}");
                Assert.GreaterOrEqual(runtimeModel.outputs.Count, 5, $"Missing ML-Agents outputs in {path}");
            }
        }
        [Test]
        public void PolicyDirector_TransitionsCleanlyWithoutBlending()
        {
            // Tachiai -> Fight once past tachiai window and minimum dwell.
            var fightTel = new Systems_PolicyDirector.PolicyTelemetry(
                roundActive: true, isWalkMode: false, isLimp: false,
                elapsedRoundSeconds: 0.9f, uprightness: 0.95f,
                rimMarginMetres: 2.4f, opponentDistance: 1.0f, stamina01: 0.9f);
            Assert.AreEqual(
                Systems_PolicyDirector.PolicyPhase.Fight,
                Systems_PolicyDirector.EvaluatePhase(Systems_PolicyDirector.PolicyPhase.Tachiai, in fightTel, 0.5f));

            // Fight -> EdgeDefense when margin drops below EDGE_ENTER_METRES.
            var edgeTel = new Systems_PolicyDirector.PolicyTelemetry(
                roundActive: true, isWalkMode: false, isLimp: false,
                elapsedRoundSeconds: 3.0f, uprightness: 0.9f,
                rimMarginMetres: 0.5f, opponentDistance: 0.8f, stamina01: 0.7f);
            Assert.AreEqual(
                Systems_PolicyDirector.PolicyPhase.EdgeDefense,
                Systems_PolicyDirector.EvaluatePhase(Systems_PolicyDirector.PolicyPhase.Fight, in edgeTel, 0.4f));

            // Fight -> Recovery when uprightness falls below threshold.
            var fallTel = new Systems_PolicyDirector.PolicyTelemetry(
                roundActive: true, isWalkMode: false, isLimp: false,
                elapsedRoundSeconds: 4.0f, uprightness: 0.25f,
                rimMarginMetres: 1.8f, opponentDistance: 1.1f, stamina01: 0.6f);
            Assert.AreEqual(
                Systems_PolicyDirector.PolicyPhase.Recovery,
                Systems_PolicyDirector.EvaluatePhase(Systems_PolicyDirector.PolicyPhase.Fight, in fallTel, 0.3f));

            // Limp immediately wins regardless of dwell.
            var limpTel = new Systems_PolicyDirector.PolicyTelemetry(
                roundActive: false, isWalkMode: false, isLimp: true,
                elapsedRoundSeconds: 5.0f, uprightness: 0.1f,
                rimMarginMetres: 0.0f, opponentDistance: 2.0f, stamina01: 0.2f);
            Assert.AreEqual(
                Systems_PolicyDirector.PolicyPhase.Limp,
                Systems_PolicyDirector.EvaluatePhase(Systems_PolicyDirector.PolicyPhase.Fight, in limpTel, 0.0f));
        }

        [Test]
        public void ObsActionGuard_SanitizesNaNInfAndClampsActionSlewRate()
        {
            float[] obs = { 0.5f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 25f, -40f };
            int fixedObs = Systems_ObsActionGuard.SanitizeObservations(obs, 10f);
            Assert.AreEqual(5, fixedObs);
            Assert.AreEqual(0.5f, obs[0], 1e-5f);
            Assert.AreEqual(0f, obs[1], 1e-5f);
            Assert.AreEqual(0f, obs[2], 1e-5f);
            Assert.AreEqual(0f, obs[3], 1e-5f);
            Assert.AreEqual(10f, obs[4], 1e-5f);
            Assert.AreEqual(-10f, obs[5], 1e-5f);

            float[] prev = { 0f, 0f, 0.5f };
            float[] act = { 1.0f, -1.0f, float.NaN };
            int clamped = Systems_ObsActionGuard.ClampAndSmoothActions(act, prev, maxDeltaPerStep: 0.30f, alpha: 1.0f);
            Assert.GreaterOrEqual(clamped, 3);
            Assert.AreEqual(0.30f, act[0], 1e-5f);
            Assert.AreEqual(-0.30f, act[1], 1e-5f);
            Assert.AreEqual(0.20f, act[2], 1e-5f); // prev 0.5 -> target 0 clamped to -0.3 delta
        }

        [Test]
        public void UtilityDirector_ScoresDramaAndAdaptiveLodWithHysteresis()
        {
            var calm = new Systems_UtilityDirector.DramaInputs(3.0f, 3.5f, 0.5f, 0.0f, 3.0f, 0.1f);
            var climax = new Systems_UtilityDirector.DramaInputs(0.15f, 3.5f, 11.5f, 0.3f, 0.65f, 0.95f);

            var calmDir = Systems_UtilityDirector.EvaluateDrama(in calm);
            var climaxDir = Systems_UtilityDirector.EvaluateDrama(in climax);

            Assert.Greater(climaxDir.DramaScore01, calmDir.DramaScore01);
            Assert.Greater(climaxDir.RecommendedZoom01, calmDir.RecommendedZoom01);
            Assert.AreEqual(1f, calmDir.RecommendedTimeScale, 1e-4f);
            Assert.Less(climaxDir.RecommendedTimeScale, 1f);

            var full = Systems_UtilityDirector.EvaluateLod(15.0f, Systems_UtilityDirector.LodTier.Full);
            var balanced = Systems_UtilityDirector.EvaluateLod(22.0f, Systems_UtilityDirector.LodTier.Full);
            var conserve = Systems_UtilityDirector.EvaluateLod(31.0f, Systems_UtilityDirector.LodTier.Balanced);

            Assert.AreEqual(Systems_UtilityDirector.LodTier.Full, full.Tier);
            Assert.AreEqual(Systems_UtilityDirector.LodTier.Balanced, balanced.Tier);
            Assert.AreEqual(Systems_UtilityDirector.LodTier.Conserve, conserve.Tier);
            Assert.Less(conserve.VfxRateScale, full.VfxRateScale);
        }

        [Test]
        public void CasterGrammar_ClassifiesKimariteAndRespectsCooldown()
        {
            var oshidashi = new Systems_CasterGrammar.FinishTelemetry(
                ringOut: true, wasKnockout: false, winnerLungedRecently: true,
                winnerSpeedTowardLoser: 3.1f, loserDownwardSpeed: 0.5f, rimMarginAtFinish: 0.2f);
            Assert.AreEqual(Systems_CasterGrammar.KimariteKind.Oshidashi, Systems_CasterGrammar.ClassifyKimarite(in oshidashi));
            Assert.AreEqual("MATT BY OSHIDASHI!", Systems_CasterGrammar.FormatFinishCall("Matt", in oshidashi));

            var ko = new Systems_CasterGrammar.FinishTelemetry(
                ringOut: false, wasKnockout: true, winnerLungedRecently: false,
                winnerSpeedTowardLoser: 1.0f, loserDownwardSpeed: 2.0f, rimMarginAtFinish: 2.0f);
            Assert.AreEqual(Systems_CasterGrammar.KimariteKind.Tsukiotoshi, Systems_CasterGrammar.ClassifyKimarite(in ko));

            var go = new GameObject("CasterGrammarTest");
            try
            {
                var caster = go.AddComponent<Systems_CasterGrammar>();
                string first = caster.TryComposeCue("opening", "Matt", "Grandma", seed: 1, nowSeconds: 5f);
                string blocked = caster.TryComposeCue("rim", "Matt", "Grandma", seed: 2, nowSeconds: 6f);
                string second = caster.TryComposeCue("rim", "Matt", "Grandma", seed: 2, nowSeconds: 10f);

                Assert.IsNotEmpty(first);
                Assert.IsEmpty(blocked);
                Assert.IsNotEmpty(second);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void TacticalPlanner_ComputesCapturePointAndRingEscape()
        {
            var recovery = Systems_TacticalPlanner.ComputeRecoveryGoal(
                comX: 0f, comVelX: 2.5f, comY: 1.0f, groundY: 0f,
                footMinX: -0.25f, footMaxX: 0.25f, arenaCenterX: 0f, ringHalfWidth: 3.5f);

            // omega0 = sqrt(9.81/1.0) ~= 3.132 -> x_CP ~= 2.5 / 3.132 ~= 0.798m
            Assert.AreEqual(0.798f, recovery.CapturePointX, 0.02f);
            Assert.IsTrue(recovery.NeedsRecoveryStep);
            Assert.LessOrEqual(Mathf.Abs(recovery.RecommendedFootholdX), 3.5f - Systems_TacticalPlanner.SAFE_TAWARA_INSET + 1e-4f);

            var edgeEscape = Systems_TacticalPlanner.ComputeRingEscape(
                selfX: 3.1f, oppX: 0.2f, arenaCenterX: 0f, ringHalfWidth: 3.5f);
            Assert.Greater(edgeEscape.RimDanger01, 0.5f);
            Assert.Less(edgeEscape.EscapeDirectionX, 0f); // steer back left toward 0
            Assert.Less(edgeEscape.PushAdvantage01, 0.5f);
        }

        [Test]
        public void SwissPlannerAndSelfPlayWeights_ConvergeAndNormalize()
        {
            var roster = new List<Systems_SwissTournamentPlanner.FighterStanding>
            {
                new Systems_SwissTournamentPlanner.FighterStanding("Matt", 1280f, 3, 0),
                new Systems_SwissTournamentPlanner.FighterStanding("Grandma", 1265f, 2, 1),
                new Systems_SwissTournamentPlanner.FighterStanding("Nick", 1230f, 2, 1),
                new Systems_SwissTournamentPlanner.FighterStanding("Kim", 1215f, 1, 2),
                new Systems_SwissTournamentPlanner.FighterStanding("Porto", 1190f, 1, 2),
                new Systems_SwissTournamentPlanner.FighterStanding("Josh", 1180f, 1, 2),
                new Systems_SwissTournamentPlanner.FighterStanding("Sokol", 1150f, 0, 3),
                new Systems_SwissTournamentPlanner.FighterStanding("Dupee", 1140f, 0, 3),
            };

            var played = new HashSet<string>();
            var r1 = Systems_SwissTournamentPlanner.GenerateNextRoundPairings(roster, played);
            Assert.AreEqual(4, r1.Count);
            foreach (var p in r1)
            {
                played.Add(Systems_SwissTournamentPlanner.CanonicalPairKey(p.FighterA, p.FighterB));
            }

            var r2 = Systems_SwissTournamentPlanner.GenerateNextRoundPairings(roster, played);
            Assert.AreEqual(4, r2.Count);
            foreach (var p in r2)
            {
                Assert.IsFalse(played.Contains(Systems_SwissTournamentPlanner.CanonicalPairKey(p.FighterA, p.FighterB)));
            }

            var weights = Systems_SwissTournamentPlanner.ComputeSelfPlayWeights(roster, "Matt");
            Assert.AreEqual(7, weights.Count);
            float sum = 0f;
            for (int i = 0; i < weights.Count; i++) sum += weights[i].Weight;
            Assert.AreEqual(1f, sum, 1e-4f);
        }

        [Test]
        public void KinematicsRingMemory_WrapsWithoutAllocationAndSavesTendencyLedgerAtomically()
        {
            var go = new GameObject("RingMemoryTest");
            try
            {
                var mem = go.AddComponent<Systems_KinematicsRingMemory>();
                for (int i = 0; i < Systems_KinematicsRingMemory.RING_CAPACITY + 25; i++)
                {
                    var f = new Systems_KinematicsRingMemory.KinematicsFrame(
                        i * 0.02f, 0f, 1.5f, 1f, -1.0f, i == 110 ? 9.5f : 1.0f, (byte)(i % 10 == 0 ? 1 : 0));
                    mem.PushFrame(in f);
                }

                Assert.AreEqual(Systems_KinematicsRingMemory.RING_CAPACITY, mem.FrameCount);
                Assert.AreEqual(9.5f, mem.PeakImpactImpulse(), 1e-4f);
                Assert.AreEqual(1.5f, mem.AverageVelocityX(0), 1e-4f);
                Assert.Greater(mem.RecentLungeRatePerSec(0), 0f);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }

            string tmpPath = Path.Combine(Path.GetTempPath(), "posumo_tendency_test.json");
            try
            {
                var ledger = new Systems_KinematicsRingMemory.MatchupTendencyLedger();
                Systems_KinematicsRingMemory.RecordBoutTendency(ledger, "Matt", "Grandma", 1.2f, 0.4f, 0.35f, 0.72f, 0.81f);
                Systems_KinematicsRingMemory.RecordBoutTendency(ledger, "Grandma", "Matt", 1.6f, 0.6f, 0.55f, 0.60f, 0.70f);
                Assert.IsTrue(Systems_KinematicsRingMemory.SaveLedgerAtomic(tmpPath, ledger));

                var reloaded = Systems_KinematicsRingMemory.LoadLedgerSafe(tmpPath);
                Assert.AreEqual(1, reloaded.schema_version);
                Assert.AreEqual(1, reloaded.entries.Count);
                Assert.AreEqual(2, reloaded.entries[0].boutsObserved);
                Assert.Less(new FileInfo(tmpPath).Length, 4096);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Test]
        public void BinaryActionLogger_MemoizesDigestsAndWritesValidPosbChunks()
        {
            bool changed1 = Systems_BinaryActionLogger.MemoizeContentDigest("diag_test", "{\"ok\":true}", out ulong h1);
            bool changed2 = Systems_BinaryActionLogger.MemoizeContentDigest("diag_test", "{\"ok\":true}", out ulong h2);
            bool changed3 = Systems_BinaryActionLogger.MemoizeContentDigest("diag_test", "{\"ok\":false}", out ulong h3);

            Assert.IsTrue(changed1);
            Assert.IsFalse(changed2);
            Assert.IsTrue(changed3);
            Assert.AreEqual(h1, h2);
            Assert.AreNotEqual(h2, h3);

            string tmpBin = Path.Combine(Path.GetTempPath(), "posumo_actions_test.posb");
            try
            {
                var recs = new List<Systems_BinaryActionLogger.BinaryActionRecord>
                {
                    new Systems_BinaryActionLogger.BinaryActionRecord(3, 0.06f, -0.5f, 1.2f, 0.95f, 3.0f, 1.4f, 240, 0),
                    new Systems_BinaryActionLogger.BinaryActionRecord(3, 0.06f, 0.9f, -0.8f, 0.92f, 2.6f, 1.4f, -160, 1),
                };
                int written = Systems_BinaryActionLogger.WriteBinaryChunkFile(tmpBin, recs);
                Assert.AreEqual(2, written);
                long expectedBytes = Systems_BinaryActionLogger.HEADER_BYTES + 2 * Systems_BinaryActionLogger.RECORD_BYTES;
                Assert.AreEqual(expectedBytes, new FileInfo(tmpBin).Length);
            }
            finally
            {
                if (File.Exists(tmpBin)) File.Delete(tmpBin);
            }
        }
    }
}
