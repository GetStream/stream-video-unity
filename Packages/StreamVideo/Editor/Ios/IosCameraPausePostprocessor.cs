using System;
using System.IO;
using System.Text.RegularExpressions;
using StreamVideo.EditorTools.DefineSymbols;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace StreamVideo.EditorTools.Ios
{
    /// <summary>
    /// Unity pauses on loss of focus, before iOS distinguishes an overlay from backgrounding.
    /// Keep focus delivery in place and defer the original player pause while publishing a camera.
    /// </summary>
    internal sealed class IosCameraPausePostprocessor : IPostprocessBuildWithReport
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
            if (!ShouldApply(defines))
            {
                return;
            }

            var path = Path.Combine(report.summary.outputPath, "Classes", "UnityAppController.mm");
            var source = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
            if (!TryPatch(source, out var patched))
            {
                Debug.LogWarning("[Stream Video] Unrecognized UnityAppController.mm. Keeping Unity's default " +
                                 "pause behavior; iOS overlays may interrupt camera publishing.");
                return;
            }

            if (patched != source)
            {
                File.WriteAllText(path, patched);
            }
        }

        internal static bool ShouldApply(string[] scriptingDefines)
            => Array.IndexOf(scriptingDefines, "STREAM_VIDEO_DISABLE_IOS_CAMERA_PAUSE_DEFERRAL") < 0;

        internal static bool TryPatch(string source, out string patched)
        {
            patched = source;
            if (source.Contains("static bool streamVideoPauseDeferred"))
            {
                return true;
            }

            var background = MethodBodyStart(source, "applicationDidEnterBackground");
            var active = MethodBodyStart(source, "applicationDidBecomeActive");
            var resign = MethodBodyStart(source, "applicationWillResignActive");
            if (background < 0 || active <= background || resign <= active)
            {
                return false;
            }

            var end = source.IndexOf("\n}", resign, StringComparison.Ordinal);
            if (end < 0)
            {
                return false;
            }

            var body = source.Substring(resign, end - resign);
            // Only allow Unity's log before the readiness block. Neither locals declared there
            // nor the application parameter would be in scope in the extracted pause method.
            const string trivia = @"\s*(?://[^\n]*\n\s*)*";
            const string resignLog = @"::printf(""-> applicationWillResignActive()\n"");";
            var match = Regex.Match(body,
                @"\A" + trivia + "(?:" + Regex.Escape(resignLog) + trivia + ")?" +
                @"if \((?<ready>_unityAppReady|self\.engineLoadState >= kUnityEngineLoadStateAppReady)\)\s*\{" +
                trivia + @"(?:if \(UnityIsFocused\(\)\)\s*)?(?<focus>UnitySetPlayerFocus\((?:0|false)\);)" +
                trivia + @"UnityDisplayLinkCallback\(0\);\s*(?<external>_wasPausedExternal|_unityExplicitlyPaused) = UnityIsPaused\(\);");
            if (!match.Success || Regex.IsMatch(body.Substring(match.Length), @"\bapplication\b") ||
                !body.Contains("if (!UnityGetUseCustomAppBackgroundBehavior())") ||
                !body.TrimEnd().EndsWith("_didResignActive = true;", StringComparison.Ordinal) ||
                (!body.Contains("UnityPause(1);") && !body.Contains("UnitySetPlayerPause(kUnityPauseModePause, pauseFlags);")))
            {
                return false;
            }

            // Split before the display-link shutdown: 2021/2022 also gate repaint on _didResignActive.
            // Reuse Unity's own pause code, including the different Unity 6 pause flags and readiness checks.
            var focus = match.Groups["focus"];
            var ready = match.Groups["ready"].Value;
            var external = match.Groups["external"].Value;
            var compositor = body.Contains("self.usingCompositorLayer == NO") ? " && self.usingCompositorLayer == NO" : "";
            patched = source.Insert(resign + focus.Index + focus.Length, $@"

#if !UNITY_SNAPSHOT_VIEW_ON_APPLICATION_PAUSE
        if (StreamVideoHasCameraPublisher() && !UnityIsPaused() && !UnityGetUseCustomAppBackgroundBehavior(){compositor})
        {{
            streamVideoPauseDeferred = true;
            return;
        }}
#endif
    }}
    [self streamVideoPausePlayer];
}}

- (void)streamVideoPausePlayer
{{
    if ({ready})
    {{")
                .Insert(active, $@"
    if (streamVideoPauseDeferred)
    {{
        streamVideoPauseDeferred = false;
        if ({ready})
            {external} = UnityIsPaused();
    }}")
                .Insert(background, @"
    if (streamVideoPauseDeferred)
    {
        streamVideoPauseDeferred = false;
        [self streamVideoPausePlayer];
    }")
                .Insert(0, "extern \"C\" bool StreamVideoHasCameraPublisher();\nstatic bool streamVideoPauseDeferred = false;\n\n");
            return true;
        }

        private static int MethodBodyStart(string source, string name)
        {
            var methods = Regex.Matches(source, $@"(?m)^- \(void\){name}:\(UIApplication\*\)application\s*\{{");
            return methods.Count == 1 ? methods[0].Index + methods[0].Length : -1;
        }
    }
}
