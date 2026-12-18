#if STREAM_TESTS_ENABLED
using System.Diagnostics;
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
                DeleteDirectory(root);
            }
        }

        [Test]
        public void When_git_status_starts_with_unstaged_project_settings_expect_commit_without_suffix()
        {
            var root = NewRoot();
            try
            {
                var commit = InitGitRepo(root, ("ProjectSettings/ProjectSettings.asset", "initial"));
                Write(root, "ProjectSettings/ProjectSettings.asset", "android-defines");

                var stamp = BuildStamp.Compute(root);
                Assert.That(stamp, Is.EqualTo(commit),
                    "An unstaged ProjectSettings edit at the start of git status output must keep its leading space and be ignored.");
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Test]
        public void When_git_status_starts_with_unstaged_source_file_expect_suffix_reflects_bytes()
        {
            var root = NewRoot();
            try
            {
                var commit = InitGitRepo(root, ("Assets/Note.txt", "initial"));

                Write(root, "Assets/Note.txt", "one");
                var first = BuildStamp.Compute(root);

                Write(root, "Assets/Note.txt", "two");
                var second = BuildStamp.Compute(root);

                Assert.That(first, Does.StartWith(commit + "+"),
                    "An unstaged source edit must produce a dirty suffix.");
                Assert.That(first.Substring(commit.Length + 1), Has.Length.EqualTo(4),
                    "The dirty suffix is 4 hex characters.");
                Assert.That(second, Is.Not.EqualTo(first),
                    "The first unstaged file in git status output must not have its path truncated before hashing.");
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        private static string InitGitRepo(string root, params (string relative, string contents)[] files)
        {
            RunGit(root, "init");
            foreach (var (relative, contents) in files)
            {
                Write(root, relative, contents);
            }

            RunGit(root, "add .");
            RunGit(root, "-c user.name=Test -c user.email=test@example.com -c commit.gpgsign=false commit -m init");
            return RunGit(root, "rev-parse --short=7 HEAD");
        }

        private static string RunGit(string workingDirectory, string arguments)
        {
            var start = new ProcessStartInfo
            {
                FileName = "git",
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            using (var process = Process.Start(start))
            {
                Assert.That(process, Is.Not.Null, "git process must start.");
                var stdout = process.StandardOutput.ReadToEnd();
                var stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.That(process.ExitCode, Is.EqualTo(0),
                    $"git {arguments} failed: {stderr}");
                return stdout.Trim();
            }
        }

        private static void DeleteDirectory(string path)
        {
            if (!Directory.Exists(path))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(path, true);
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
