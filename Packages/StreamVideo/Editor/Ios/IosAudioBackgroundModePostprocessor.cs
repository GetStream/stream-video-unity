using System.Collections.Generic;
using System.IO;
using StreamVideo.EditorTools.DefineSymbols;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace StreamVideo.EditorTools.Ios
{
    /// <summary>
    /// Adds the iOS <c>audio</c> background mode to the built Info.plist so the process is not suspended
    /// while a call is recording. Other background modes already chosen by the app are kept. <c>voip</c>
    /// is not added. The iOS scripting define <see cref="IosAudioBackgroundMode.DisableDefine"/> leaves
    /// the plist unchanged.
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
                Debug.Log("[Stream Video] Skipped UIBackgroundModes audio because " +
                          IosAudioBackgroundMode.DisableDefine +
                          " is set. The microphone stops when iOS suspends the app.");
                return;
            }

            var plistPath = Path.Combine(report.summary.outputPath, "Info.plist");
            switch (IosAudioBackgroundMode.TryEnsureFile(plistPath))
            {
                case IosAudioBackgroundModeResult.Updated:
                    Debug.Log("[Stream Video] Added UIBackgroundModes audio so the microphone can keep running " +
                              "in the background.");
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
