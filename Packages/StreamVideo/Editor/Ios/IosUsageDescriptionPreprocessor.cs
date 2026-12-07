using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace StreamVideo.EditorTools.Ios
{
    /// <summary>
    /// Logs a warning when an iOS player build has an empty camera or microphone usage description.
    /// The text is the customer's store copy, so Player Settings are only read. A later plist step may still
    /// fill the keys, and the build is not failed.
    /// </summary>
    internal class IosUsageDescriptionPreprocessor : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report == null || !ShouldCheck(report.summary.platform))
            {
                return;
            }

            WarnIfEmpty(PlayerSettings.iOS.cameraUsageDescription, PlayerSettings.iOS.microphoneUsageDescription);
        }

        internal static bool ShouldCheck(BuildTarget platform) => platform == BuildTarget.iOS;

        internal static void WarnIfEmpty(string cameraUsageDescription, string microphoneUsageDescription)
        {
            foreach (var warning in CollectWarnings(cameraUsageDescription, microphoneUsageDescription))
            {
                Debug.LogWarning(warning);
            }
        }

        internal static IReadOnlyList<string> CollectWarnings(string cameraUsageDescription,
            string microphoneUsageDescription)
        {
            var warnings = new List<string>(2);
            if (string.IsNullOrEmpty(cameraUsageDescription))
            {
                warnings.Add(CameraUsageDescriptionWarning);
            }

            if (string.IsNullOrEmpty(microphoneUsageDescription))
            {
                warnings.Add(MicrophoneUsageDescriptionWarning);
            }

            return warnings;
        }

        internal const string CameraUsageDescriptionWarning =
            "[Stream Video] Player Settings field `cameraUsageDescription` is empty. " +
            "iOS requires this description to request camera permission at runtime.";

        internal const string MicrophoneUsageDescriptionWarning =
            "[Stream Video] Player Settings field `microphoneUsageDescription` is empty. " +
            "iOS requires this description to request microphone permission at runtime.";
    }
}
