#if STREAM_TESTS_ENABLED
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
using NUnit.Framework;
using StreamVideo.Core.Platform;
using StreamVideo.EditorTools.Ios;
using UnityEditor;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="IosAudioBackgroundMode"/>.
    /// </summary>
    internal sealed class IosAudioBackgroundModeTests
    {
        [Test]
        public void When_background_modes_missing_expect_audio_added()
        {
            const string plist = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<!DOCTYPE plist PUBLIC ""-//Apple//DTD PLIST 1.0//EN"" ""http://www.apple.com/DTDs/PropertyList-1.0.dtd"">
<plist version=""1.0"">
<dict>
    <key>CFBundleIdentifier</key>
    <string>com.example.game</string>
</dict>
</plist>";

            var result = IosAudioBackgroundMode.TryEnsure(plist, out var updated);

            Assert.That(result, Is.EqualTo(IosAudioBackgroundModeResult.Updated),
                "A plist without UIBackgroundModes must gain the audio mode.");
            Assert.That(Modes(updated), Is.EqualTo(new[] { "audio" }),
                "The audio background mode is the only mode added.");
            Assert.That(updated, Does.Contain("com.example.game"),
                "Existing plist entries stay in place.");
            Assert.That(updated, Does.Not.Contain("voip"),
                "The voip background mode is not added.");
        }

        [Test]
        public void When_other_modes_exist_expect_audio_appended_and_others_kept()
        {
            const string plist = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<plist version=""1.0"">
<dict>
    <key>UIBackgroundModes</key>
    <array>
        <string>fetch</string>
    </array>
</dict>
</plist>";

            var result = IosAudioBackgroundMode.TryEnsure(plist, out var updated);

            Assert.That(result, Is.EqualTo(IosAudioBackgroundModeResult.Updated),
                "Audio is added beside modes the app already declared.");
            Assert.That(Modes(updated), Is.EqualTo(new[] { "fetch", "audio" }),
                "fetch stays and audio is appended.");
            Assert.That(updated, Does.Not.Contain("voip"),
                "The voip background mode is not added.");
        }

        [Test]
        public void When_audio_already_present_expect_plist_unchanged()
        {
            const string plist = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<plist version=""1.0"">
<dict>
    <key>UIBackgroundModes</key>
    <array>
        <string> audio </string>
        <string>fetch</string>
    </array>
</dict>
</plist>";

            var result = IosAudioBackgroundMode.TryEnsure(plist, out var updated);

            Assert.That(result, Is.EqualTo(IosAudioBackgroundModeResult.Unchanged),
                "Audio already in UIBackgroundModes is not written again.");
            Assert.That(updated, Is.SameAs(plist),
                "An unchanged plist is the original text.");
            Assert.That(Modes(plist), Is.EqualTo(new[] { "audio", "fetch" }),
                "Whitespace around audio still counts as the audio mode.");
        }

        [Test]
        public void When_background_modes_are_not_an_array_expect_no_change()
        {
            const string plist = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<plist version=""1.0"">
<dict>
    <key>UIBackgroundModes</key>
    <string>fetch</string>
</dict>
</plist>";

            var result = IosAudioBackgroundMode.TryEnsure(plist, out var updated);

            Assert.That(result, Is.EqualTo(IosAudioBackgroundModeResult.Failed),
                "A non-array UIBackgroundModes value is left untouched.");
            Assert.That(updated, Is.SameAs(plist),
                "The original plist text is returned when the value cannot be edited.");
        }

        [Test]
        public void When_plist_is_binary_or_empty_expect_failure()
        {
            Assert.That(IosAudioBackgroundMode.TryEnsure("bplist00", out var binary),
                Is.EqualTo(IosAudioBackgroundModeResult.Failed),
                "A binary plist is not rewritten.");
            Assert.That(binary, Is.EqualTo("bplist00"),
                "The binary plist bytes are returned unchanged.");

            Assert.That(IosAudioBackgroundMode.TryEnsure("  ", out _),
                Is.EqualTo(IosAudioBackgroundModeResult.Failed),
                "An empty plist cannot be given a background mode.");
            Assert.That(IosAudioBackgroundMode.TryEnsure(null, out _),
                Is.EqualTo(IosAudioBackgroundModeResult.Failed),
                "A missing plist cannot be given a background mode.");
        }

        [Test]
        public void When_file_has_no_audio_mode_expect_file_updated_once()
        {
            var path = Path.Combine(Path.GetTempPath(), "stream-video-info-" + Path.GetRandomFileName() + ".plist");
            try
            {
                File.WriteAllText(path, @"<?xml version=""1.0"" encoding=""UTF-8""?>
<plist version=""1.0"">
<dict>
    <key>CFBundleIdentifier</key>
    <string>com.example.game</string>
</dict>
</plist>");

                Assert.That(IosAudioBackgroundMode.TryEnsureFile(path),
                    Is.EqualTo(IosAudioBackgroundModeResult.Updated),
                    "The Info.plist file gains the audio background mode.");
                Assert.That(IosAudioBackgroundMode.TryEnsureFile(path),
                    Is.EqualTo(IosAudioBackgroundModeResult.Unchanged),
                    "Writing the audio mode twice does not change the file again.");
                Assert.That(Modes(File.ReadAllText(path)), Is.EqualTo(new[] { "audio" }),
                    "The file on disk contains the audio background mode.");
            }
            finally
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }

        [Test]
        public void When_background_audio_define_absent_expect_background_audio_enabled()
        {
            Assert.That(IosAudioBackgroundModePostprocessor.ShouldApply(BuildTarget.iOS, null), Is.True,
                "iOS players without any defines must get the audio background mode.");
            Assert.That(IosAudioBackgroundModePostprocessor.ShouldApply(BuildTarget.iOS,
                new[] { " " + MobileBackgroundAudio.DisableDefine + " " }), Is.False,
                "Whitespace around a build opt-out must not enable audio.");
        }

        [Test]
        public void When_building_expect_plist_updated_only_for_ios_without_opt_out()
        {
            Assert.That(
                IosAudioBackgroundModePostprocessor.ShouldApply(BuildTarget.Android, null),
                Is.False,
                "Android builds do not change Info.plist.");
            Assert.That(
                IosAudioBackgroundModePostprocessor.ShouldApply(BuildTarget.iOS, new string[0]),
                Is.True,
                "An iOS build requires no additional defines.");
            Assert.That(
                IosAudioBackgroundModePostprocessor.ShouldApply(
                    BuildTarget.iOS,
                    new[] { MobileBackgroundAudio.DisableDefine }),
                Is.False,
                "The iOS opt-out leaves existing app modes alone.");
            Assert.That(
                IosAudioBackgroundModePostprocessor.ShouldApply(
                    BuildTarget.iOS,
                    new[] { "voip" }),
                Is.True,
                "Unrelated defines must not disable the audio background mode.");
        }

        [Test]
        public void When_plist_file_missing_expect_failure()
        {
            var path = Path.Combine(Path.GetTempPath(), "stream-video-missing-" + Path.GetRandomFileName() + ".plist");

            Assert.That(IosAudioBackgroundMode.TryEnsureFile(path),
                Is.EqualTo(IosAudioBackgroundModeResult.Failed),
                "A missing Info.plist is reported instead of throwing.");
        }

        private static IReadOnlyList<string> Modes(string plist)
        {
            var document = XDocument.Parse(plist);
            var modes = new List<string>();
            string pendingKey = null;
            foreach (var element in document.Root.Element("dict").Elements())
            {
                if (element.Name.LocalName == "key")
                {
                    pendingKey = element.Value.Trim();
                    continue;
                }

                if (pendingKey == "UIBackgroundModes")
                {
                    foreach (var entry in element.Elements())
                    {
                        modes.Add(entry.Value.Trim());
                    }

                    return modes;
                }

                pendingKey = null;
            }

            return modes;
        }
    }
}
#endif
