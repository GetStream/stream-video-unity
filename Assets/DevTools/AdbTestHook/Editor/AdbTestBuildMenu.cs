using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace StreamVideo.DevTools.Editor
{
    /// <summary>
    /// Development players of the UI Toolkit sample for the call-recovery device runs in
    /// <c>docs/specs/2026-12-16-android-adb-call-recovery-stress.md</c>.
    /// Player defines and the Android player settings are applied for the build only and restored afterwards.
    /// iOS automatic signing is left on. Turning it back off stores the Unity 6 value that ignores the Xcode default.
    /// </summary>
    internal static class AdbTestBuildMenu
    {
        // Next to the SDK's Tools/Stream define toggles. StreamVideoLowLevelClient.MenuPrefix is internal to the SDK.
        private const string MenuPath = "Tools/Stream/ADB Test/";
        private const string DialogTitle = "ADB test build";

        // VideoChatUIToolkit.unity. The hook binds to its VideoChatApp.
        private const string SceneGuid = "36242caf18524354bbb757851eecfb33";

        private const string OutputRoot = "Builds/AdbTest";

        [MenuItem(MenuPath + "Build and Run Android development player")]
        private static void BuildAndRunAndroid()
        {
            var buildAppBundle = EditorUserBuildSettings.buildAppBundle;
            var exportProject = EditorUserBuildSettings.exportAsGoogleAndroidProject;
            try
            {
                // Build and Run can only install an APK, not an app bundle or an exported Gradle project.
                EditorUserBuildSettings.buildAppBundle = false;
                EditorUserBuildSettings.exportAsGoogleAndroidProject = false;

                // Installs and launches on the device chosen as Run Device in Build Settings.
                Build(BuildTarget.Android, BuildTargetGroup.Android,
                    OutputRoot + "/Android/stream-video-adbtest.apk", BuildOptions.AutoRunPlayer,
                    "STREAM_VIDEO_ADB_TEST_HOOK", "STREAM_DEBUG_ENABLED", "STREAM_VIDEO_BACKGROUND_AUDIO");
            }
            finally
            {
                EditorUserBuildSettings.buildAppBundle = buildAppBundle;
                EditorUserBuildSettings.exportAsGoogleAndroidProject = exportProject;
            }
        }

        [MenuItem(MenuPath + "Build iOS development player and open Xcode")]
        private static void BuildIOS()
        {
            // The getter also returns the team from Preferences > Xcode Default Settings when Player Settings
            // leave it empty. The team is not stored here because this repository is public.
            var teamId = PlayerSettings.iOS.appleDeveloperTeamID;
            if (string.IsNullOrEmpty(teamId) && !EditorUtility.DisplayDialog(DialogTitle,
                    "No Signing Team ID is set in Player Settings > iOS, or in Preferences > External Tools > " +
                    "Xcode Default Settings. Set one to have the Xcode project signed automatically, " +
                    "or choose a team in Xcode before running.",
                    "Build anyway", "Cancel"))
            {
                return;
            }

            // Unity 6 stores this as 0 (follow the Xcode default), 1 (automatic), or 2 (off).
            // Assigning false writes 2, which turns automatic signing off for the next build.
            // Leave it on so the exported project keeps ProvisioningStyle = Automatic.
            if (!string.IsNullOrEmpty(teamId))
            {
                PlayerSettings.iOS.appleEnableAutomaticSigning = true;
            }

            var outputPath = OutputRoot + "/iOS";
            if (Build(BuildTarget.iOS, BuildTargetGroup.iOS, outputPath, BuildOptions.None,
                    "STREAM_VIDEO_ADB_TEST_HOOK", "STREAM_DEBUG_ENABLED"))
            {
                OpenInXcode(outputPath);
            }
        }

        private static bool Build(BuildTarget target, BuildTargetGroup group, string outputPath,
            BuildOptions extraOptions, params string[] defines)
        {
            var scenePath = AssetDatabase.GUIDToAssetPath(SceneGuid);
            if (string.IsNullOrEmpty(scenePath) || !File.Exists(scenePath))
            {
                EditorUtility.DisplayDialog(DialogTitle,
                    "The Video Chat UI Toolkit sample scene was not found. Import the sample first.", "OK");
                return false;
            }

            if (EditorUserBuildSettings.activeBuildTarget != target)
            {
                if (!EditorUtility.DisplayDialog(DialogTitle,
                        $"The active platform is {EditorUserBuildSettings.activeBuildTarget}. Switch to {target} and build?",
                        "Switch and build", "Cancel"))
                {
                    return false;
                }

                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(group, target))
                {
                    Debug.LogError($"[{nameof(AdbTestBuildMenu)}] Could not switch the active platform to {target}.");
                    return false;
                }
            }

            var namedTarget = NamedBuildTarget.FromBuildTargetGroup(group);
            var originalDefines = PlayerSettings.GetScriptingDefineSymbols(namedTarget);
            var buildDefines = originalDefines.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(define => define.Trim())
                .Concat(defines)
                .Distinct()
                .ToArray();

            // Unity fails the Android build when no CPU architecture is selected. The WebRTC library is ARM64.
            var originalScriptingBackend = target == BuildTarget.Android
                ? PlayerSettings.GetScriptingBackend(namedTarget)
                : (ScriptingImplementation?)null;
            var originalAndroidArchitectures = target == BuildTarget.Android
                ? PlayerSettings.Android.targetArchitectures
                : (AndroidArchitecture?)null;
            var originalUseDefaultGraphicsApis = target == BuildTarget.Android
                ? PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.Android)
                : (bool?)null;
            var originalGraphicsApis = target == BuildTarget.Android
                ? PlayerSettings.GetGraphicsAPIs(BuildTarget.Android)
                : null;

            try
            {
                // Asmdef define constraints are evaluated against the player defines, so the hook is set there for the build.
                PlayerSettings.SetScriptingDefineSymbols(namedTarget, string.Join(";", buildDefines));
                if (target == BuildTarget.Android)
                {
                    PlayerSettings.SetScriptingBackend(namedTarget, ScriptingImplementation.IL2CPP);
                    PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;

                    // With Vulkan the published video stalls after the first frame on some devices (Samsung A35, Mali-G68)
                    PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
                    PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
                }

                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath)));

                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { scenePath },
                    locationPathName = outputPath,
                    target = target,
                    targetGroup = group,
                    options = BuildOptions.Development | extraOptions,
                });

                var summary = report.summary;
                if (summary.result != BuildResult.Succeeded)
                {
                    Debug.LogError(
                        $"[{nameof(AdbTestBuildMenu)}] {target} build {summary.result} with {summary.totalErrors} errors.");
                    return false;
                }

                Debug.Log($"[{nameof(AdbTestBuildMenu)}] {target} development build with " +
                          $"`{string.Join(";", defines)}` written to `{Path.GetFullPath(outputPath)}`.");
                return true;
            }
            finally
            {
                PlayerSettings.SetScriptingDefineSymbols(namedTarget, originalDefines);
                if (originalScriptingBackend.HasValue)
                {
                    PlayerSettings.SetScriptingBackend(namedTarget, originalScriptingBackend.Value);
                }

                if (originalAndroidArchitectures.HasValue)
                {
                    PlayerSettings.Android.targetArchitectures = originalAndroidArchitectures.Value;
                }

                if (originalGraphicsApis != null)
                {
                    PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, originalGraphicsApis);
                }

                if (originalUseDefaultGraphicsApis.HasValue)
                {
                    PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, originalUseDefaultGraphicsApis.Value);
                }
            }
        }

        private static void OpenInXcode(string outputPath)
        {
            var xcodeProject = Path.Combine(Path.GetFullPath(outputPath), "Unity-iPhone.xcodeproj");
            if (Application.platform != RuntimePlatform.OSXEditor || !Directory.Exists(xcodeProject))
            {
                EditorUtility.RevealInFinder(outputPath);
                return;
            }

            try
            {
                Process.Start("open", $"-a Xcode \"{xcodeProject}\"");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[{nameof(AdbTestBuildMenu)}] Could not open Xcode: {exception.Message}");
                EditorUtility.RevealInFinder(outputPath);
            }
        }
    }
}
