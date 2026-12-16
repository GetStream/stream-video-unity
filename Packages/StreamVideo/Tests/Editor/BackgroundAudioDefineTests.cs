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
        public void When_define_absent_expect_opt_in_disabled()
        {
            Assert.That(BackgroundAudioDefineEdit.IsEnabled(null), Is.False,
                "A missing define list is the default, which is off.");
            Assert.That(BackgroundAudioDefineEdit.IsEnabled(new[] { "UNITY_ANDROID", "" }), Is.False,
                "Other scripting defines do not enable background audio.");
        }

        [Test]
        public void When_apply_enabled_expect_define_added_once()
        {
            var updated = BackgroundAudioDefineEdit.Apply(
                new[] { "", "UNITY_ANDROID", BackgroundAudioOptIn.Define, "  " },
                enabled: true);

            Assert.That(string.Join(";", updated), Is.EqualTo("UNITY_ANDROID;" + BackgroundAudioOptIn.Define),
                "Enabling adds the define once and drops blank entries.");
        }

        [Test]
        public void When_apply_disabled_expect_define_removed()
        {
            var updated = BackgroundAudioDefineEdit.Apply(
                new[] { "UNITY_IOS", " " + BackgroundAudioOptIn.Define + " " },
                enabled: false);

            Assert.That(string.Join(";", updated), Is.EqualTo("UNITY_IOS"),
                "Disabling removes the define and leaves the other symbols.");
        }

        [Test]
        public void When_menu_targets_are_read_expect_android_and_ios_only()
        {
            Assert.That(BackgroundAudioDefineMenu.PlayerTargets,
                Is.EquivalentTo(new[] { BuildTarget.Android, BuildTarget.iOS }),
                "The menu sets the define on Android and iOS.");
            Assert.That(BackgroundAudioDefineMenu.PlayerTargets, Does.Not.Contain(BuildTarget.StandaloneOSX),
                "Standalone players are not given the background-audio define.");
            Assert.That(BackgroundAudioDefineMenu.PlayerTargets, Does.Not.Contain(BuildTarget.StandaloneWindows64),
                "Standalone players are not given the background-audio define.");
        }
    }
}
#endif
