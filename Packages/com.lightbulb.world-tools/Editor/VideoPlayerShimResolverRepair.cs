using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Lightbulb.WorldTools
{
    // Match the affected methods before editing so unrelated package changes can stay in place.
    internal static class VideoPlayerShimResolverRepair
    {
        internal const string PackageName = "dev.architech.videoplayershim";
        internal const string ResolverRelativePath = "Editor/PlayModeUrlResolverShim.cs";
        private const string RepairedHash = "f745c4591ff2a51a28cc6eb939656f9de64477b721ef48de29db1d5f41e36759";
        private const string EarlierRepairHash = "dec5dada8e9146e0c2fb8bb08d3b60c04e0909a9cd0f66139792056c6eb2bc60";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal enum Outcome { Repaired, AlreadyRepaired, Unsuitable }

        internal static Outcome Apply(string projectRoot, string packageRoot, out string backup)
        {
            backup = null;

            projectRoot = Path.GetFullPath(projectRoot);
            if (!string.Equals(projectRoot.TrimEnd(Path.DirectorySeparatorChar), Directory.GetCurrentDirectory().TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Run the repair in its Unity project directory.");
            packageRoot = Path.GetFullPath(packageRoot);
            var expectedRoot = Path.Combine(projectRoot, "Packages", PackageName);
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(packageRoot.TrimEnd(Path.DirectorySeparatorChar), expectedRoot, comparison))
                throw new InvalidOperationException("Only the project's embedded VideoPlayerShim package can be repaired.");

            var target = Path.Combine(packageRoot, ResolverRelativePath);
            EnsureNoLinks(target);
            if (!File.Exists(target))
                throw new InvalidOperationException("VideoPlayerShim's URL resolver script is missing. Nothing was changed.");
            if (new FileInfo(target).Length > 1024 * 1024)
                throw new InvalidOperationException("The resolver script is unexpectedly large. Nothing was changed.");

            byte[] original = File.ReadAllBytes(target);
            bool hasBom = original.Length >= 3 && original[0] == 0xef && original[1] == 0xbb && original[2] == 0xbf;
            int offset = hasBom ? 3 : 0;
            string source = Utf8.GetString(original, offset, original.Length - offset);
            string normalized = source.Replace("\r\n", "\n");
            bool crlf = source.Contains("\r\n");
            if (normalized.Contains("\r") || (crlf && source.Replace("\r\n", "").Contains("\n")))
                throw new InvalidOperationException("The resolver has mixed line endings. Nothing was changed.");

            if (!TryRepairSource(normalized, out string repaired))
                return Outcome.Unsuitable;
            if (repaired == normalized)
                return Outcome.AlreadyRepaired;
            if ((File.GetAttributes(target) & FileAttributes.ReadOnly) != 0)
                throw new InvalidOperationException("The resolver script is read-only. Check it out before running this command.");
            if (crlf)
                repaired = repaired.Replace("\n", "\r\n");

            byte[] bytes = Utf8.GetBytes(repaired);
            if (hasBom)
                bytes = new byte[] { 0xef, 0xbb, 0xbf }.Concat(bytes).ToArray();

            var relative = target.Substring(projectRoot.Length + 1).Replace('\\', '/');
            backup = PreserveBeforeRepair(relative, original);
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                WriteCompleteFile(temporary, bytes);

                EnsureNoLinks(target);
                if (!File.ReadAllBytes(target).SequenceEqual(original))
                    throw new IOException("The resolver changed during the repair. Nothing was replaced.");

                // Atomic replacement; the first original was preserved above and is never overwritten.
                File.Replace(temporary, target, null);
                if (!File.ReadAllBytes(target).SequenceEqual(bytes))
                    throw new IOException("The resolver was replaced but verification failed. Restore the original from: " + backup);
                return Outcome.Repaired;
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        private static string PreserveBeforeRepair(string relative, byte[] original)
        {
            string firstBackup = ToolBackups.Preserve(relative, original);
            if (File.ReadAllBytes(ToolBackups.IOPath(firstBackup)).SequenceEqual(original))
                return firstBackup;

            // Keep the first original and retain the exact file being replaced after a package update.
            string snapshot = ToolBackups.Root + "/BeforeRepair/VideoPlayerShim/" +
                ToolBackups.Digest(original) + "/" + Path.GetFileName(relative);
            ToolBackups.SafePath(ToolBackups.Root, snapshot);
            string snapshotPath = ToolBackups.IOPath(snapshot);
            if (!File.Exists(snapshotPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath));
                ToolBackups.SafePath(ToolBackups.Root, snapshot);
                string temporary = snapshotPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    WriteCompleteFile(temporary, original);
                    try { File.Move(temporary, snapshotPath); }
                    catch (IOException) when (File.Exists(snapshotPath)) { } // Another repair published this backup.
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
            if (!File.ReadAllBytes(snapshotPath).SequenceEqual(original))
                throw new IOException("The resolver backup could not be verified.");
            return snapshot;
        }

        private static void WriteCompleteFile(string path, byte[] bytes)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private static void EnsureNoLinks(string path)
        {
            for (string current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            {
                if ((File.Exists(current) || Directory.Exists(current)) &&
                    (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Linked files or folders are not supported. Nothing was changed.");
            }
        }

        // Treat comments and quoted literals as whole tokens. This keeps examples in a comment
        // from counting as a live method or causing a replacement inside the comment.
        private static readonly Regex CodeToken = new Regex(
            @"(?<conditional>^[ \t]*\#[ \t]*(?:if|(?<endif>endif))\b[^\n]*)|(?<comment>//[^\n]*|/\*[\s\S]*?\*/)|@""(?:""""|[^""])*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'|\w+|[^\s]",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        internal static bool TryRepairSource(string normalized, out string repaired)
        {
            repaired = normalized;
            // Preserve the two pre-existing repairs as no-ops, including the earlier local repair.
            string hash = ToolBackups.Digest(Utf8.GetBytes(normalized));
            if (hash == RepairedHash || hash == EarlierRepairHash)
                return true;

            var tokens = CodeToken.Matches(normalized).Cast<Match>()
                .Where(token => !token.Groups["comment"].Success).ToArray();
            if (!TryFindMethod(tokens, "ResolveURLCallback", 1, CallbackStart, out int callback) ||
                !TryFindMethod(tokens, "URLResolveCoroutine", 2, CoroutineStart, out int coroutine))
                return false;

            bool hasDirectBypass = MatchCode(tokens, callback, OriginalDirectBypass, out int launch) ||
                MatchCode(tokens, callback, AddedDirectBypass, out launch);
            if (!hasDirectBypass)
                launch = callback;

            if (!MatchesLaunch(tokens, launch) ||
                Enumerable.Range(0, tokens.Length).Count(index =>
                    tokens[index].Value == "ErrorText" && MatchCode(tokens, index, @"ErrorText = ""ERROR:"";", out _)) != 1)
                return false;

            if (hasDirectBypass && MatchCode(tokens, coroutine, RepairedCoroutine, out _))
                return true;
            if (!MatchCode(tokens, coroutine, BrokenCoroutine, out int coroutineEnd))
                return false;

            int afterOpenBrace = tokens[coroutine - 1].Index + 1;
            int afterCloseBrace = tokens[coroutineEnd - 1].Index + 1;
            string coroutineReplacement = "\n" + RepairedCoroutine.Replace("\r\n", "\n");
            repaired = normalized.Substring(0, afterOpenBrace) + coroutineReplacement + normalized.Substring(afterCloseBrace);
            if (!hasDirectBypass)
            {
                int processStart = tokens[launch].Index;
                if (processStart >= afterCloseBrace)
                    processStart += coroutineReplacement.Length - (afterCloseBrace - afterOpenBrace);
                repaired = repaired.Insert(processStart,
                    AddedDirectBypass.Replace("\r\n", "\n").TrimStart() + "\n\n            ");
            }

            return true;
        }

        private static bool MatchesLaunch(Match[] tokens, int start)
        {
            if (!MatchCode(tokens, start, LaunchSetup, out int arguments) ||
                !ReadQuotedString(tokens, arguments, out int afterArgument, out string argument) ||
                !Regex.IsMatch(argument, @"(?:^|\s|""|')--get-url(?:\s|""|')") ||
                !MatchCode(tokens, afterArgument, ";", out int next))
                return false;

            if (MatchCode(tokens, next, "Debug.Log(", out int log) ||
                MatchCode(tokens, next, "UnityEngine.Debug.Log(", out log))
            {
                if (!ReadQuotedString(tokens, log, out int afterMessage, out _) ||
                    !MatchCode(tokens, afterMessage, ");", out next))
                    return false;
            }

            return MatchCode(tokens, next, LaunchAndCall, out _);
        }

        private static bool ReadQuotedString(Match[] tokens, int start, out int end, out string value)
        {
            if (start < tokens.Length && tokens[start].Value == "$")
                start++;
            end = start + 1;
            value = start < tokens.Length ? tokens[start].Value : string.Empty;
            return value.StartsWith("\"", StringComparison.Ordinal) || value.StartsWith("@\"", StringComparison.Ordinal);
        }

        // The entry callback is referenced as a method group. The coroutine has exactly one call.
        // Refuse overloaded or conditionally compiled definitions since their wiring is ambiguous.
        private static bool TryFindMethod(Match[] tokens, string name, int expectedOccurrences,
            string declaration, out int body)
        {
            body = -1;
            int occurrences = 0;
            int conditionalDepth = 0;
            for (int index = 0; index + 1 < tokens.Length; index++)
            {
                Match token = tokens[index];
                if (token.Groups["conditional"].Success)
                {
                    conditionalDepth += token.Groups["endif"].Success ? -1 : 1;
                    continue;
                }
                if (token.Value != name || tokens[index + 1].Value != "(")
                    continue;

                occurrences++;
                if (conditionalDepth == 0 && MatchCode(tokens, index - 2, declaration, out int start))
                    body = start;
            }
            return occurrences == expectedOccurrences && body >= 0;
        }

        private static bool MatchCode(Match[] source, int start, string template, out int end)
        {
            end = start;
            if (start < 0)
                return false;
            foreach (Match token in CodeToken.Matches(template))
            {
                if (token.Groups["comment"].Success)
                    continue;
                if (end >= source.Length || source[end].Value != token.Value)
                    return false;
                end++;
            }

            return true;
        }

        // Patterns and the repair are based on the upstream 1.5.0–1.7.0 resolver (ISC).
        // See THIRD_PARTY_NOTICES.md.
        private const string CallbackStart = @"static void ResolveURLCallback(VRCUrl url, int resolution, UnityEngine.Object videoPlayer, Action<string> urlResolvedCallback, Action<VideoError> errorCallback)
        {
            int e = SessionState.GetInt(forceVideoErrorKey, -1);
            if (e > -1)
            {
                errorCallback.Invoke((VideoError)e);
                return;
            }";

        private const string OriginalDirectBypass = @"            if (!url.ToString().StartsWith(""https://""))
            {
                urlResolvedCallback(url.ToString());
                return;
            }";

        private const string AddedDirectBypass = @"            // Non-HTTPS streams are already resolved and go directly to the player.
            if (!url.ToString().StartsWith(""https://"", StringComparison.OrdinalIgnoreCase))
            {
                urlResolvedCallback(url.ToString());
                return;
            }";

        private const string LaunchSetup = @"            System.Diagnostics.Process ytdlProcess = new System.Diagnostics.Process();
            ytdlProcess.StartInfo.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
            ytdlProcess.StartInfo.CreateNoWindow = true;
            ytdlProcess.StartInfo.UseShellExecute = false;
            ytdlProcess.StartInfo.RedirectStandardOutput = true;
            ytdlProcess.StartInfo.RedirectStandardError = true;
            ytdlProcess.StartInfo.FileName = youtubeDLPath;
            ytdlProcess.StartInfo.Arguments =";

        private const string LaunchAndCall = @"            ytdlProcess.Start();
            runningYTDLProcesses.Add(ytdlProcess);

            ((MonoBehaviour)videoPlayer).StartCoroutine(URLResolveCoroutine(url.ToString(), ytdlProcess, videoPlayer, urlResolvedCallback, errorCallback));

            registeredBehaviours.Add((MonoBehaviour)videoPlayer);
        }";

        private const string CoroutineStart = @"static IEnumerator URLResolveCoroutine(string originalUrl, System.Diagnostics.Process ytdlProcess, UnityEngine.Object videoPlayer, Action<string> urlResolvedCallback, Action<VideoError> errorCallback)
        {";

        private const string BrokenCoroutine = @"            // only process https links through YTDL.
            if (!originalUrl.StartsWith(""https://""))
            {
                urlResolvedCallback(originalUrl);
                yield return null;
            }

            while (!ytdlProcess.HasExited)
                yield return new WaitForSeconds(0.1f);

            runningYTDLProcesses.Remove(ytdlProcess);

            // STDOUT handles the resulting URL
            var stdout = ytdlProcess.StandardOutput;
            // STDERR handles any failure messages
            var stderr = ytdlProcess.StandardError;
            string line = """";
            bool foundError = false;
            // check for all possible errors
            while (!stderr.EndOfStream)
            {
                line = stderr.ReadLine();
                // skip empty lines
                if (string.IsNullOrWhiteSpace(line)) continue;
                foundError = line.StartsWith(ErrorText);
                if (foundError) break;
            }

            if (foundError)
            {
                Debug.LogError($""[<color=#9C6994>Video Playback</color>] {line.Substring(ErrorText.Length)}"");
                errorCallback(VideoError.PlayerError);
                yield return null;
            }

            while (!foundError && !stdout.EndOfStream)
            {
                line = stdout.ReadLine();
                if (string.IsNullOrWhiteSpace(line)) continue;
                // only care about the first resolved URL
                if (line.StartsWith(""https://"")) break;
            }

            // Valid URL was found
            if (!string.IsNullOrWhiteSpace(line))
            {
                Debug.Log($""[<color=#9C6994>Video Playback</color>] URL '{originalUrl}' resolved to '{line}'"");
                urlResolvedCallback(line);
            }
            else
            {
                // this usually shouldn't be reached but just in case...
                Debug.LogError($""[<color=#9C6994>Video Playback</color>] Failed to resolved URL '{originalUrl}'. No error detected."");
                errorCallback(VideoError.InvalidURL);
            }
        }";

        private const string RepairedCoroutine = @"            while (!ytdlProcess.HasExited)
                yield return new WaitForSeconds(0.1f);

            runningYTDLProcesses.Remove(ytdlProcess);

            var stderr = ytdlProcess.StandardError;
            string resolverError = null;
            string lastStderrLine = null;
            while (!stderr.EndOfStream)
            {
                string line = stderr.ReadLine().Trim();
                if (line.Length == 0) continue;
                lastStderrLine = line;
                if (line.StartsWith(ErrorText, StringComparison.OrdinalIgnoreCase))
                    resolverError = line.Substring(ErrorText.Length).TrimStart();
            }

            if (ytdlProcess.ExitCode != 0 || resolverError != null)
            {
                string message = resolverError ?? lastStderrLine ?? $""yt-dlp exited with code {ytdlProcess.ExitCode}."";
                Debug.LogError($""[<color=#9C6994>Video Playback</color>] {message}"");
                errorCallback(VideoError.PlayerError);
                yield break;
            }

            var stdout = ytdlProcess.StandardOutput;
            while (!stdout.EndOfStream)
            {
                string line = stdout.ReadLine().Trim();
                if (!Uri.TryCreate(line, UriKind.Absolute, out Uri mediaUrl) || !mediaUrl.IsWellFormedOriginalString() ||
                    (mediaUrl.Scheme != Uri.UriSchemeHttp && mediaUrl.Scheme != Uri.UriSchemeHttps))
                    continue;

                Debug.Log($""[<color=#9C6994>Video Playback</color>] URL '{originalUrl}' resolved to '{line}'"");
                urlResolvedCallback(line);
                yield break;
            }

            Debug.LogError($""[<color=#9C6994>Video Playback</color>] Failed to resolve URL '{originalUrl}'. yt-dlp returned no valid HTTP(S) URL."");
            errorCallback(VideoError.InvalidURL);
        }";
    }
}
