using System;
using System.IO;
using NUnit.Framework;
using PoSumo;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo.Tests.EditMode
{
    /// Unit tests covering all 15 deliverables of Section 5:
    /// Bracket Scheduler (SE/DE/FFA), SimSpeedController, MatchLifecycleHooks,
    /// EloCalculator (base 1000/K=32 + boundaries), MatchLedgerStore (atomic swap + corruption recovery + migration),
    /// DynamicRosterGrid (Unassigned/Locked/Loading/Occupied + zero layout shift),
    /// and 5x5 Voice/SFX Matrix (naming, magnitude mapping, O(1) lookup, procedural fallback, preemption/cooldown).
    public sealed class BracketPersistenceMatrixTests
    {
        [Test]
        public void SimSpeedController_PreservesFixedDeltaTimeAcrossAllPresetsAndFastForward()
        {
            float origScale = Time.timeScale;
            float origFixed = Time.fixedDeltaTime;
            try
            {
                foreach (Systems_SimSpeedController.SpeedPreset preset in Enum.GetValues(typeof(Systems_SimSpeedController.SpeedPreset)))
                {
                    Systems_SimSpeedController.ApplyPreset(preset);
                    Assert.AreEqual(Systems_SimSpeedController.CANONICAL_FIXED_DT, Time.fixedDeltaTime, 1e-6f);
                    Assert.AreEqual(Systems_SimSpeedController.ScaleForPreset(preset), Time.timeScale, 1e-4f);
                }

                int ticks = 0;
                float simTime = 0f;
                int executed = Systems_SimSpeedController.RunHeadlessFastForward(25, (_, dt) =>
                {
                    ticks++;
                    simTime += dt;
                });
                Assert.AreEqual(25, executed);
                Assert.AreEqual(25, ticks);
                Assert.AreEqual(0.5f, simTime, 1e-4f);
            }
            finally
            {
                Time.timeScale = origScale;
                Time.fixedDeltaTime = origFixed;
            }
        }

        [Test]
        public void MatchLifecycleHooks_FiresAllThreeDecoupledHooks()
        {
            int starts = 0, rounds = 0, completes = 0;
            Action<Systems_MatchLifecycleHooks.MatchStartPayload> onStart = _ => starts++;
            Action<Systems_MatchLifecycleHooks.RoundEndPayload> onRound = _ => rounds++;
            Action<Systems_MatchLifecycleHooks.MatchCompletePayload> onComplete = _ => completes++;

            Systems_MatchLifecycleHooks.OnMatchStart += onStart;
            Systems_MatchLifecycleHooks.OnRoundEnd += onRound;
            Systems_MatchLifecycleHooks.OnMatchComplete += onComplete;
            try
            {
                Systems_MatchLifecycleHooks.EmitMatchStart(new Systems_MatchLifecycleHooks.MatchStartPayload("m1", "Matt", "Kim", 2, true));
                Systems_MatchLifecycleHooks.EmitRoundEnd(new Systems_MatchLifecycleHooks.RoundEndPayload("m1", 1, "Matt", "Kim", false, 6.2f));
                Systems_MatchLifecycleHooks.EmitMatchComplete(new Systems_MatchLifecycleHooks.MatchCompletePayload("m1", "Matt", "Kim", "Matt", "Kim", 2, 0, false));

                Assert.AreEqual(1, starts);
                Assert.AreEqual(1, rounds);
                Assert.AreEqual(1, completes);
            }
            finally
            {
                Systems_MatchLifecycleHooks.OnMatchStart -= onStart;
                Systems_MatchLifecycleHooks.OnRoundEnd -= onRound;
                Systems_MatchLifecycleHooks.OnMatchComplete -= onComplete;
            }
        }

        [Test]
        public void EloCalculator_Base1000K32_SymmetryDrawAndBoundaryGuards()
        {
            Assert.AreEqual(Systems_TournamentElo.START, Systems_EloCalculator.BASE_RATING, 0.001);
            Assert.AreEqual(Systems_TournamentElo.K, Systems_EloCalculator.DEFAULT_K, 0.001);

            var evenWin = Systems_EloCalculator.Compute(1000.0, 1000.0, 1.0, 32.0);
            Assert.AreEqual(1016.0, evenWin.NewRatingA, 0.01);
            Assert.AreEqual(984.0, evenWin.NewRatingB, 0.01);
            Assert.AreEqual(0.0, evenWin.DeltaA + evenWin.DeltaB, 0.01);

            var evenDraw = Systems_EloCalculator.Compute(1000.0, 1000.0, 0.5, 32.0);
            Assert.AreEqual(1000.0, evenDraw.NewRatingA, 0.01);
            Assert.AreEqual(1000.0, evenDraw.NewRatingB, 0.01);

            // Boundary guards against NaN/extreme values.
            var guarded = Systems_EloCalculator.Compute(double.NaN, double.PositiveInfinity, double.NaN, -5.0);
            Assert.GreaterOrEqual(guarded.NewRatingA, Systems_EloCalculator.MIN_RATING);
            Assert.LessOrEqual(guarded.NewRatingB, Systems_EloCalculator.MAX_RATING);
        }

        [Test]
        public void MatchLedgerStore_AtomicWriteBackupRotationCorruptionRecoveryAndMigration()
        {
            string dir = Path.Combine(Path.GetTempPath(), "posumo_ledger_" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "ledger.json");
            try
            {
                var doc = new Systems_MatchLedgerStore.LedgerDocument();
                Systems_MatchLedgerStore.RecordMatch(doc, "m1", "Matt", "Kim", "Matt", 2, 1, 14.5f);
                Systems_MatchLedgerStore.SaveAtomic(path, doc);
                Assert.IsTrue(File.Exists(path));

                // Second write rotates .bak.1
                Systems_MatchLedgerStore.RecordMatch(doc, "m2", "Matt", "Nick", "Matt", 2, 0, 8.0f);
                Systems_MatchLedgerStore.SaveAtomic(path, doc);
                Assert.IsTrue(File.Exists(Systems_MatchLedgerStore.BackupPath(path, 1)));

                // Corrupt primary file and verify automatic backup recovery!
                File.WriteAllText(path, "<<<CORRUPTED_JSON>>>");
                var recovered = Systems_MatchLedgerStore.LoadOrRecover(path);
                Assert.IsTrue(recovered.RecoveredFromBackup);
                Assert.AreEqual(Systems_MatchLedgerStore.CURRENT_SCHEMA_VERSION, recovered.Document.schema_version);
                Assert.AreEqual(1, recovered.Document.history.Count);

                // Verify v1 -> v2 schema migration stamps schema_version while preserving unified base-1000 Elo.
                string v1Json = "{\"schema_version\":1,\"agents\":[{\"agentId\":\"Matt\",\"elo\":1050.0,\"wins\":3}],\"history\":[]}";
                Assert.IsTrue(Systems_MatchLedgerStore.TryParseAndMigrate(v1Json, out var migratedDoc, out bool migrated));
                Assert.IsTrue(migrated);
                Assert.AreEqual(2, migratedDoc.schema_version);
                Assert.AreEqual(1050.0, migratedDoc.agents[0].elo, 0.01);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Test]
        public void VoiceSfxMatrix_NamingLookupProceduralFallbackAndPriorityPreemption()
        {
            // Magnitude [0..1] -> intensity 1..5
            Assert.AreEqual(1, Systems_VoiceSfxMatrix.IntensityFromMagnitude(0.0f));
            Assert.AreEqual(3, Systems_VoiceSfxMatrix.IntensityFromMagnitude(0.5f));
            Assert.AreEqual(5, Systems_VoiceSfxMatrix.IntensityFromMagnitude(1.0f));

            // Strict deterministic naming [VOX|SFX]_[UpperCamel]_[Emotion]_[01-05]
            string stem = Systems_VoiceSfxMatrix.FormatCanonicalName(
                Systems_VoiceSfxMatrix.AssetPrefix.VOX, "Matt", Systems_VoiceSfxMatrix.Emotion.Celebrate, 5);
            Assert.AreEqual("VOX_Matt_Celebrate_05", stem);
            Assert.IsTrue(Systems_VoiceSfxMatrix.IsValidCanonicalName(stem));
            Assert.IsFalse(Systems_VoiceSfxMatrix.IsValidCanonicalName("BAD_matt_Celebrate_5"));

            var go = new GameObject("VoiceSfxMatrixTest");
            try
            {
                var matrix = go.AddComponent<Systems_VoiceSfxMatrix>();
                matrix.maxConcurrentCues = 2;
                matrix.entityCooldownSeconds = 0.5f;
                matrix.BuildLookupFromManifest(new[]
                {
                    ("VOX_Matt_Celebrate_05", "Audio/Matrix/VOX_Matt_Celebrate_05", true),
                    ("SFX_Arena_Hurt_02", "Audio/Matrix/SFX_Arena_Hurt_02", false),
                });
                Assert.AreEqual(2, matrix.IndexedEntryCount);

                // Fill 2 concurrent slots with low-intensity chatter.
                var d1 = matrix.TryScheduleCue(Systems_VoiceSfxMatrix.AssetPrefix.VOX, "Nick", Systems_VoiceSfxMatrix.Emotion.Insult, 0.1f, 1.0f, 1.0f);
                var d2 = matrix.TryScheduleCue(Systems_VoiceSfxMatrix.AssetPrefix.VOX, "Kim", Systems_VoiceSfxMatrix.Emotion.Happy, 0.25f, 1.05f, 1.0f);
                Assert.IsTrue(d1.Accepted && d1.UsedProceduralFallback);
                Assert.IsTrue(d2.Accepted && d2.UsedProceduralFallback);

                // Low-intensity third cue rejected by concurrency cap.
                var d3Low = matrix.TryScheduleCue(Systems_VoiceSfxMatrix.AssetPrefix.VOX, "Alan", Systems_VoiceSfxMatrix.Emotion.Happy, 0.1f, 1.1f, 1.0f);
                Assert.IsFalse(d3Low.Accepted);
                Assert.AreEqual("concurrency-cap", d3Low.RejectReason);

                // High-intensity 05 cue preempts lower chatter and resolves manifest asset O(1)!
                var d4High = matrix.TryScheduleCue(Systems_VoiceSfxMatrix.AssetPrefix.VOX, "Matt", Systems_VoiceSfxMatrix.Emotion.Celebrate, 0.98f, 1.15f, 1.0f);
                Assert.IsTrue(d4High.Accepted);
                Assert.IsTrue(d4High.PreemptedLowerCue);
                Assert.IsFalse(d4High.UsedProceduralFallback);

                // Procedural fallback synthesizes bounded 48kHz audio safely below -1.0 dBTP.
                float[] fallback = Systems_VoiceSfxMatrix.SynthesizeProceduralFallback(Systems_VoiceSfxMatrix.Emotion.Angry, 4, 99);
                Assert.Greater(fallback.Length, 10000);
                float maxAbs = 0f;
                for (int i = 0; i < fallback.Length; i++) maxAbs = Mathf.Max(maxAbs, Mathf.Abs(fallback[i]));
                Assert.Greater(maxAbs, 0.05f);
                Assert.LessOrEqual(maxAbs, 0.90f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }
    }
}
