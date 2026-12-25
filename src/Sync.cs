using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RetroBatFolderSwitcher
{
    /// <summary>One robocopy mirror job.</summary>
    public class SyncJob
    {
        public string Source { get; set; } = "";
        public string Destination { get; set; } = "";
        /// <summary>Folder names to skip (/XD). Rom syncs always skip "media" on top of these.</summary>
        public List<string> Exclude { get; set; } = new List<string>();

        public SyncJob Clone() => new SyncJob
        {
            Source = Source, Destination = Destination, Exclude = new List<string>(Exclude ?? new List<string>())
        };

        public static List<SyncJob> DefaultRomSyncs() => new List<SyncJob>
        {
            new SyncJob { Source = Paths.RomLinks + @"\drive",  Destination = @"C:\Games\Roms" },
            new SyncJob { Source = Paths.RomLinks + @"\sdcard", Destination = @"E:\Roms" },
        };

        public static List<SyncJob> DefaultMediaSyncs() => new List<SyncJob>
        {
            new SyncJob
            {
                Source = Paths.RomLinks + @"\media", Destination = @"C:\Games\RetroBat\media",
                Exclude = new List<string> { "bezel", "boxback", "fanarts", "manuals", "mix", "videos", "screenshots", "box2d", "titles" }
            },
        };
    }

    internal static class Robocopy
    {
        public const string RomExclude = "media";

        /// <summary>Folder names separated by spaces, commas or semicolons. Quote names that contain spaces.</summary>
        public static List<string> ParseExcludes(string text) =>
            System.Text.RegularExpressions.Regex.Matches(text ?? "", "\"([^\"]+)\"|[^\\s,;\"]+")
                .Cast<System.Text.RegularExpressions.Match>()
                .Select(m => (m.Groups[1].Success ? m.Groups[1].Value : m.Value).Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public static List<string> ExcludesFor(SyncJob job, bool romSync)
        {
            var list = new List<string>();
            if (romSync) list.Add(RomExclude);
            foreach (var x in job.Exclude ?? new List<string>())
                if (!string.IsNullOrWhiteSpace(x) && !list.Contains(x.Trim(), StringComparer.OrdinalIgnoreCase))
                    list.Add(x.Trim());
            return list;
        }

        /// <summary>
        /// A copy of the job that also skips the outputs of other jobs sitting inside its output
        /// (D:\Roms and a disk-image job into D:\Roms\segaer): /MIR would otherwise delete them.
        /// </summary>
        public static SyncJob WithNestedOutputs(SyncJob job, IEnumerable<SyncJob> all)
        {
            var copy = job.Clone();
            string mine = Norm(job.Destination);
            if (mine.Length == 0) return copy;
            foreach (var o in all)
            {
                string other = Norm(o.Destination);
                if (other.Length > mine.Length && other.StartsWith(mine + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    // robocopy's /XD matches a full path only against the INPUT side, so it doesn't stop /MIR
                    // from deleting that folder in the output; a plain folder name is matched on both sides
                    string leaf = System.IO.Path.GetFileName(other);
                    if (!copy.Exclude.Contains(leaf, StringComparer.OrdinalIgnoreCase)) copy.Exclude.Add(leaf);
                }
            }
            return copy;
        }

        private static string Norm(string p)
        {
            p = (p ?? "").Trim().Trim('"');
            try { if (p.Length > 0) p = System.IO.Path.GetFullPath(p); } catch { }
            return p.TrimEnd('\\');
        }

        /// <param name="fromImage">The input is a mounted disk image: it's a whole system folder, so its media/ is copied too.</param>
        public static string BuildArgs(SyncJob job, bool romSync, string options, bool preview, bool fromImage = false)
        {
            romSync = romSync && !fromImage && !Vhdx.IsImage(job.Source);
            var sb = new StringBuilder();
            sb.Append(QuotePath(job.Source)).Append(' ').Append(QuotePath(job.Destination)).Append(" /MIR");
            var ex = ExcludesFor(job, romSync);
            if (ex.Count > 0) sb.Append(" /XD ").Append(string.Join(" ", ex.Select(QuoteArg)));
            if (!string.IsNullOrWhiteSpace(options)) sb.Append(' ').Append(options.Trim());
            if (preview) sb.Append(" /L");
            return sb.ToString();
        }

        /// <summary>
        /// Copying from a drive root (a mounted image) gives the output folder the root's Hidden and System
        /// attributes, so Explorer doesn't show it. Clears them.
        /// </summary>
        public static void Unhide(string folder, Action<string> log)
        {
            try
            {
                string p = (folder ?? "").Trim().Trim('"');
                if (!System.IO.Directory.Exists(p)) return;
                var a = System.IO.File.GetAttributes(p);
                var hs = System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System;
                if ((a & hs) != 0)
                {
                    System.IO.File.SetAttributes(p, a & ~hs);
                    log("==== made " + p + " visible again (copying from a drive root hides the folder)");
                }
            }
            catch (Exception ex) { log("could not unhide " + folder + ": " + ex.Message); }
        }

        /// <summary>Quotes a path for robocopy. A trailing backslash would escape the closing quote, so it is removed.</summary>
        internal static string QuotePath(string p)
        {
            p = (p ?? "").Trim().Trim('"');
            if (p.Length > 3) p = p.TrimEnd('\\');
            if (p.Length == 3 && p.EndsWith(":\\")) p = p + "."; // "C:\" -> "C:\."
            return "\"" + p + "\"";
        }

        private static string QuoteArg(string a) => a.IndexOfAny(new[] { ' ', '\t' }) >= 0 ? "\"" + a + "\"" : a;

        /// <summary>The disk images (.vhdx/.vhd) at the top of a folder - romm-tools links them there.</summary>
        public static List<string> ImagesIn(string folder)
        {
            var list = new List<string>();
            try
            {
                string f = (folder ?? "").Trim().Trim('"');
                if (Directory.Exists(f))
                    list.AddRange(Directory.GetFiles(f).Where(Vhdx.IsImage).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            }
            catch { }
            return list;
        }

        /// <summary>After a disk image is mounted: a reason not to mirror its root, or null.</summary>
        public static string CheckMounted(string root, string dst)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(root).Any())
                    return "the disk image is empty - mirroring it would empty " + dst;
            }
            catch (Exception ex) { return "cannot read the mounted image: " + ex.Message; }
            return null;
        }

        /// <summary>Returns a reason not to run this mirror, or null if it looks safe.</summary>
        public static string Check(SyncJob job)
        {
            string src = (job.Source ?? "").Trim(), dst = (job.Destination ?? "").Trim();
            if (src.Length == 0) return "no input folder set";
            if (dst.Length == 0) return "no output folder set";

            string fs, fd;
            try { fs = Path.GetFullPath(src).TrimEnd('\\'); fd = Path.GetFullPath(dst).TrimEnd('\\'); }
            catch (Exception ex) { return "bad path: " + ex.Message; }

            if (fd.Length <= 2 || string.Equals(Path.GetPathRoot(fd)?.TrimEnd('\\'), fd, StringComparison.OrdinalIgnoreCase))
                return "the output can't be a whole drive (" + dst + ") - /MIR would delete everything else on it";
            if (Inside(fs, fd) || Inside(fd, fs))
                return "input and output can't be the same folder or inside each other";
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var bad in new[] { win, home })
                if (!string.IsNullOrEmpty(bad) && (string.Equals(fd, bad.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || Inside(bad.TrimEnd('\\'), fd)))
                    return "refusing to mirror into " + fd;

            if (Vhdx.IsImage(src))
                return File.Exists(src) ? null : "disk image not found: " + src + " (is the drive connected?)";
            if (!Directory.Exists(src)) return "input folder not found: " + src + " (is the drive connected?)";
            try
            {
                if (!Directory.EnumerateFileSystemEntries(src).Any())
                    return "input folder is empty - mirroring it would empty " + dst;
            }
            catch (Exception ex) { return "cannot read input folder: " + ex.Message; }
            return null;
        }

        /// <summary>True when 'inner' is 'outer' or inside it.</summary>
        private static bool Inside(string outer, string inner) =>
            string.Equals(outer, inner, StringComparison.OrdinalIgnoreCase) ||
            inner.StartsWith(outer + "\\", StringComparison.OrdinalIgnoreCase);

        public static string DescribeExit(int code)
        {
            if (code < 0) return "stopped";
            if (code >= 16) return "FAILED - serious error, nothing was copied (see the messages above)";
            if (code >= 8) return "FAILED - some files or folders could not be copied (listed below)";
            var parts = new List<string>();
            if ((code & 1) != 0) parts.Add("files copied");
            if ((code & 2) != 0) parts.Add("extra files in output removed");
            if ((code & 4) != 0) parts.Add("some mismatched files");
            return "OK - " + (parts.Count == 0 ? "already in sync, nothing to do" : string.Join(", ", parts));
        }

        /// <summary>
        /// Collects what a robocopy run did from its output: the summary table and every file that
        /// failed, so the log can end with a short summary instead of the reader digging through it.
        /// </summary>
        public sealed class RunReport
        {
            public readonly List<Tuple<string, string>> Failed = new List<Tuple<string, string>>(); // (path, reason)
            public readonly List<string> OddNames = new List<string>();      // names the server shows as short names
            public long[] Files, Bytes;                                       // Total Copied Skipped Mismatch FAILED Extras
            /// <summary>The input folder: failed files are listed relative to it.</summary>
            public string Base = "";
            private string _pendingPath, _pendingCode;
            private bool _expectReason;

            private static readonly System.Text.RegularExpressions.Regex ErrLine = new System.Text.RegularExpressions.Regex(
                @"ERROR (\d+) \(0x[0-9A-Fa-f]+\) (?:Copying|Deleting|Creating|Changing|Accessing|Scanning|Copying NTFS Security to|Opening)[^\\]*?(\\\\.+|[A-Za-z]:\\.+)$");
            // Samba's stand-in for a name Windows can't use: 5-6 characters, "~", one more (297TIT~9.TXT, _50SEC~3)
            internal static readonly System.Text.RegularExpressions.Regex Mangled = new System.Text.RegularExpressions.Regex(
                @"(^|\\)[A-Z0-9_\-!#$%&'()@^{}]{5,6}~[0-9A-Z](\.[A-Z0-9_]{1,3})?(\\|$)");

            public void Feed(string line)
            {
                string t = line.Trim();
                if (_expectReason)
                {
                    _expectReason = false;
                    if (t.Length > 0 && !t.StartsWith("ERROR", StringComparison.Ordinal))
                    {
                        string reason = _pendingCode == "123" ? "name not allowed on Windows" : t;
                        int i = Failed.FindIndex(x => string.Equals(x.Item1, _pendingPath, StringComparison.OrdinalIgnoreCase));
                        if (i >= 0) Failed[i] = Tuple.Create(_pendingPath, reason); else Failed.Add(Tuple.Create(_pendingPath, reason));
                        return;
                    }
                }
                var m = ErrLine.Match(t);
                if (m.Success)
                {
                    _pendingCode = m.Groups[1].Value;
                    _pendingPath = m.Groups[2].Value.Trim();
                    _expectReason = true;
                    if (!Failed.Any(x => string.Equals(x.Item1, _pendingPath, StringComparison.OrdinalIgnoreCase)))
                        Failed.Add(Tuple.Create(_pendingPath, "error " + _pendingCode));
                    return;
                }
                if (t.StartsWith("Files :", StringComparison.Ordinal)) { Files = Numbers(t.Substring(7)); return; }
                if (t.StartsWith("Bytes :", StringComparison.Ordinal)) { Bytes = Sizes(t.Substring(7)); return; }
                // "New File   1463   \\server\...\297TIT~9.TXT" in a preview: a name the copy will fail on
                int tab = line.LastIndexOf('\t');
                string path = tab >= 0 ? line.Substring(tab + 1).Trim() : "";
                if (path.Length > 0 && Mangled.IsMatch(path) && !OddNames.Contains(path) && OddNames.Count < 2000) OddNames.Add(path);
            }

            private static long[] Numbers(string s) =>
                s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(x => long.TryParse(x, out long v) ? v : -1).ToArray();

            // "540.387 g   0   540.382 g   0   4.78 m   0" -> bytes
            private static long[] Sizes(string s)
            {
                var tok = s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                var outv = new List<long>();
                for (int i = 0; i < tok.Length; i++)
                {
                    if (!double.TryParse(tok[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                        && !double.TryParse(tok[i], NumberStyles.Float, CultureInfo.CurrentCulture, out v)) continue;
                    double mul = 1;
                    if (i + 1 < tok.Length && tok[i + 1].Length == 1 && "kmgt".IndexOf(char.ToLowerInvariant(tok[i + 1][0])) >= 0)
                    {
                        mul = Math.Pow(1024, "kmgt".IndexOf(char.ToLowerInvariant(tok[i + 1][0])) + 1);
                        i++;
                    }
                    outv.Add((long)(v * mul));
                }
                return outv.ToArray();
            }

            private string Rel(string path)
            {
                string b = (Base ?? "").Trim().Trim('"').TrimEnd('\\');
                return b.Length > 0 && path.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase) ? path.Substring(b.Length + 1) : path;
            }

            public static string Size(long b) =>
                b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0") + " GB" :
                b >= 1L << 20 ? (b / (double)(1L << 20)).ToString("0.0") + " MB" :
                b >= 1024 ? (b / 1024.0).ToString("0") + " KB" : b + " bytes";

            /// <summary>The summary lines for the log.</summary>
            public IEnumerable<string> Summary(bool preview)
            {
                if (Files != null && Files.Length >= 6)
                {
                    string copied = Files[1] + " file(s)" + (Bytes != null && Bytes.Length >= 6 ? " (" + Size(Bytes[1]) + ")" : "");
                    yield return "==== summary: " + (preview ? "would copy " : "copied ") + copied +
                                 ", " + (preview ? "would delete " : "deleted ") + Files[5] +
                                 ", unchanged " + Files[2] + (Failed.Count > 0 || Files[4] > 0 ? ", FAILED " + Math.Max(Files[4], Failed.Count) : "");
                }
                if (Failed.Count > 0)
                {
                    int bad = Failed.Count(f => f.Item2 == "name not allowed on Windows");
                    yield return "==== " + Failed.Count + " file(s) failed" + (Failed.Count > 25 ? " - first 25:" : ":");
                    foreach (var f in Failed.Take(25)) yield return "       " + Rel(f.Item1) + "  -  " + f.Item2;
                    if (bad > 0)
                        yield return "==== " + bad + " of them have names Windows can't use (on the server they contain characters such as ? : * \" < > |). " +
                                     "Rename them on the server; Windows only sees a stand-in short name like 297TIT~9.TXT.";
                }
                else if (preview && OddNames.Count > 0)
                {
                    yield return "==== warning: " + OddNames.Count + " file(s) look like names Windows can't use (the server shows a stand-in short name). " +
                                 "The real copy will fail on them - rename them on the server first" + (OddNames.Count > 25 ? ". First 25:" : ":");
                    foreach (var n in OddNames.Take(25)) yield return "       " + Rel(n);
                }
            }
        }

        /// <summary>Runs robocopy, streaming every output line. Returns the exit code, or -1 if stopped.</summary>
        public static int Run(string args, Action<string> onLine, Func<bool> stopRequested)
        {
            Encoding enc;
            try { enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { enc = Encoding.Default; }

            var psi = new ProcessStartInfo("robocopy.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = enc,
                StandardErrorEncoding = enc
            };
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) onLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) onLine(e.Data); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                while (!p.WaitForExit(200))
                {
                    if (stopRequested())
                    {
                        try { p.Kill(); } catch { }
                        p.WaitForExit(5000);
                        return -1;
                    }
                }
                p.WaitForExit(); // flush remaining async output
                return p.ExitCode;
            }
        }
    }
}
