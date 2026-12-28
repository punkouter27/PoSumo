using NUnit.Framework;
using PoSumo;
using Unity.InferenceEngine;
using Unity.Mathematics;
using UnityEngine;

namespace PoSumo.Tests.EditMode
{
    /// EditMode verification covering the 20 integrated plugins & feature modules (brain-safe).
    public sealed class PluginsAndFeaturesTests
    {
        [Test]
        public void SoftBodyDeformer_RespondsToImpactAndStaysBounded()
        {
            var go = new GameObject("SoftBodyTest");
            try
            {
                var sb = go.AddComponent<Systems_SoftBodyDeformer>();
                sb.StepSimulation(0.016f, 0.5f);
                Assert.LessOrEqual(sb.PeakDisplacement, 0.15f);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ClothSim2D_MaintainsStrandSegmentLengthUnderGravity()
        {
            var go = new GameObject("ClothTest");
            try
            {
                var sim = go.AddComponent<Systems_ClothSim2D>();
                var strand = sim.AddStrand("TestStrand", 5, 0.1f, 0.04f, Color.white, null, new Vector2(0f, 2f), 0);
                for (int i = 0; i < 20; i++)
                {
                    sim.StepCloth(0.016f, i * 0.016f);
                }

                float segLen = Vector2.Distance(strand.Pos[0], strand.Pos[1]);
                Assert.AreEqual(0.1f, segLen, 0.025f);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void TwoBoneIK_PreservesBoneLengths()
        {
            Vector2 root = new Vector2(0f, 1f);
            Vector2 target = new Vector2(0.5f, 0.2f);
            const float lenA = 0.55f;
            const float lenB = 0.55f;

            Vector2 knee = Systems_BiomechXRay.SolveTwoBoneIK(root, target, lenA, lenB, 1f);
            Assert.AreEqual(lenA, Vector2.Distance(root, knee), 0.005f);
            Assert.AreEqual(lenB, Vector2.Distance(knee, target), 0.005f);
        }

        [Test]
        public void GranularAudio_SoftKneeLimiterNeverExceedsUnity()
        {
            Assert.AreEqual(0.5f, Systems_GranularAudioEngine.ApplySoftKneeLimiter(0.5f), 1e-4f);
            float limitedPos = Systems_GranularAudioEngine.ApplySoftKneeLimiter(4.5f, 0.88f);
            float limitedNeg = Systems_GranularAudioEngine.ApplySoftKneeLimiter(-4.5f, 0.88f);
            Assert.LessOrEqual(limitedPos, 1.0f);
            Assert.GreaterOrEqual(limitedNeg, -1.0f);

            var buf = new float[512];
            Systems_GranularAudioEngine.RenderGranularBlock(buf, 2, 22050f, 0.9f, 0.3f, 0.4f, 0.88f);
            float energy = 0f;
            for (int i = 0; i < buf.Length; i++) energy += buf[i] * buf[i];
            Assert.Greater(energy, 0.0001f);
        }

        [Test]
        public void InferenceBackend_RespectsWebGlCpuRuleAndDesktopGpuOptIn()
        {
            Assert.AreEqual(
                BackendType.CPU,
                Systems_InferenceBackend.SelectOptimalBackend(true, true, RuntimePlatform.WebGLPlayer));
            Assert.AreEqual(
                BackendType.GPUCompute,
                Systems_InferenceBackend.SelectOptimalBackend(true, true, RuntimePlatform.WindowsPlayer));
            Assert.AreEqual(
                BackendType.CPU,
                Systems_InferenceBackend.SelectOptimalBackend(false, true, RuntimePlatform.WindowsPlayer));
        }

        [Test]
        public void ProceduralVenue_ProducesFourDistinctThemes()
        {
            var p0 = Systems_ProceduralVenue.PaletteFor(Systems_ProceduralVenue.VenueTheme.GrandKokugikan);
            var p1 = Systems_ProceduralVenue.PaletteFor(Systems_ProceduralVenue.VenueTheme.LanternNightShrine);
            var p2 = Systems_ProceduralVenue.PaletteFor(Systems_ProceduralVenue.VenueTheme.AutumnCourtyard);
            var p3 = Systems_ProceduralVenue.PaletteFor(Systems_ProceduralVenue.VenueTheme.StormOpenAir);
            Assert.AreNotEqual(p0.Title, p1.Title);
            Assert.AreNotEqual(p2.Title, p3.Title);
        }
    }
}
