#if STREAM_TESTS_ENABLED
using NUnit.Framework;
using StreamVideo.EditorTools.Ios;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="IosUsageDescriptionPreprocessor"/>.
    /// </summary>
    internal sealed class IosUsageDescriptionPreprocessorTests
    {
        [TestCase(null)]
        [TestCase("")]
        public void When_camera_usage_description_empty_expect_camera_warning_only(string cameraUsageDescription)
        {
            var warnings = IosUsageDescriptionPreprocessor.CollectWarnings(cameraUsageDescription,
                "Calls use the microphone.");

            Assert.That(warnings.Count, Is.EqualTo(1),
                "An empty camera usage description must produce one warning.");
            Assert.That(warnings[0], Is.EqualTo(IosUsageDescriptionPreprocessor.CameraUsageDescriptionWarning),
                "The warning must name cameraUsageDescription and the camera prompt.");
        }

        [TestCase(null)]
        [TestCase("")]
        public void When_microphone_usage_description_empty_expect_microphone_warning_only(
            string microphoneUsageDescription)
        {
            var warnings = IosUsageDescriptionPreprocessor.CollectWarnings("Calls use the camera.",
                microphoneUsageDescription);

            Assert.That(warnings.Count, Is.EqualTo(1),
                "An empty microphone usage description must produce one warning.");
            Assert.That(warnings[0], Is.EqualTo(IosUsageDescriptionPreprocessor.MicrophoneUsageDescriptionWarning),
                "The warning must name microphoneUsageDescription and the microphone prompt.");
        }

        [Test]
        public void When_both_usage_descriptions_empty_expect_one_warning_per_field()
        {
            var warnings = IosUsageDescriptionPreprocessor.CollectWarnings(string.Empty, null);

            Assert.That(warnings.Count, Is.EqualTo(2),
                "Each empty usage description must produce its own warning.");
            Assert.That(warnings[0], Is.EqualTo(IosUsageDescriptionPreprocessor.CameraUsageDescriptionWarning),
                "The camera warning must be logged when cameraUsageDescription is empty.");
            Assert.That(warnings[1], Is.EqualTo(IosUsageDescriptionPreprocessor.MicrophoneUsageDescriptionWarning),
                "The microphone warning must be logged when microphoneUsageDescription is empty.");
        }

        [Test]
        public void When_usage_descriptions_present_expect_no_warning()
        {
            var warnings = IosUsageDescriptionPreprocessor.CollectWarnings("Calls use the camera.",
                "Calls use the microphone.");

            Assert.That(warnings, Is.Empty, "Filled usage descriptions must not warn.");
        }

        [Test]
        public void When_usage_description_is_whitespace_expect_no_warning()
        {
            var warnings = IosUsageDescriptionPreprocessor.CollectWarnings(" ", " ");

            Assert.That(warnings, Is.Empty,
                "Whitespace is customer text. Only a null or empty usage description warns.");
        }

        [Test]
        public void When_build_target_is_ios_expect_check()
        {
            Assert.That(IosUsageDescriptionPreprocessor.ShouldCheck(BuildTarget.iOS), Is.True,
                "An iOS player build must check the usage descriptions.");
        }

        [TestCase(BuildTarget.Android)]
        [TestCase(BuildTarget.StandaloneOSX)]
        [TestCase(BuildTarget.StandaloneWindows64)]
        [TestCase(BuildTarget.StandaloneLinux64)]
        [TestCase(BuildTarget.NoTarget)]
        public void When_build_target_is_not_ios_expect_no_check(BuildTarget platform)
        {
            Assert.That(IosUsageDescriptionPreprocessor.ShouldCheck(platform), Is.False,
                "Usage-description warnings run only for an iOS player build.");
        }

        [Test]
        public void When_empty_usage_descriptions_logged_expect_player_settings_unchanged()
        {
            var cameraUsageDescription = PlayerSettings.iOS.cameraUsageDescription;
            var microphoneUsageDescription = PlayerSettings.iOS.microphoneUsageDescription;

            LogAssert.Expect(LogType.Warning, IosUsageDescriptionPreprocessor.CameraUsageDescriptionWarning);
            LogAssert.Expect(LogType.Warning, IosUsageDescriptionPreprocessor.MicrophoneUsageDescriptionWarning);

            Assert.DoesNotThrow(() => IosUsageDescriptionPreprocessor.WarnIfEmpty(null, string.Empty),
                "An empty usage description must warn and must not fail the build.");

            Assert.That(PlayerSettings.iOS.cameraUsageDescription, Is.EqualTo(cameraUsageDescription),
                "The usage-string check must not write cameraUsageDescription.");
            Assert.That(PlayerSettings.iOS.microphoneUsageDescription, Is.EqualTo(microphoneUsageDescription),
                "The usage-string check must not write microphoneUsageDescription.");
        }
    }
}
#endif
