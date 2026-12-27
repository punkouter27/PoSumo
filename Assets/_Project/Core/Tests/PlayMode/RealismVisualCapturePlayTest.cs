using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PoSumo.Tests
{
    /// Captures live SCN_SUMO gameplay screenshots at 1600x900 (landscape) and
    /// 450x800 (portrait) into POSUMO_CAPTURE_DIR when that env var is set.
    /// Does not write to disk during normal test runs and never modifies career.json.
    [Timeout(180000)]
    public sealed class RealismVisualCapturePlayTest
    {
        private const string ARENA = "SCN_SUMO";

        [UnityTest]
        public IEnumerator CaptureLandscapeAndPortraitLiveBout()
        {
            string outDir = Environment.GetEnvironmentVariable("POSUMO_CAPTURE_DIR");
            if (string.IsNullOrEmpty(outDir))
            {
                Assert.Pass("POSUMO_CAPTURE_DIR not set; skipping visual capture.");
                yield break;
            }

            Directory.CreateDirectory(outDir);
            yield return SceneManager.LoadSceneAsync(ARENA, LoadSceneMode.Single);
            yield return null;

            foreach (Systems_CareerRecorder recorder in UnityEngine.Object.FindObjectsByType<Systems_CareerRecorder>())
            {
                UnityEngine.Object.DestroyImmediate(recorder.gameObject);
            }

            // Wait for both fighters to build.
            float deadline = Time.realtimeSinceStartup + 60f;
            while (Time.realtimeSinceStartup < deadline)
            {
                Agent_Biped[] fighters = UnityEngine.Object.FindObjectsByType<Agent_Biped>();
                if (fighters.Length >= 2 && Array.TrueForAll(fighters, IsBuilt)) break;
                yield return null;
            }

            // Wait until the bout goes live (or 6s fallback) plus a short settle so
            // wrestlers, skinned meshes, top deck, cloth, and gyoji are all active.
            Systems_GameMatchManager mgr = UnityEngine.Object.FindAnyObjectByType<Systems_GameMatchManager>();
            float liveDeadline = Time.realtimeSinceStartup + 6f;
            while (mgr != null && !mgr.ScoringLive && Time.realtimeSinceStartup < liveDeadline)
            {
                yield return null;
            }
            float activeEnd = Time.realtimeSinceStartup + 1.2f;
            while (Time.realtimeSinceStartup < activeEnd)
            {
                yield return null;
            }

            Camera cam = Camera.main;
            Assert.IsNotNull(cam, "Camera.main must exist in SCN_SUMO");

            // Ensure Gyoji & ceremony visual objects are spawned even if countdown was skipped.
            Systems_TachiaiCeremony ceremony = UnityEngine.Object.FindAnyObjectByType<Systems_TachiaiCeremony>();
            if (ceremony != null)
            {
                var ensureMethod = typeof(Systems_TachiaiCeremony).GetMethod(
                    "EnsureGyojiAndSalt",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (ensureMethod != null) ensureMethod.Invoke(ceremony, null);
            }

            yield return CaptureCamera(cam, 1600, 900, Path.Combine(outDir, "arena_1600x900.png"));
            yield return CaptureCamera(cam, 450, 800, Path.Combine(outDir, "arena_450x800.png"));

            Assert.IsTrue(File.Exists(Path.Combine(outDir, "arena_1600x900.png")));
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "arena_450x800.png")));
        }

        [UnityTest]
        public IEnumerator CaptureAnimatedBoutSequences()
        {
            string gifDir = Environment.GetEnvironmentVariable("POSUMO_GIF_DIR");
            if (string.IsNullOrEmpty(gifDir))
            {
                Assert.Pass("POSUMO_GIF_DIR not set; skipping animated GIF sequence capture.");
                yield break;
            }

            string boutDir = Path.Combine(gifDir, "bout_frames");
            string xrayDir = Path.Combine(gifDir, "xray_frames");
            Directory.CreateDirectory(boutDir);
            Directory.CreateDirectory(xrayDir);

            yield return SceneManager.LoadSceneAsync(ARENA, LoadSceneMode.Single);
            yield return null;

            foreach (Systems_CareerRecorder recorder in UnityEngine.Object.FindObjectsByType<Systems_CareerRecorder>())
            {
                UnityEngine.Object.DestroyImmediate(recorder.gameObject);
            }

            float deadline = Time.realtimeSinceStartup + 60f;
            while (Time.realtimeSinceStartup < deadline)
            {
                Agent_Biped[] fighters = UnityEngine.Object.FindObjectsByType<Agent_Biped>();
                if (fighters.Length >= 2 && Array.TrueForAll(fighters, IsBuilt)) break;
                yield return null;
            }

            Systems_GameMatchManager mgr = UnityEngine.Object.FindAnyObjectByType<Systems_GameMatchManager>();
            float liveDeadline = Time.realtimeSinceStartup + 6f;
            while (mgr != null && !mgr.ScoringLive && Time.realtimeSinceStartup < liveDeadline)
            {
                yield return null;
            }
            for (int f = 0; f < 18; f++) yield return null;

            Systems_TachiaiCeremony ceremony = UnityEngine.Object.FindAnyObjectByType<Systems_TachiaiCeremony>();
            if (ceremony != null)
            {
                var ensureMethod = typeof(Systems_TachiaiCeremony).GetMethod(
                    "EnsureGyojiAndSalt",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (ensureMethod != null) ensureMethod.Invoke(ceremony, null);
            }

            Camera cam = Camera.main;
            Assert.IsNotNull(cam, "Camera.main must exist in SCN_SUMO");

            // Sequence A: 30 live action frames @ 800x450
            yield return CaptureSequence(cam, 800, 450, 30, 3, boutDir);

            // Crisp full-resolution reference shot for annotation
            yield return CaptureCamera(cam, 1600, 900, Path.Combine(gifDir, "raw_landscape_1600x900.png"));

            // Sequence B: 24 Biomechanics X-Ray frames @ 720x480 with force arrows & balance lines visible
            var xrayProp = typeof(Systems_BiomechXRay).GetProperty(
                "Visible",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public);
            var setVis = xrayProp != null ? xrayProp.GetSetMethod(true) : null;
            if (setVis != null) setVis.Invoke(null, new object[] { true });

            try
            {
                yield return CaptureSequence(cam, 720, 480, 24, 3, xrayDir);
            }
            finally
            {
                if (setVis != null) setVis.Invoke(null, new object[] { false });
            }

            Assert.IsTrue(File.Exists(Path.Combine(boutDir, "frame_00.png")));
            Assert.IsTrue(File.Exists(Path.Combine(xrayDir, "frame_00.png")));
            Assert.IsTrue(File.Exists(Path.Combine(gifDir, "raw_landscape_1600x900.png")));
        }

        private static IEnumerator CaptureSequence(Camera cam, int width, int height, int frameCount, int stepFrames, string outDir)
        {
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            RenderTexture prevActive = RenderTexture.active;
            RenderTexture prevTarget = cam.targetTexture;
            Rect prevRect = cam.rect;

            try
            {
                cam.rect = new Rect(0f, 0f, 1f, 1f);
                cam.targetTexture = rt;
                cam.aspect = width / (float)height;
                for (int w = 0; w < 6; w++) yield return null;

                for (int i = 0; i < frameCount; i++)
                {
                    for (int s = 0; s < stepFrames; s++) yield return null;
                    cam.Render();
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    tex.Apply();
                    File.WriteAllBytes(Path.Combine(outDir, $"frame_{i:00}.png"), tex.EncodeToPNG());
                }
            }
            finally
            {
                cam.targetTexture = prevTarget;
                cam.rect = prevRect;
                cam.ResetAspect();
                RenderTexture.active = prevActive;
                UnityEngine.Object.Destroy(rt);
                UnityEngine.Object.Destroy(tex);
            }
        }

        private static bool IsBuilt(Agent_Biped fighter)
        {
            Agent_BipedBody body = fighter.GetComponent<Agent_BipedBody>();
            return body != null && body.Joints != null && body.Joints.Length == Agent_BipedBody.JointCount;
        }

        private static IEnumerator CaptureCamera(Camera cam, int width, int height, string filePath)
        {
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            RenderTexture prevActive = RenderTexture.active;
            RenderTexture prevTarget = cam.targetTexture;
            Rect prevRect = cam.rect;

            try
            {
                cam.rect = new Rect(0f, 0f, 1f, 1f);
                cam.targetTexture = rt;
                cam.aspect = width / (float)height;
                // Wait ~0.6s so Systems_CameraFollow settles cleanly for this aspect ratio.
                for (int f = 0; f < 30; f++) yield return null;
                cam.Render();

                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                byte[] png = tex.EncodeToPNG();
                File.WriteAllBytes(filePath, png);
                Debug.Log($"[VisualCapture] Saved {filePath} ({png.Length} bytes)");
            }
            finally
            {
                cam.targetTexture = prevTarget;
                cam.rect = prevRect;
                cam.ResetAspect();
                RenderTexture.active = prevActive;
                UnityEngine.Object.Destroy(rt);
                UnityEngine.Object.Destroy(tex);
            }
        }
    }
}
