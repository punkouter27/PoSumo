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
        // One entry per surviving training scene, named <Name>Env to match the
        // scene it builds. Env builds are disposable — they are gitignored and
        // rebuilt from here, so retired ones are deleted rather than kept.
        [MenuItem("PoSumo/Build Nick Training Env")]
        public static void BuildNick()
        {
            Build("Assets/_Project/Scenes/Training/SCN_TRAIN_NICK.unity", "Builds/NickEnv/NickEnv.exe");
        }

        [MenuItem("PoSumo/Build Kim Training Env")]
        public static void BuildKim()
        {
            Build("Assets/_Project/Scenes/Training/SCN_TRAIN_KIM.unity", "Builds/KimEnv/KimEnv.exe");
        }

        [MenuItem("PoSumo/Build Matt Training Env")]
        public static void BuildMatt()
        {
            Build("Assets/_Project/Scenes/Training/SCN_TRAIN_MATT.unity", "Builds/MattEnv/MattEnv.exe");
        }

        // Menu label, method and output path follow the FIGHTER (Grandma); the
        // scene was renamed off its legacy STANDARD spelling on 2026-09-22 and
        // is now SCN_TRAIN_GRANDMA, matching every doc and diagram. The output
        // path is the one that matters for
        // training: Start-StaminaExtension.ps1 derives `Builds/<Name>Env` from
        // the fighter name and fails if the exe is not where it predicts.
        [MenuItem("PoSumo/Build Grandma Training Env")]
        public static void BuildGrandma()
        {
            Build("Assets/_Project/Scenes/Training/SCN_TRAIN_GRANDMA.unity", "Builds/GrandmaEnv/GrandmaEnv.exe");
        }

        /// #12 Unified Parameterized Training Env: single headless binary hosting the
        /// baseline training scene, parameterized at launch via `--env-args -posumoFighter <Name>`
        /// (Systems_TrainingFighter swaps character sheets and physics scales on load).
        /// Cuts env build time by 75% (1 build instead of 4 donor builds).
        [MenuItem("PoSumo/Build Unified Training Env")]
        public static void BuildUnified()
        {
            Build("Assets/_Project/Scenes/Training/SCN_TRAIN_MATT.unity", "Builds/PoSumoTrainEnv/PoSumoTrainEnv.exe");
        }

        // The walk-school and recover-school env entries are gone. Walking is
        // trained inside each fighter's unified scene now — a lane of walk-mode
        // agents sharing the fighter's behavior name — so there is one env per
        // fighter covering both tasks, not one per task per fighter.

        // Linux headless env for cloud training (cloud-train.ps1). Batch mode only:
        //   Unity.exe -batchmode -quit -projectPath . -executeMethod
        //     PoSumo.EditorTools.BuildTrainingEnv.BuildLinuxFromCommandLine -posumoEnv Matt
        // builds SCN_TRAIN_<NAME> to Builds/<Name>Env-linux/<Name>Env.x86_64, then switches the
        // active target back to Windows so the Windows env builds above keep working (they assume
        // it). Needs the "Linux Build Support (Mono)" editor module.
        public static void BuildLinuxFromCommandLine()
        {
            string[] args = System.Environment.GetCommandLineArgs();
            int index = System.Array.IndexOf(args, "-posumoEnv");
            if (index < 0 || index + 1 >= args.Length)
            {
                Debug.LogError("BUILD RESULT: Failed - pass -posumoEnv <Name> (Matt, Kim, Nick, Grandma).");
                EditorApplication.Exit(1);
                return;
            }

            string name = args[index + 1];
            string scenePath = $"Assets/_Project/Scenes/Training/SCN_TRAIN_{name.ToUpperInvariant()}.unity";
            if (!System.IO.File.Exists(scenePath))
            {
                Debug.LogError($"BUILD RESULT: Failed - no training scene {scenePath}.");
                EditorApplication.Exit(1);
                return;
            }

            BuildSummary summary = Build(scenePath, $"Builds/{name}Env-linux/{name}Env.x86_64", BuildTarget.StandaloneLinux64);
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
