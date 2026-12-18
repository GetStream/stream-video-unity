#if STREAM_TESTS_ENABLED
using System;
using NUnit.Framework;
using StreamVideo.EditorTools.Ios;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="IosCameraPausePostprocessor"/> across Unity's iOS controller variants.
    /// </summary>
    internal sealed class IosCameraPausePostprocessorTests
    {
        [Test]
        public void When_ios_camera_pause_deferral_is_disabled_expect_no_controller_patch()
        {
            const string optOut = "STREAM_VIDEO_DISABLE_IOS_CAMERA_PAUSE_DEFERRAL";
            Assert.That(IosCameraPausePostprocessor.ShouldApply(new[] { "OTHER", optOut }), Is.False,
                "The iOS opt-out must skip controller processing entirely.");
            Assert.That(IosCameraPausePostprocessor.ShouldApply(new[] { optOut + "_OTHER" }), Is.True,
                "Only the exact opt-out symbol should disable the default patch.");
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void When_exporting_ios_expect_focus_immediate_and_original_pause_deferred_until_background(
            bool compositor, bool pauseFlags)
        {
            var source = Controller(compositor, pauseFlags);
            Assert.That(IosCameraPausePostprocessor.TryPatch(source, out var result), Is.True,
                "Each supported controller must be recognized.");

            var resign = result.Substring(result.IndexOf("- (void)applicationWillResignActive", StringComparison.Ordinal));
            var split = resign.IndexOf("- (void)streamVideoPausePlayer", StringComparison.Ordinal);
            Assert.That(split, Is.Positive, "The original pause path must be callable independently of focus.");
            var inactive = resign.Substring(0, split);
            Assert.That(inactive, Does.Contain("StreamVideoHasCameraPublisher() && !UnityIsPaused() && !UnityGetUseCustomAppBackgroundBehavior()"),
                "Only a camera publisher with Unity-managed pause can skip the pause path.");
            Assert.That(inactive, Does.Match(@"(?s)UnitySetPlayerFocus.*StreamVideoHasCameraPublisher.*" +
                @"streamVideoPauseDeferred = true;\s+return;.*\[self streamVideoPausePlayer\]"),
                "Send focus before deciding whether to defer the pause.");
            Assert.That(inactive.Contains("self.usingCompositorLayer == NO"), Is.EqualTo(compositor),
                "Respect the compositor guard only on players that expose it.");
            var originalPause = source.Substring(source.IndexOf("UnityDisplayLinkCallback", StringComparison.Ordinal));
            Assert.That(resign.Substring(split), Does.EndWith(originalPause),
                "Keep display-link handling, the version-specific pause and _didResignActive together.");
            Assert.That(result, Does.Match(@"applicationDidEnterBackground[^{]+\{\s+if \(streamVideoPauseDeferred\)\s+\{" +
                @"\s+streamVideoPauseDeferred = false;\s+\[self streamVideoPausePlayer\];\s+\}\s+ExistingBackgroundWork\(\);"),
                "Consume the pending pause exactly once even if publishing ended under the overlay.");
            var external = pauseFlags ? "_unityExplicitlyPaused" : "_wasPausedExternal";
            Assert.That(result, Does.Match(@"applicationDidBecomeActive[^{]+\{\s+if \(streamVideoPauseDeferred\)\s+\{" +
                @"\s+streamVideoPauseDeferred = false;[^}]+" + external + @" = UnityIsPaused\(\);"),
                "Dismissal must cancel the pending pause and preserve an external pause acquired while inactive.");
            Assert.That(IosCameraPausePostprocessor.TryPatch(result, out var repeated), Is.True,
                "An append build must recognize an existing patch.");
            Assert.That(repeated, Is.EqualTo(result), "An append build must not duplicate the patch.");
        }

        [Test]
        public void When_pause_flags_are_declared_before_readiness_expect_no_patch()
        {
            const string ready = "if (self.engineLoadState >= kUnityEngineLoadStateAppReady)";
            var source = Controller(true, true).Replace(ready, "uint32_t pauseFlags = 0;\n    " + ready);

            Assert.That(IosCameraPausePostprocessor.TryPatch(source, out var result), Is.False,
                "The extracted pause method cannot access a local declared before the readiness block.");
            Assert.That(result, Is.EqualTo(source), "Preserve the original scope of pauseFlags.");
        }

        [TestCase("applicationDidBecomeActive")]
        [TestCase("applicationDidEnterBackground")]
        [TestCase("UnitySetPlayerFocus(0);", "if (anotherCondition) { UnitySetPlayerFocus(0); }")]
        [TestCase("UnityDisplayLinkCallback(0);", "CustomPause(); UnityDisplayLinkCallback(0);")]
        [TestCase("UnityDisplayLinkCallback")]
        [TestCase("UnityPause(1);")]
        [TestCase("UnityPause(1);", "Notify(application); UnityPause(1);")]
        [TestCase("_didResignActive = true;")]
        public void When_controller_is_unrecognized_expect_no_partial_patch(string missing, string replacement = "unknown")
        {
            var source = Controller(false, false).Replace(missing, replacement);
            Assert.That(IosCameraPausePostprocessor.TryPatch(source, out var result), Is.False,
                "The build should warn if the lifecycle code cannot be safely split.");
            Assert.That(result, Is.EqualTo(source), "Leave the original Unity behavior intact on failure.");
        }

        private static string Controller(bool compositor, bool pauseFlags)
        {
            var ready = compositor ? "self.engineLoadState >= kUnityEngineLoadStateAppReady" : "_unityAppReady";
            var external = pauseFlags ? "_unityExplicitlyPaused" : "_wasPausedExternal";
            var pause = pauseFlags ? "UnitySetPlayerPause(kUnityPauseModePause, pauseFlags);" : "UnityPause(1);";
            return $@"- (void)applicationDidEnterBackground:(UIApplication*)application
{{
    ExistingBackgroundWork();
}}
- (void)applicationDidBecomeActive:(UIApplication*)application
{{
    ResumePlayer();
}}
- (void)applicationWillResignActive:(UIApplication*)application
{{
    ::printf(""-> applicationWillResignActive()\n"");
    // Check readiness before notifying the player.
    if ({ready})
    {{
        {(compositor ? "if (UnityIsFocused()) " : "")}UnitySetPlayerFocus({(pauseFlags ? "false" : "0")});
        // End of the display-link frame.
        UnityDisplayLinkCallback(0);
        {external} = UnityIsPaused();
        if ({(compositor ? "self.usingCompositorLayer == NO && " : "")}{external} == false)
        {{
            if (!UnityGetUseCustomAppBackgroundBehavior())
            {{
                {pause}
            }}
        }}
    }}
    _didResignActive = true;
}}";
        }
    }
}
#endif
