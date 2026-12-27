using NUnit.Framework;
using UnityEngine;

namespace PoSumo.Tests.EditMode
{
    /// Pins the contract between Systems_BloodDrips (C#) and PoSumo/BloodWound
    /// (HLSL): every wound's state rides in an 8-bit renderer colour, and C# drops
    /// a particle from the tip the shader draws. If the encoding drifts, runs
    /// point the wrong way or drops fall from empty air — with no error anywhere.
    public sealed class BloodDripsTests
    {
        /// What the shader actually receives for a renderer colour: in a Linear
        /// project Unity converts rgb sRGB -> linear (alpha untouched), and the
        /// batched path then carries it as 8-bit vertex colour.
        private static Color ToShader(Color rendererColour)
        {
            Color seen = rendererColour;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
            {
                seen = new Color(Mathf.GammaToLinearSpace(seen.r), Mathf.GammaToLinearSpace(seen.g),
                                 Mathf.GammaToLinearSpace(seen.b), seen.a);
            }
            Color32 bytes = seen;
            return bytes;
        }

        [Test]
        public void Encode_SurvivesColourSpaceAndEightBitColour()
        {
            for (int seed = 0; seed < Systems_BloodDrips.SEED_COUNT; seed += 7)
            {
                for (int streams = 0; streams <= Systems_BloodDrips.MAX_STREAMS; streams++)
                {
                    Vector2 down = new Vector2(0.3f, -1f).normalized;
                    Color sent = Systems_BloodDrips.Encode(3f, down, seed, streams, 0.6f);
                    Systems_BloodDrips.Decode(ToShader(sent), out float age, out Vector2 dir,
                                              out int seedOut, out int streamsOut, out float strength);

                    Assert.AreEqual(seed, seedOut, "seed");
                    Assert.AreEqual(streams, streamsOut, "streams");
                    Assert.AreEqual(3f, age, 0.25f, "age near 3 s");
                    Assert.Greater(Vector2.Dot(dir, down), 0.999f, "run direction");
                    Assert.AreEqual(0.6f, strength, 1f / 255f, "strength");
                }
            }
        }

        [Test]
        public void Age_IsFinestWhileTheRunIsStillGrowing()
        {
            // sqrt encoding: the step between representable ages must be small at
            // 1 s (runs are visibly growing) and may be coarse at 40 s (dry).
            float step1 = AgeStep(1f);
            float step40 = AgeStep(40f);
            Assert.Less(step1, 0.1f);
            Assert.Greater(step40, step1);
        }

        private static float AgeStep(float age)
        {
            float r = Mathf.Sqrt(age / Systems_BloodDrips.AGE_RANGE);
            float next = r + 1f / 255f;
            return next * next * Systems_BloodDrips.AGE_RANGE - age;
        }

        [Test]
        public void Streams_StayInsideTheirQuad()
        {
            for (int seed = 0; seed < Systems_BloodDrips.SEED_COUNT; seed++)
            {
                for (int k = 0; k < Systems_BloodDrips.MAX_STREAMS; k++)
                {
                    Systems_BloodDrips.Stream stream = Systems_BloodDrips.StreamAt(seed, k);
                    // Full run plus a fully swollen bead (1.6 x width) must fit
                    // inside the half-quad, or the shader clips the tip mid-drop.
                    float reach = stream.start + stream.maxLength + stream.width * 1.6f;
                    Assert.Less(reach, 0.5f, $"seed {seed} stream {k} reaches {reach}");
                    Assert.Less(Mathf.Abs(stream.lateral), Systems_BloodDrips.STREAMED_WOUND_RADIUS);
                }
            }
        }

        [Test]
        public void Drops_StartAfterTheRunAndSlowDown()
        {
            Systems_BloodDrips.Stream stream = Systems_BloodDrips.StreamAt(11, 0);
            Assert.AreEqual(0f, Systems_BloodDrips.DropProgress(stream, stream.tau), "no drop while still running");

            int previous = 0;
            float previousGap = 0f;
            float lastDropAt = 0f;
            for (float age = 0f; age < Systems_BloodDrips.WET_SECONDS + 5f; age += 0.01f)
            {
                int drops = Mathf.FloorToInt(Systems_BloodDrips.DropProgress(stream, age));
                if (drops > previous)
                {
                    float gap = age - lastDropAt;
                    if (previous >= 2)
                    {
                        Assert.GreaterOrEqual(gap, previousGap - 0.02f, "drops slow down like a clotting cut");
                    }
                    previousGap = gap;
                    lastDropAt = age;
                    previous = drops;
                }
            }
            Assert.That(previous, Is.InRange(3, 12), "a run lets go a handful of drops, then stops");
        }

        [Test]
        public void ArterialPressure_PulsesAndDecays()
        {
            const float duration = 20f;
            // Peak of the first beat beats the trough before the second.
            float systole = Systems_BloodJets.Pressure(0f, duration);
            float diastole = Systems_BloodJets.Pressure(0.55f, duration);
            Assert.Greater(systole, diastole * 1.5f, "a heartbeat, not a steady pour");
            // A late beat is far weaker than the first.
            Assert.Less(Systems_BloodJets.Pressure(15f, duration), systole * 0.3f);
            Assert.AreEqual(0f, Systems_BloodJets.Pressure(duration, duration), 1e-5f);
        }

        [Test]
        public void BloodAndBodyShaders_CompileAndExposeExpectedProperties()
        {
            Shader wound = Shader.Find("PoSumo/BloodWound");
            Shader droplet = Shader.Find("PoSumo/BloodDroplet");
            Shader stream = Shader.Find("PoSumo/BloodStream");
            Shader bodyLit = Shader.Find("PoSumo/BodyLit");

            Assert.IsNotNull(wound, "PoSumo/BloodWound missing");
            Assert.IsNotNull(droplet, "PoSumo/BloodDroplet missing");
            Assert.IsNotNull(stream, "PoSumo/BloodStream missing");
            Assert.IsNotNull(bodyLit, "PoSumo/BodyLit missing");

            Assert.IsTrue(wound.isSupported, "PoSumo/BloodWound unsupported");
            Assert.IsTrue(droplet.isSupported, "PoSumo/BloodDroplet unsupported");
            Assert.IsTrue(stream.isSupported, "PoSumo/BloodStream unsupported");
            Assert.IsTrue(bodyLit.isSupported, "PoSumo/BodyLit unsupported");

            var woundMat = new Material(wound);
            var bodyMat = new Material(bodyLit);
            try
            {
                Assert.IsTrue(woundMat.HasProperty("_ThinColor"), "_ThinColor missing");
                Assert.IsTrue(woundMat.HasProperty("_CoreColor"), "_CoreColor missing");
                Assert.IsTrue(woundMat.HasProperty("_HaloColor"), "_HaloColor missing");
                Assert.IsTrue(bodyMat.HasProperty("_BloodStain"), "_BloodStain missing");
            }
            finally
            {
                Object.DestroyImmediate(woundMat);
                Object.DestroyImmediate(bodyMat);
            }
        }

        [Test]
        public void BodyPartMasks_HaveDisjointCustomSortingRanges()
        {
            var go = new GameObject("TestFighter_BloodMasks");
            try
            {
                var body = go.AddComponent<Agent_BipedBody>();
                var awake = typeof(Agent_BipedBody).GetMethod(
                    "Awake",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.IsNotNull(awake);
                awake.Invoke(body, null);

                Assert.IsNotNull(body.ArtMasks);
                Assert.AreEqual(body.ArtRenderers.Length, body.ArtMasks.Length);
                for (int i = 0; i < body.ArtMasks.Length; i++)
                {
                    SpriteMask m = body.ArtMasks[i];
                    SpriteRenderer r = body.ArtRenderers[i];
                    Assert.IsNotNull(m, $"ArtMasks[{i}] null");
                    Assert.IsTrue(m.isCustomRangeActive, $"ArtMasks[{i}] custom range off");
                    Assert.AreEqual(r.sortingOrder, m.backSortingOrder, $"ArtMasks[{i}] back mismatch");
                    Assert.AreEqual(r.sortingOrder + 1, m.frontSortingOrder, $"ArtMasks[{i}] front mismatch");
                }

                Assert.IsNotNull(body.HeadMask);
                Assert.IsTrue(body.HeadMask.isCustomRangeActive, "HeadMask custom range off");
                Assert.AreEqual(body.HeadRenderer.sortingOrder, body.HeadMask.backSortingOrder);
                Assert.AreEqual(body.HeadRenderer.sortingOrder + 1, body.HeadMask.frontSortingOrder);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
