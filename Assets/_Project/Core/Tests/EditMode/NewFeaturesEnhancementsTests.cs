using NUnit.Framework;
using PoSumo;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo.Tests.EditMode
{
    /// EditMode verification covering the 17 selected New Features & Enhancements
    /// (#1, #4, #5, #7, #8, #9, #10, #11, #12, #13, #14, #15, #16, #17, #18, #19, #20).
    public sealed class NewFeaturesEnhancementsTests
    {
        [Test]
        public void UiMotion_ConfiguresGpuOnlyCompositedTransitions()
        {
            Assert.IsTrue(Systems_UiMotion.UsesCompositedTransitions);
            var el = new VisualElement();
            Systems_UiMotion.ConfigureGpuTransitions(el, 0.22f);
            Systems_UiMotion.SetDrawerVisible(el, false, 0f, -14f);
            Assert.AreEqual(0f, el.style.opacity.value, 1e-4f);
            Systems_UiMotion.SetDrawerVisible(el, true, 0f, -14f);
            Assert.AreEqual(1f, el.style.opacity.value, 1e-4f);
        }

        [Test]
        public void BodyLitGlassAndHeatShaders_LoadCleanly()
        {
            Assert.IsNotNull(Resources.Load<Shader>("Shaders/PoSumo_BodyLit"));
            Assert.IsNotNull(Resources.Load<Shader>("Shaders/PoSumo_GlassPanel2D"));
            Assert.IsNotNull(Resources.Load<Shader>("Shaders/PoSumo_HeatShimmer"));
            Assert.IsNotNull(Resources.Load<Shader>("Shaders/PoSumo_ArenaFluidHaze"));
        }

        [Test]
        public void SoftBodyDeformer_AreaPreservingScaleConservesArea()
        {
            Vector2 s0 = Systems_SoftBodyDeformer.ComputeAreaPreservingScale(0f);
            Vector2 s1 = Systems_SoftBodyDeformer.ComputeAreaPreservingScale(0.85f);
            Assert.AreEqual(1f, s0.x * s0.y, 1e-4f);
            Assert.AreEqual(1f, s1.x * s1.y, 1e-4f);
            Assert.Greater(s1.x, s1.y);
        }

        [Test]
        public void ClothSim2D_TriangulatedApronMaintainsBoundedVertices()
        {
            var go = new GameObject("ApronTest");
            try
            {
                var sim = go.AddComponent<Systems_ClothSim2D>();
                var apron = sim.AddApron("TestApron", go.transform, null, Color.white, 4);
                for (int i = 0; i < 15; i++) sim.StepAprons(0.016f, i * 0.016f);

                Assert.AreEqual(1, sim.TriangulatedApronCount);
                Assert.AreEqual(20, apron.Verts.Length);
                for (int i = 0; i < apron.Verts.Length; i++)
                {
                    Assert.IsFalse(float.IsNaN(apron.Verts[i].x));
                    Assert.IsFalse(float.IsNaN(apron.Verts[i].y));
                }
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void BiomechXRay_ComputesGroundReactionVector()
        {
            Vector2 grf = Systems_BiomechXRay.ComputeGroundReactionVector(0.5f, 80f);
            Assert.AreEqual(0f, grf.x, 1e-4f);
            Assert.AreEqual(0.5f * 80f * Systems_BiomechXRay.GRAVITY, grf.y, 0.01f);
        }

        [Test]
        public void AnimalVoiceSynth_SynthesizesBoundedExertionBreathAndVenueFauna()
        {
            float[] breath = Systems_AnimalVoiceSynth.SynthesizeExertionBreath(
                Systems_AnimalVoiceSynth.AnimalSpecies.GrizzlyBear, 0.8f, 16000);
            Assert.Greater(breath.Length, 100);
            foreach (float s in breath) Assert.LessOrEqual(Mathf.Abs(s), 1.0f);

            float[] fauna = Systems_AnimalVoiceSynth.SynthesizeVenueFauna(
                Systems_ProceduralVenue.VenueTheme.StormOpenAir, 16000);
            Assert.AreEqual(32000, fauna.Length);
            foreach (float s in fauna) Assert.LessOrEqual(Mathf.Abs(s), 1.0f);
        }

        [Test]
        public void GranularAudio_SynthesizesMultiVelocityWebGlGrainBanks()
        {
            float[] clay = Systems_GranularAudioEngine.SynthesizeGrainBankClip(
                Systems_GranularAudioEngine.SurfaceKind.ClayGrit, 0.7f, 16000);
            float[] wood = Systems_GranularAudioEngine.SynthesizeGrainBankClip(
                Systems_GranularAudioEngine.SurfaceKind.WoodClap, 0.9f, 16000);
            Assert.Greater(clay.Length, 100);
            Assert.Greater(wood.Length, 100);
            foreach (float s in clay) Assert.LessOrEqual(Mathf.Abs(s), 1.0f);
            foreach (float s in wood) Assert.LessOrEqual(Mathf.Abs(s), 1.0f);
        }

        [Test]
        public void TensionAudioRig_SynthesizesDynamicTaikoStrikes()
        {
            float[] low = Systems_TensionAudioRig.SynthesizeTaikoStrike(0.9f, 0.2f, 16000);
            float[] high = Systems_TensionAudioRig.SynthesizeTaikoStrike(1.2f, 0.95f, 16000);
            Assert.AreEqual(low.Length, high.Length);
            foreach (float s in high) Assert.LessOrEqual(Mathf.Abs(s), 1.0f);
        }

        [Test]
        public void InferenceBackend_SkipsFrozenOrLimpFrames()
        {
            Assert.IsTrue(Systems_InferenceBackend.ShouldSkipInference(false, false, 1f));
            Assert.IsTrue(Systems_InferenceBackend.ShouldSkipInference(true, true, 1f));
            Assert.IsTrue(Systems_InferenceBackend.ShouldSkipInference(true, false, 0f));
            Assert.IsFalse(Systems_InferenceBackend.ShouldSkipInference(true, false, 1f));
        }
    }
}
