using System;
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
    /// Development player builds of the UI Toolkit sample for the call-recovery device runs in
    /// <c>docs/specs/2026-12-16-android-adb-call-recovery-stress.md</c>.
    /// The menu items live in the local Stream Builder Tools package, prefixed with [ADB].
    /// Player defines and the Android player settings are applied for the build only and restored afterwards.
    /// The caller switches the active platform and asks any questions before <see cref="BuildIosDevelopmentPlayer"/>
    /// or <see cref="BuildAndroidDevelopmentPlayer"/>.
    /// </summary>
    public static class AdbTestBuildMenu
    {
        public const string IosOutputPath = "Builds/AdbTest/iOS";
        public const string AndroidApkPath = "Builds/AdbTest/Android/stream-video-adbtest.apk";

        // VideoChatUIToolkit.unity. The hook binds to its VideoChatApp.
        private const string SceneGuid = "36242caf18524354bbb757851eecfb33";

        public static bool TryGetSampleScenePath(out string scenePath)
        {
            scenePath = AssetDatabase.GUIDToAssetPath(SceneGuid);
            return !string.IsNullOrEmpty(scenePath) && File.Exists(scenePath);
        }

        public static bool BuildIosDevelopmentPlayer()
        {
            return Build(BuildTarget.iOS, BuildTargetGroup.iOS, IosOutputPath, BuildOptions.None,
                "STREAM_VIDEO_ADB_TEST_HOOK", "STREAM_DEBUG_ENABLED");
        }

        public static bool BuildAndroidDevelopmentPlayer()
        {
            var buildAppBundle = EditorUserBuildSettings.buildAppBundle;
            var exportProject = EditorUserBuildSettings.exportAsGoogleAndroidProject;
            try
            {
                // An APK can be installed with adb. An app bundle or an exported Gradle project cannot.
                EditorUserBuildSettings.buildAppBundle = false;
                EditorUserBuildSettings.exportAsGoogleAndroidProject = false;
                return Build(BuildTarget.Android, BuildTargetGroup.Android, AndroidApkPath, BuildOptions.None,
                    "STREAM_VIDEO_ADB_TEST_HOOK", "STREAM_DEBUG_ENABLED", "STREAM_VIDEO_BACKGROUND_AUDIO");
            }
            finally
            {
                EditorUserBuildSettings.buildAppBundle = buildAppBundle;
                EditorUserBuildSettings.exportAsGoogleAndroidProject = exportProject;
            }
        }

        public static void OpenInXcode(string outputPath)
        {
            var xcodeProject = Path.Combine(Path.GetFullPath(outputPath), "Unity-iPhone.xcodeproj");
            if (Application.platform != RuntimePlatform.OSXEditor || !Directory.Exists(xcodeProject))
            {
                EditorUtility.RevealInFinder(outputPath);
                return;
            }

            try
            {
                System.Diagnostics.Process.Start("open", "-a Xcode \"" + xcodeProject + "\"");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[{nameof(AdbTestBuildMenu)}] Could not open Xcode: {exception.Message}");
                EditorUtility.RevealInFinder(outputPath);
            }
        }

        private static bool Build(BuildTarget target, BuildTargetGroup group, string outputPath,
            BuildOptions extraOptions, params string[] defines)
        {
            if (!TryGetSampleScenePath(out var scenePath))
            {
                Debug.LogError($"[{nameof(AdbTestBuildMenu)}] The Video Chat UI Toolkit sample scene was not found.");
                return false;
            }

            if (EditorUserBuildSettings.activeBuildTarget != target)
            {
                Debug.LogError(
                    $"[{nameof(AdbTestBuildMenu)}] The active platform is {EditorUserBuildSettings.activeBuildTarget}. " +
                    $"Switch to {target} before building.");
                return false;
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

                var parent = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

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
    }
}
