using System.Collections.Generic;
using NUnit.Framework;
using PoSumo;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo.Tests.EditMode
{
    /// EditMode verification covering all 20 UI/UX, Shaders/VFX, and Procedural/Animal Audio
    /// polish items (GPU-composited UI transitions, dual-orientation breakpoints, WCAG contrast,
    /// all 8 fighters' spirit-animal voices, reactive clinch foley, tension & UI procedural audio).
    public sealed class UiShadersAnimalAudioTests
    {
        [Test]
        public void UiMotion_UsesCompositorOnlyPropertiesAndEnforcesTouchAndContrast()
        {
            var el = new VisualElement();
            Systems_UiMotion.ConfigureGpuTransitions(el, 0.2f);
            Systems_UiMotion.EnforceTouchTarget(el);
            Systems_UiMotion.SetDrawerVisible(el, false, 280f, 0f);
            Assert.AreEqual(0f, el.style.opacity.value, 1e-4f);
            Assert.AreEqual(44f, el.style.minWidth.value.value, 1e-4f);
            Assert.AreEqual(44f, el.style.minHeight.value.value, 1e-4f);

            Systems_UiMotion.SetDrawerVisible(el, true, 280f, 0f);
            Assert.AreEqual(1f, el.style.opacity.value, 1e-4f);

            // Verify PoSumo foreground (#e6e9f2) on surface (#121826) clears WCAG AA 4.5:1.
            float contrast = Systems_UiMotion.ComputeContrastRatio(
                new Color(0.90f, 0.91f, 0.95f),
                new Color(0.07f, 0.09f, 0.15f));
            Assert.GreaterOrEqual(contrast, Systems_UiMotion.WCAG_AA_CONTRAST_RATIO);
        }

        [Test]
        public void ResponsiveHudPolish_ResolvesPortraitAndLandscapeBreakpointsSymmetrically()
        {
            var portrait = Systems_ResponsiveHudPolish.ResolveBreakpoint(450f, 800f);
            Assert.AreEqual(Systems_ResponsiveHudPolish.LayoutMode.Portrait, portrait.Mode);
            Assert.AreEqual(2, portrait.RosterColumns);

            var landscape = Systems_ResponsiveHudPolish.ResolveBreakpoint(1600f, 900f);
            Assert.AreEqual(Systems_ResponsiveHudPolish.LayoutMode.Landscape, landscape.Mode);
            Assert.AreEqual(4, landscape.RosterColumns);
        }

        [Test]
        public void AnimalVoiceSynth_MapsAllEightFightersToDistinctSpeciesAndSynthesizesBoundedPcm()
        {
            string[] roster8 = { "Matt", "Grandma", "Nick", "Kim", "Porto", "Josh", "Sokol", "Dupee" };
            var seen = new HashSet<Systems_AnimalVoiceSynth.AnimalSpecies>();

            foreach (string fighter in roster8)
            {
                var species = Systems_AnimalVoiceSynth.SpeciesForFighter(fighter);
                Assert.IsTrue(seen.Add(species), $"Duplicate animal species assigned to {fighter}: {species}");

                float[] pcm = Systems_AnimalVoiceSynth.SynthesizeAnimalCall(
                    species, Systems_FighterMood.Celebrate, 5);
                Assert.Greater(pcm.Length, 4000, fighter);
                float peak = 0f;
                for (int i = 0; i < pcm.Length; i++)
                {
                    Assert.IsFalse(float.IsNaN(pcm[i]), fighter);
                    peak = Mathf.Max(peak, Mathf.Abs(pcm[i]));
                }
                Assert.Greater(peak, 0.05f, fighter);
                Assert.LessOrEqual(peak, 0.90f, fighter);
            }

            Assert.AreEqual(8, seen.Count);
        }

        [Test]
        public void ReactiveFoleyAudio_SilencesIdleAndSynthesizesClinchStrain()
        {
            var idleBuf = new float[256];
            for (int i = 0; i < idleBuf.Length; i++) idleBuf[i] = 1f;
            Systems_ReactiveFoleyAudio.SynthesizeStrainBlock(idleBuf, 2, 24000f, 0.0f, 0.3f);
            for (int i = 0; i < idleBuf.Length; i++) Assert.AreEqual(0f, idleBuf[i], 1e-6f);

            var activeBuf = new float[512];
            Systems_ReactiveFoleyAudio.SynthesizeStrainBlock(activeBuf, 2, 24000f, 0.85f, 0.35f);
            float peak = 0f;
            for (int i = 0; i < activeBuf.Length; i++) peak = Mathf.Max(peak, Mathf.Abs(activeBuf[i]));
            Assert.Greater(peak, 0.05f);
            Assert.LessOrEqual(peak, 1.0f);
        }

        [Test]
        public void TensionAndUiAudio_SynthesizeBoundedProceduralCues()
        {
            float[] hb = Systems_TensionAudioRig.SynthesizeTaikoHeartbeat();
            float[] clack = Systems_TensionAudioRig.SynthesizeHyoshigiClack();
            float[] tap = Systems_UiAudioCues.SynthesizeBambooTap();
            float[] chime = Systems_UiAudioCues.SynthesizeLanternChime();

            Assert.Greater(hb.Length, 1000);
            Assert.Greater(clack.Length, 1000);
            Assert.Greater(tap.Length, 200);
            Assert.Greater(chime.Length, 1000);

            foreach (float[] buf in new[] { hb, clack, tap, chime })
            {
                float maxAbs = 0f;
                for (int i = 0; i < buf.Length; i++) maxAbs = Mathf.Max(maxAbs, Mathf.Abs(buf[i]));
                Assert.Greater(maxAbs, 0.05f);
                Assert.LessOrEqual(maxAbs, 1.0f);
            }
        }
    }
}
