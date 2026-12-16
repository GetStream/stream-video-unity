using System.Collections.Generic;
using System.IO;
using StreamVideo.Core.Platform;
using StreamVideo.EditorTools.DefineSymbols;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace StreamVideo.EditorTools.Ios
{
    /// <summary>
    /// When <c>STREAM_VIDEO_BACKGROUND_AUDIO</c> is set for the iOS player, adds the <c>audio</c>
    /// background mode to the built Info.plist so the process is not suspended while a call is recording.
    /// Other background modes already chosen by the app are kept. <c>voip</c> is not added.
    /// Without the define the plist is left unchanged and nothing is logged.
    /// </summary>
    internal sealed class IosAudioBackgroundModePostprocessor : IPostprocessBuildWithReport
    {
        public int callbackOrder => 10000;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report == null || report.summary.platform != BuildTarget.iOS)
            {
                return;
            }

            var defines = new UnityDefineSymbolsFactory().CreateDefault()
                .GetScriptingDefineSymbols(report.summary.platform);
            if (!ShouldApply(report.summary.platform, defines))
            {
                return;
            }

            var plistPath = Path.Combine(report.summary.outputPath, "Info.plist");
            switch (IosAudioBackgroundMode.TryEnsureFile(plistPath))
            {
                case IosAudioBackgroundModeResult.Updated:
                    Debug.Log("[Stream Video] Added UIBackgroundModes audio because " +
                              BackgroundAudioOptIn.Define +
                              " is set, so the microphone can keep running in the background.");
                    break;
                case IosAudioBackgroundModeResult.Failed:
                    Debug.LogWarning("[Stream Video] Could not add UIBackgroundModes audio to `" + plistPath +
                                     "`. The microphone will stop when iOS suspends the app.");
                    break;
            }
        }

        internal static bool ShouldApply(BuildTarget platform, IEnumerable<string> scriptingDefines)
            => platform == BuildTarget.iOS && IosAudioBackgroundMode.IsEnabled(scriptingDefines);
    }
}
