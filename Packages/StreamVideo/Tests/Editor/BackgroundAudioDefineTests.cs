#if STREAM_TESTS_ENABLED
using NUnit.Framework;
using StreamVideo.Core.Platform;
using StreamVideo.EditorTools;
using UnityEditor;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="BackgroundAudioDefineEdit"/> and the player targets the menu writes.
    /// </summary>
    internal sealed class BackgroundAudioDefineTests
    {
        [Test]
        public void When_no_opt_out_expect_background_audio_enabled_for_new_and_upgraded_apps()
        {
            Assert.That(BackgroundAudioDefineEdit.IsEnabled(null), Is.True,
                "An app with no defines gets background audio by default.");
            Assert.That(BackgroundAudioDefineEdit.IsEnabled(new[] { "UNITY_ANDROID", "" }), Is.True,
                "Unrelated defines must not disable background audio.");
            Assert.That(BackgroundAudioDefineEdit.IsEnabled(new[] { "STREAM_VIDEO_BACKGROUND_AUDIO" }), Is.True,
                "Existing apps do not have to remove the legacy opt-in.");
        }

        [Test]
        public void When_apply_disabled_expect_opt_out_added_once_and_legacy_opt_in_ignored()
        {
            var updated = BackgroundAudioDefineEdit.Apply(
                new[] { "", "STREAM_VIDEO_BACKGROUND_AUDIO", MobileBackgroundAudio.DisableDefine, "  " },
                enabled: false);

            Assert.That(string.Join(";", updated), Is.EqualTo("STREAM_VIDEO_BACKGROUND_AUDIO;" + MobileBackgroundAudio.DisableDefine),
                "Disabling adds the opt-out once without removing existing defines.");
            Assert.That(BackgroundAudioDefineEdit.IsEnabled(updated), Is.False,
                "The opt-out takes precedence over the legacy opt-in.");
        }

        [Test]
        public void When_apply_enabled_expect_opt_out_removed()
        {
            var updated = BackgroundAudioDefineEdit.Apply(
                new[] { "UNITY_IOS", " " + MobileBackgroundAudio.DisableDefine + " " },
                enabled: true);

            Assert.That(string.Join(";", updated), Is.EqualTo("UNITY_IOS"),
                "Enabling removes the opt-out and leaves the other symbols.");
        }

        [Test]
        public void When_menu_targets_are_read_expect_android_and_ios_only()
        {
            Assert.That(BackgroundAudioDefineMenu.PlayerTargets,
                Is.EquivalentTo(new[] { BuildTarget.Android, BuildTarget.iOS }),
                "The menu sets the define on Android and iOS only. Standalone is left unchanged.");
        }
    }
}
#endif
