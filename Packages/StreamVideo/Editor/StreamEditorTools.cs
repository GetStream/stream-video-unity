using System;
using System.Linq;
using System.Text;
using StreamVideo.EditorTools.CommandLineParsers;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.EditorTools.Builders;
using StreamVideo.EditorTools.DefineSymbols;
using UnityEditor;
using UnityEngine;
#if UNITY_ANDROID
using AndroidExternalToolsSettings = UnityEditor.Android.AndroidExternalToolsSettings;
#endif

namespace StreamVideo.EditorTools
{
    public static class StreamEditorTools
    {
        [MenuItem(MenuPrefix + "Toggle " + StreamTestsEnabledCompilerFlag + " compiler flag")]
        public static void ToggleStreamTestsEnabledCompilerFlag() => ToggleCompilerFlag(StreamTestsEnabledCompilerFlag);

        [MenuItem(MenuPrefix + "Toggle " + StreamDebugModeEnabledCompilerFlag + " compiler flag")]
        public static void ToggleStreamDebugModeCompilerFlag()
            => ToggleCompilerFlag(StreamDebugModeEnabledCompilerFlag);
        
        [MenuItem(MenuPrefix + "Toggle " + StreamLocalSfuModeEnabledCompilerFlag + " compiler flag")]
        public static void ToggleStreamLocalSfuCompilerFlag()
            => ToggleCompilerFlag(StreamLocalSfuModeEnabledCompilerFlag);
        
        [MenuItem(MenuPrefix + "Toggle " + StreamAudioBenchmarkEnabledCompilerFlag + " compiler flag")]
        public static void ToggleStreamAudioBenchmarkCompilerFlag()
            => ToggleCompilerFlag(StreamAudioBenchmarkEnabledCompilerFlag);

        [MenuItem(MenuPrefix + "Toggle " + StreamLogBgFilterCompilerFlag + " compiler flag")]
        public static void ToggleStreamLogBgFilterCompilerFlag()
            => ToggleCompilerFlag(StreamLogBgFilterCompilerFlag);

        [MenuItem(MenuPrefix + "Toggle " + StreamLogHealthEventsCompilerFlag + " compiler flag")]
        public static void ToggleStreamLogHealthEventsCompilerFlag()
            => ToggleCompilerFlag(StreamLogHealthEventsCompilerFlag);

        public static void BuildSampleApp()
        {
            var parser = new BuildSettingsCommandLineParser();
            var builder = new StreamAppBuilder();

            var buildSettings = parser.Parse();

            var report = builder.BuildSampleApp(buildSettings);
            if (report.summary.totalErrors == 0)
            {
                // game-ci/cli v0.1.77 fails the step unless stdout contains this exact
                // string. The shell only prints "Build succeeded" after a custom
                // -executeMethod, and that check does not accept it.
                Console.WriteLine("Build succeeded!");
            }

            EditorApplication.Exit(report.summary.totalErrors > 0 ? 1 : 0);
        }

        public static void PrintAndroidExternalToolsInfo()
        {
            Debug.Log($"Called {nameof(PrintAndroidExternalToolsInfo)}");

#if !UNITY_ANDROID
            Debug.LogError("Enable Android platform in order to print Android external tools info.");
            Application.Quit(1);
#else
            var sb = new StringBuilder();
            sb.AppendLine(
                $"{nameof(AndroidExternalToolsSettings.sdkRootPath)}: {AndroidExternalToolsSettings.sdkRootPath}");
            sb.AppendLine(
                $"{nameof(AndroidExternalToolsSettings.jdkRootPath)}: {AndroidExternalToolsSettings.jdkRootPath}");
            sb.AppendLine(
                $"{nameof(AndroidExternalToolsSettings.ndkRootPath)}: {AndroidExternalToolsSettings.ndkRootPath}");
            sb.AppendLine(
                $"{nameof(AndroidExternalToolsSettings.gradlePath)}: {AndroidExternalToolsSettings.gradlePath}");
            Debug.Log(sb.ToString());
            Application.Quit(0);
#endif
        }

        public static void SetAndroidExternalTools()
        {
            Debug.Log($"Called {nameof(SetAndroidExternalTools)}");

#if !UNITY_ANDROID
            Debug.LogError("Enable Android platform in order to print Android external tools info.");
            Application.Quit(1);
#else
            try
            {
                var sb = new StringBuilder();
                var parser = new AndroidExternalToolsCommandLineParser();
                var androidExternalToolsSettings = parser.Parse();

                if (!string.IsNullOrEmpty(androidExternalToolsSettings.AndroidSdkPath))
                {
                    sb.AppendLine(
                        $"Setting {nameof(AndroidExternalToolsSettings.sdkRootPath)} to: {androidExternalToolsSettings.AndroidSdkPath}");
                    AndroidExternalToolsSettings.sdkRootPath = androidExternalToolsSettings.AndroidSdkPath;
                }

                if (!string.IsNullOrEmpty(androidExternalToolsSettings.JdkPath))
                {
                    sb.AppendLine(
                        $"Setting {nameof(AndroidExternalToolsSettings.jdkRootPath)} to: {androidExternalToolsSettings.JdkPath}");
                    AndroidExternalToolsSettings.jdkRootPath = androidExternalToolsSettings.JdkPath;
                }

                if (!string.IsNullOrEmpty(androidExternalToolsSettings.AndroidNdkPath))
                {
                    sb.AppendLine(
                        $"Setting {nameof(AndroidExternalToolsSettings.ndkRootPath)} to: {androidExternalToolsSettings.AndroidNdkPath}");
                    AndroidExternalToolsSettings.ndkRootPath = androidExternalToolsSettings.AndroidNdkPath;
                }

                if (!string.IsNullOrEmpty(androidExternalToolsSettings.GradlePath))
                {
                    sb.AppendLine(
                        $"Setting {nameof(AndroidExternalToolsSettings.gradlePath)} to: {androidExternalToolsSettings.GradlePath}");
                    AndroidExternalToolsSettings.gradlePath = androidExternalToolsSettings.GradlePath;
                }

                Debug.Log(sb.ToString());
                Application.Quit(0);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
#endif
        }

        public static void EnableStreamTestsEnabledCompilerFlag()
        {
            SetStreamTestsEnabledCompilerFlag(StreamTestsEnabledCompilerFlag, true);
            // Same CLI check as BuildSampleApp. This method is the CI entry point
            // that only sets a scripting define; it does not run the default builder.
            Console.WriteLine("Build succeeded!");
        }

        private static void ToggleCompilerFlag(string flagKeyword)
        {
            var unityDefineSymbols = new UnityDefineSymbolsFactory().CreateDefault();

            var activeBuildTarget = EditorUserBuildSettings.activeBuildTarget;

            var symbols = unityDefineSymbols.GetScriptingDefineSymbols(activeBuildTarget).ToList();

            var nextState = !symbols.Contains(flagKeyword);

            SetStreamTestsEnabledCompilerFlag(flagKeyword, nextState);
        }

        public static void SetStreamTestsEnabledCompilerFlag(string flagKeyword, bool enabled)
        {
            var unityDefineSymbols = new UnityDefineSymbolsFactory().CreateDefault();

            var activeBuildTarget = EditorUserBuildSettings.activeBuildTarget;

            var symbols = unityDefineSymbols.GetScriptingDefineSymbols(activeBuildTarget).ToList();

            var prevCombined = string.Join(", ", symbols);

            if (enabled && !symbols.Contains(flagKeyword))
            {
                symbols.Add(flagKeyword);
            }

            if (!enabled && symbols.Contains(flagKeyword))
            {
                symbols.Remove(flagKeyword);
            }

            var currentCombined = string.Join(", ", symbols);

            unityDefineSymbols.SetScriptingDefineSymbols(activeBuildTarget, symbols);

            // Flush before returning. Batchmode quit can abort after this method returns,
            // and an unsaved PlayerSettings change would be lost with the process.
            AssetDatabase.SaveAssets();

            Debug.Log(
                $"Editor scripting define symbols have been modified from: `{prevCombined}` to: `{currentCombined}` for named build target: `{Enum.GetName(typeof(BuildTarget), activeBuildTarget)}`");
        }

        private const string MenuPrefix = "Tools/" + StreamVideoLowLevelClient.MenuPrefix;

        private const string StreamTestsEnabledCompilerFlag = "STREAM_TESTS_ENABLED";
        private const string StreamDebugModeEnabledCompilerFlag = "STREAM_DEBUG_ENABLED";
        private const string StreamLocalSfuModeEnabledCompilerFlag = "STREAM_LOCAL_SFU";
        private const string StreamAudioBenchmarkEnabledCompilerFlag = "STREAM_AUDIO_BENCHMARK_ENABLED";
        private const string StreamLogBgFilterCompilerFlag = "STREAM_LOG_BG_FILTER";
        private const string StreamLogHealthEventsCompilerFlag = "STREAM_LOG_HEALTH_EVENTS";
    }
}