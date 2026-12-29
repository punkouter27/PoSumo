using System;
using System.IO;
using NUnit.Framework;
using PoSumo;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo.Tests.EditMode
{
    /// Unit tests covering EloCalculator and 5x5 Voice/SFX Matrix.
    public sealed class BracketPersistenceMatrixTests
    {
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
