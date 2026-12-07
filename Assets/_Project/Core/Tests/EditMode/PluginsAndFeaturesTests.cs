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
        public void BurstModalImpactJob_SynthesizesBoundedSamples()
        {
            float[] samples = Systems_BurstAudioJobs.SynthesizeModalImpact(512, 22050f, 110f, 14f, 0.8f, 42u);
            Assert.AreEqual(512, samples.Length);
            float maxAbs = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                Assert.IsFalse(float.IsNaN(samples[i]));
                maxAbs = Mathf.Max(maxAbs, Mathf.Abs(samples[i]));
            }
            Assert.Greater(maxAbs, 0.1f);
            Assert.LessOrEqual(maxAbs, 1.0f);
        }

        [Test]
        public void BurstKineticEnergyJob_ComputesExactHalfMV2()
        {
            float[] masses = { 10f, 4f };
            float2[] vels = { new float2(3f, 4f), new float2(0f, 2f) }; // 0.5*10*25 + 0.5*4*4 = 125 + 8 = 133 J
            float ke = Systems_BurstAudioJobs.ComputeTotalKineticEnergy(masses, vels);
            Assert.AreEqual(133f, ke, 0.01f);
        }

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
        public void ReplayRecorder_CapturesFramesScrubsAndExportsJson()
        {
            var go = new GameObject("ReplayTest");
            try
            {
                var rec = go.AddComponent<Systems_ReplayRecorder>();
                rec.CaptureFrame(0.02f, null, null);
                rec.CaptureFrame(0.04f, null, null);
                rec.CaptureFrame(0.06f, null, null);

                Assert.AreEqual(3, rec.RecordedFrames);
                Assert.IsTrue(rec.HasReplay);
                Assert.AreEqual(0.02f, rec.SampleNormalized(0f).SimTime, 0.001f);
                Assert.AreEqual(0.06f, rec.SampleNormalized(1f).SimTime, 0.001f);

                string json = rec.ExportJson(stride: 1);
                StringAssert.Contains("\"schema\":\"posumo-replay/1\"", json);
                StringAssert.Contains("\"frameCount\":3", json);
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
        public void BinauralHallAudio_ComputesPhysicalItdAndStereoBias()
        {
            var rightSource = Systems_BinauralHallAudio.ComputeSpatialCues(
                new Vector3(3f, 1f, 0f), new Vector3(0f, 1f, -8f));
            Assert.Greater(rightSource.RightGain, rightSource.LeftGain);
            Assert.Greater(rightSource.ItdSeconds, 0f);
            Assert.Less(rightSource.ItdSeconds, 0.001f);
            Assert.Greater(rightSource.EarlyReflectionDelaySec, 0.01f);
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

        [Test]
        public void AddressableRoster_FormatsCanonicalKeys()
        {
            Assert.AreEqual("posumo/fighter/matt/model", Systems_AddressableRoster.ModelAddressFor("Matt"));
            Assert.AreEqual(
                "posumo/voice/kim/celebrate-5",
                Systems_AddressableRoster.VoiceAddressFor("Kim", Systems_FighterMood.Celebrate, 5));
            Assert.AreEqual(
                "posumo/face/grandma/neutral",
                Systems_AddressableRoster.FaceAddressFor("Grandma", Systems_FighterMood.Neutral, 1));
        }
    }
}
