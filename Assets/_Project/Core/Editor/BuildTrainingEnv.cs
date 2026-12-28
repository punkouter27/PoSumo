using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace PoSumo.EditorTools
{
    /// Builds a headless Windows player containing exactly one training scene,
    /// for use as an `--env` target for mlagents-learn. Invoked via MCP
    /// script-execute; the MCP call times out while the build runs, so the
    /// result is reported through the "BUILD RESULT:" line in Logs/Editor.log.
    ///
    /// The build target platform must already be Windows Standalone — this is
    /// the editor's default here, and switching platforms mid-session costs a
    /// full reimport.
    public static class BuildTrainingEnv
    {
        private const string UNIFIED_TRAIN_SCENE = "Assets/_Project/Scenes/Training/SCN_TRAIN_MATT.unity";

        /// Unified Parameterized Training Env: single headless binary hosting the
        /// baseline training scene, parameterized at launch via `--env-args -posumoFighter <Name>`
        /// (Systems_TrainingFighter swaps character sheets and physics scales on load).
        [MenuItem("PoSumo/Build Unified Training Env")]
        public static void BuildUnified()
        {
            Build(UNIFIED_TRAIN_SCENE, "Builds/PoSumoTrainEnv/PoSumoTrainEnv.exe");
        }

        public static void BuildLinuxFromCommandLine()
        {
            string[] args = System.Environment.GetCommandLineArgs();
            int index = System.Array.IndexOf(args, "-posumoEnv");
            string name = index >= 0 && index + 1 < args.Length ? args[index + 1] : "PoSumoTrain";
            if (!System.IO.File.Exists(UNIFIED_TRAIN_SCENE))
            {
                Debug.LogError($"BUILD RESULT: Failed - no training scene {UNIFIED_TRAIN_SCENE}.");
                EditorApplication.Exit(1);
                return;
            }

            BuildSummary summary = Build(UNIFIED_TRAIN_SCENE, $"Builds/{name}Env-linux/{name}Env.x86_64", BuildTarget.StandaloneLinux64);
            EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64);
            EditorApplication.Exit(summary.result == BuildResult.Succeeded ? 0 : 1);
        }

        public static void Build(string scenePath, string outputPath)
        {
            Build(scenePath, outputPath, BuildTarget.StandaloneWindows64);
        }

        private static BuildSummary Build(string scenePath, string outputPath, BuildTarget target)
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogError("BUILD RESULT: Aborted — exit Play mode first.");
                return default;
            }

            var options = new BuildPlayerOptions
            {
                scenes = new[] { scenePath },
                locationPathName = outputPath,
                target = target,
                // Standard player, not the Server subtarget — the Dedicated
                // Server module is not installed. mlagents-learn runs these
                // with --no-graphics, which is what makes them headless.
                subtarget = (int)StandaloneBuildSubtarget.Player,
                // Development, NOT None. `Systems_Telemetry.Spawn` bails unless
                // `Debug.isDebugBuild || Application.isEditor`, so under
                // BuildOptions.None the endpoint never started in a training env —
                // which is the ONLY place it is useful. Its port walk from 8787
                // exists specifically so 4-8 concurrent envs each get a socket, and
                // that code could never once have run. `Systems_Log.Info` is gated
                // on DEBUG (a development player) for the same reason: a headless env should
                // still be able to say what it is doing.
                //
                // The cost is a slightly larger player and the profiler being
                // available. Neither matters for a process that mlagents-learn runs
                // with --no-graphics and throws away.
                options = BuildOptions.Development,
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;
            Debug.Log($"BUILD RESULT: {summary.result} | errors={summary.totalErrors} | " +
                      $"size={summary.totalSize / (1024 * 1024)}MB | " +
                      $"time={summary.totalTime.TotalMinutes:F1}min | {outputPath}");
            return summary;
        }
    }
}
