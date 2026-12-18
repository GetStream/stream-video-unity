using System;
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
#endif

namespace StreamVideo.ExampleProject.UIToolkit
{
    /// <summary>
    /// Formats the start-screen label as <c>{version} ({stamp})</c>.
    /// </summary>
    internal static class BuildVersionLabel
    {
        internal static string Format(string version, string stamp)
        {
            var trimmed = stamp?.Trim();
            return string.IsNullOrEmpty(trimmed)
                ? version
                : version + " (" + trimmed + ")";
        }
    }

#if UNITY_EDITOR
    /// <summary>
    /// Identity shared by every player built from the same project tree.
    /// A git commit when the project is a repository, otherwise a hash of the source folders.
    /// </summary>
    internal static class BuildStamp
    {
        internal static string ForEditor()
        {
            if (_cached != null)
            {
                return _cached;
            }

            return _cached = Compute();
        }

        internal static string ForPlayerBuild() => _cached = Compute();

        internal static string StampFromStatus(string commit, string porcelain, string root)
        {
            var paths = SourcePaths(porcelain).ToArray();
            if (paths.Length == 0)
            {
                return commit;
            }

            return commit + "+" + HashPaths(root, paths, DirtySuffixLength);
        }

        internal static string HashDirectories(string root, string[] relativeDirectories, string[] extraFiles)
        {
            var files = new List<string>();
            foreach (var directory in relativeDirectories)
            {
                var absolute = Path.Combine(root, directory);
                if (!Directory.Exists(absolute))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(absolute, "*", SearchOption.AllDirectories))
                {
                    var relative = Relative(root, file);
                    if (CountsAsSource(relative))
                    {
                        files.Add(relative);
                    }
                }
            }

            if (extraFiles != null)
            {
                foreach (var extra in extraFiles)
                {
                    var relative = extra.Replace('\\', '/');
                    if (File.Exists(Path.Combine(root, relative)))
                    {
                        files.Add(relative);
                    }
                }
            }

            return files.Count == 0 ? "" : HashPaths(root, files, SourceHashLength);
        }

        private static string Compute() => Compute(ProjectRoot);

        internal static string Compute(string root)
        {
            try
            {
                if (TryGitCommit(root, out var commit))
                {
                    if (!TryGit(root, "-c core.quotepath=false status --porcelain -uall", out var porcelain))
                    {
                        return commit;
                    }

                    return StampFromStatus(commit, porcelain, root);
                }

                var source = HashDirectories(
                    root,
                    new[] { "Assets", "Packages" },
                    new[] { "ProjectSettings/ProjectVersion.txt" });
                return string.IsNullOrEmpty(source) ? Unknown : source;
            }
            catch (Exception)
            {
                return Unknown;
            }
        }

        private static IEnumerable<string> SourcePaths(string porcelain)
        {
            if (string.IsNullOrEmpty(porcelain))
            {
                yield break;
            }

            var lines = porcelain.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                if (line.Length < 4)
                {
                    continue;
                }

                var path = line.Substring(3).Trim();
                var arrow = path.LastIndexOf(" -> ", StringComparison.Ordinal);
                if (arrow >= 0)
                {
                    path = path.Substring(arrow + 4).Trim();
                }

                if (path.Length >= 2 && path[0] == '"' && path[path.Length - 1] == '"')
                {
                    path = path.Substring(1, path.Length - 2);
                }

                path = path.Replace('\\', '/');
                if (CountsAsSource(path))
                {
                    yield return path;
                }
            }
        }

        // Player Settings and build output differ between the iOS and Android build buttons.
        private static bool CountsAsSource(string relative)
        {
            var path = (relative ?? "").Replace('\\', '/');
            if (path.Length == 0
                || path.StartsWith("ProjectSettings/", StringComparison.Ordinal)
                || path.StartsWith("UserSettings/", StringComparison.Ordinal)
                || path.StartsWith("Library/", StringComparison.Ordinal)
                || path.StartsWith("Temp/", StringComparison.Ordinal)
                || path.StartsWith("Logs/", StringComparison.Ordinal)
                || path.StartsWith("Builds/", StringComparison.Ordinal)
                || path.StartsWith("obj/", StringComparison.Ordinal)
                || path.IndexOf("/.git/", StringComparison.Ordinal) >= 0
                || path.EndsWith(".csproj", StringComparison.Ordinal)
                || path.EndsWith(".sln", StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }

        private static string HashPaths(string root, IEnumerable<string> relativePaths, int characters)
        {
            using (var sha = SHA256.Create())
            {
                foreach (var relative in relativePaths.Distinct().OrderBy(path => path, StringComparer.Ordinal))
                {
                    Add(sha, relative);
                    var absolute = Path.Combine(root, relative);
                    if (File.Exists(absolute))
                    {
                        AddFile(sha, absolute);
                    }
                }

                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Hex(sha.Hash, characters);
            }
        }

        private static bool TryGitCommit(string root, out string commit)
        {
            commit = null;
            if (!TryGit(root, "rev-parse --is-inside-work-tree", out var inside) || inside != "true")
            {
                return false;
            }

            if (!TryGit(root, "rev-parse --short=7 HEAD", out commit) || commit.Length < 7)
            {
                commit = null;
                return false;
            }

            foreach (var character in commit)
            {
                var hex = (character >= '0' && character <= '9') || (character >= 'a' && character <= 'f');
                if (!hex)
                {
                    commit = null;
                    return false;
                }
            }

            return true;
        }

        private static bool TryGit(string workingDirectory, string arguments, out string stdout)
        {
            stdout = null;
            try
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
                using (var process = new Process())
                {
                    process.StartInfo = start;
                    var output = new StringBuilder();
                    process.OutputDataReceived += (_, eventArgs) =>
                    {
                        if (eventArgs.Data != null)
                        {
                            output.AppendLine(eventArgs.Data);
                        }
                    };
                    process.ErrorDataReceived += (_, __) => { };
                    if (!process.Start())
                    {
                        return false;
                    }

                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    process.WaitForExit();
                    stdout = output.ToString().TrimEnd('\r', '\n');
                    return process.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                stdout = null;
                return false;
            }
        }

        private static void Add(SHA256 sha, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
            sha.TransformBlock(Separator, 0, Separator.Length, null, 0);
        }

        private static void AddFile(SHA256 sha, string absolute)
        {
            var buffer = new byte[81920];
            using (var stream = new FileStream(absolute, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sha.TransformBlock(buffer, 0, read, null, 0);
                }
            }

            sha.TransformBlock(Separator, 0, Separator.Length, null, 0);
        }

        private static string Hex(byte[] hash, int characters)
        {
            var builder = new StringBuilder(characters + 1);
            for (var i = 0; i < hash.Length && builder.Length < characters; i++)
            {
                builder.Append(hash[i].ToString("x2"));
            }

            return builder.Length <= characters ? builder.ToString() : builder.ToString(0, characters);
        }

        private static string Relative(string root, string absolute)
        {
            var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var relative = absolute.StartsWith(prefix, StringComparison.Ordinal)
                ? absolute.Substring(prefix.Length)
                : absolute;
            return relative.Replace('\\', '/');
        }

        private static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;

        private const int DirtySuffixLength = 4;
        private const int SourceHashLength = 7;
        private const string Unknown = "unknown";
        private static readonly byte[] Separator = { 0 };
        private static string _cached;
    }
#endif
}
