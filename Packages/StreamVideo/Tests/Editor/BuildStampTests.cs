#if STREAM_TESTS_ENABLED
using System.IO;
using NUnit.Framework;
using StreamVideo.ExampleProject.UIToolkit;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="BuildStamp"/> and <see cref="BuildVersionLabel"/>.
    /// </summary>
    internal sealed class BuildStampTests
    {
        [Test]
        public void When_stamp_missing_expect_version_only()
        {
            Assert.That(BuildVersionLabel.Format("0.7", null), Is.EqualTo("0.7"),
                "A missing stamp leaves the version on its own.");
            Assert.That(BuildVersionLabel.Format("0.7", "  "), Is.EqualTo("0.7"),
                "Whitespace is not a stamp.");
        }

        [Test]
        public void When_stamp_present_expect_version_and_stamp()
        {
            Assert.That(BuildVersionLabel.Format("0.7", "77cb6de"), Is.EqualTo("0.7 (77cb6de)"),
                "The label uses the version and the shared stamp.");
        }

        [Test]
        public void When_only_project_settings_change_expect_commit()
        {
            var root = NewRoot();
            try
            {
                Write(root, "ProjectSettings/ProjectSettings.asset", "android-defines");
                var stamp = BuildStamp.StampFromStatus(
                    "77cb6de",
                    " M ProjectSettings/ProjectSettings.asset\n",
                    root);

                Assert.That(stamp, Is.EqualTo("77cb6de"),
                    "Player Settings edits are per platform and must not change the shared stamp.");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void When_source_bytes_change_expect_different_suffix()
        {
            var root = NewRoot();
            try
            {
                Write(root, "Assets/Note.txt", "one");
                var first = BuildStamp.StampFromStatus("77cb6de", " M Assets/Note.txt\n", root);
                Write(root, "Assets/Note.txt", "two");
                var second = BuildStamp.StampFromStatus("77cb6de", " M Assets/Note.txt\n", root);

                Assert.That(first, Does.StartWith("77cb6de+"),
                    "A dirty source tree keeps the commit and adds a suffix.");
                Assert.That(first.Substring("77cb6de+".Length), Has.Length.EqualTo(4),
                    "The dirty suffix is 4 hex characters.");
                Assert.That(second, Is.Not.EqualTo(first),
                    "Different source bytes must not share a suffix.");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void When_same_tree_expect_same_source_hash()
        {
            var root = NewRoot();
            try
            {
                Write(root, "Assets/Note.txt", "same");
                Write(root, "Packages/manifest.json", "{}");
                var directories = new[] { "Assets", "Packages" };
                var first = BuildStamp.HashDirectories(root, directories, new string[0]);
                var second = BuildStamp.HashDirectories(root, directories, new string[0]);

                Assert.That(second, Is.EqualTo(first),
                    "Hashing the same files twice returns one stamp.");
                Assert.That(first, Has.Length.EqualTo(7),
                    "A source hash is 7 hex characters.");

                Write(root, "Assets/Note.txt", "changed");
                var third = BuildStamp.HashDirectories(root, directories, new string[0]);
                Assert.That(third, Is.Not.EqualTo(first),
                    "A changed source file changes the hash.");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static string NewRoot()
        {
            var root = Path.Combine(Path.GetTempPath(), "build-stamp-" + Path.GetRandomFileName());
            Directory.CreateDirectory(root);
            return root;
        }

        private static void Write(string root, string relative, string contents)
        {
            var absolute = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(absolute));
            File.WriteAllText(absolute, contents);
        }
    }
}
#endif
