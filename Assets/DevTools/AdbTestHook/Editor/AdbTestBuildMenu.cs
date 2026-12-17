using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace StreamVideo.DevTools.Editor
{
    /// <summary>
    /// Development players of the UI Toolkit sample for the call-recovery device runs in
    /// <c>docs/specs/2026-12-16-android-adb-call-recovery-stress.md</c>.
    /// The player defines are added for the build only. The project's defines are restored afterwards.
    /// </summary>
    internal static class AdbTestBuildMenu
    {
        // Next to the SDK's Tools/Stream define toggles. StreamVideoLowLevelClient.MenuPrefix is internal to the SDK.
        private const string MenuPath = "Tools/Stream/ADB Test/";
        private const string DialogTitle = "ADB test build";

        // VideoChatUIToolkit.unity. The hook binds to its VideoChatApp.
        private const string SceneGuid = "36242caf18524354bbb757851eecfb33";

        private const string OutputRoot = "Builds/AdbTest";

        [MenuItem(MenuPath + "Build Android development player")]
        private static void BuildAndroid()
            => Build(BuildTarget.Android, BuildTargetGroup.Android, OutputRoot + "/Android/stream-video-adbtest.apk",
                "STREAM_VIDEO_ADB_TEST_HOOK", "STREAM_DEBUG_ENABLED", "STREAM_VIDEO_BACKGROUND_AUDIO");

        [MenuItem(MenuPath + "Build iOS development player (Xcode project)")]
        private static void BuildIOS()
            => Build(BuildTarget.iOS, BuildTargetGroup.iOS, OutputRoot + "/iOS",
                "STREAM_VIDEO_ADB_TEST_HOOK", "STREAM_DEBUG_ENABLED");

        private static void Build(BuildTarget target, BuildTargetGroup group, string outputPath, params string[] defines)
        {
            var scenePath = AssetDatabase.GUIDToAssetPath(SceneGuid);
            if (string.IsNullOrEmpty(scenePath) || !File.Exists(scenePath))
            {
                EditorUtility.DisplayDialog(DialogTitle,
                    "The Video Chat UI Toolkit sample scene was not found. Import the sample first.", "OK");
                return;
            }

            if (EditorUserBuildSettings.activeBuildTarget != target)
            {
                if (!EditorUtility.DisplayDialog(DialogTitle,
                        $"The active platform is {EditorUserBuildSettings.activeBuildTarget}. Switch to {target} and build?",
                        "Switch and build", "Cancel"))
                {
                    return;
                }

                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(group, target))
                {
                    Debug.LogError($"[{nameof(AdbTestBuildMenu)}] Could not switch the active platform to {target}.");
                    return;
                }
            }

            var namedTarget = NamedBuildTarget.FromBuildTargetGroup(group);
            var originalDefines = PlayerSettings.GetScriptingDefineSymbols(namedTarget);
            var buildDefines = originalDefines.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(define => define.Trim())
                .Concat(defines)
                .Distinct()
                .ToArray();

            try
            {
                // Asmdef define constraints are evaluated against the player defines, so the hook is set there for the build.
                PlayerSettings.SetScriptingDefineSymbols(namedTarget, string.Join(";", buildDefines));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath)));

                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { scenePath },
                    locationPathName = outputPath,
                    target = target,
                    targetGroup = group,
                    options = BuildOptions.Development,
                });

                var summary = report.summary;
                if (summary.result != BuildResult.Succeeded)
                {
                    Debug.LogError(
                        $"[{nameof(AdbTestBuildMenu)}] {target} build {summary.result} with {summary.totalErrors} errors.");
                    return;
                }

                Debug.Log($"[{nameof(AdbTestBuildMenu)}] {target} development build with " +
                          $"`{string.Join(";", defines)}` written to `{Path.GetFullPath(outputPath)}`.");
                EditorUtility.RevealInFinder(outputPath);
            }
            finally
            {
                PlayerSettings.SetScriptingDefineSymbols(namedTarget, originalDefines);
            }
        }
    }
}
