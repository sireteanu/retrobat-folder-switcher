using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace RetroBatFolderSwitcher
{
    /// <summary>
    /// Sync inputs can be a .vhdx (or .vhd) disk image instead of a folder: it is mounted read-only,
    /// mirrored like a folder, then unmounted. Mounting needs admin rights, so when the app isn't
    /// elevated it starts one elevated copy of itself (--vhdx-helper) for the whole sync run: one UAC
    /// prompt, and the helper unmounts everything when the run ends or the app goes away.
    /// </summary>
    internal static class Vhdx
    {
        public static bool IsImage(string path)
        {
            string ext = Path.GetExtension((path ?? "").Trim().Trim('"'));
            return ext.Equals(".vhdx", StringComparison.OrdinalIgnoreCase) || ext.Equals(".vhd", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        // ---------- PowerShell (runs elevated) ----------

        private const string MountScript =
            "$ErrorActionPreference='Stop';" +
            "$p=$env:RBFS_IMG; $ours=$false;" +
            "$i=Get-DiskImage -ImagePath $p;" +
            "if(-not $i.Attached){ $i=Mount-DiskImage -ImagePath $p -Access ReadOnly -PassThru; $ours=$true; Start-Sleep -Milliseconds 800 };" +
            "$d=$i | Get-Disk;" +
            "$v=$d | Get-Partition | Get-Volume | Where-Object { $_.DriveLetter } | Select-Object -First 1;" +
            "if(-not $v){ $pt=$d | Get-Partition | Where-Object { $_.Type -ne 'Reserved' -and $_.Size -gt 100MB } | Select-Object -First 1;" +
            "  if(-not $pt){ throw 'no usable partition in the image' };" +
            "  $pt | Add-PartitionAccessPath -AssignDriveLetter; Start-Sleep -Milliseconds 500; $v=$pt | Get-Volume };" +
            "if(-not $v.DriveLetter){ throw 'Windows gave the image no drive letter' };" +
            "Write-Output ('RESULT|' + $v.DriveLetter + '|' + $ours)";

        private const string DismountScript =
            "$ErrorActionPreference='Stop'; Dismount-DiskImage -ImagePath $env:RBFS_IMG | Out-Null; Write-Output 'RESULT|ok'";

        private static string PowerShell(string script, string image, out string error)
        {
            error = null;
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script.Replace("\"", "\\\"") + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            psi.EnvironmentVariables["RBFS_IMG"] = image;
            using (var p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit();
                string line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("RESULT|"));
                if (line != null) return line.Substring(7);
                error = FirstLine(err) ?? FirstLine(output) ?? ("PowerShell exit code " + p.ExitCode);
                return null;
            }
        }

        private static string FirstLine(string s) =>
            (s ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);

        /// <summary>Mounts read-only (or uses it if already mounted). Returns "X:\" or null with an error.</summary>
        private static string MountLocal(string image, out bool ours, out string error)
        {
            ours = false;
            string r = PowerShell(MountScript, image, out error);
            if (r == null) return null;
            var parts = r.Split('|');
            ours = parts.Length > 1 && parts[1].Equals("True", StringComparison.OrdinalIgnoreCase);
            return parts[0] + ":\\";
        }

        private static void DismountLocal(string image, Action<string> log)
        {
            string err;
            if (PowerShell(DismountScript, image, out err) == null) log?.Invoke("Couldn't unmount " + image + ": " + err);
        }

        // ---------- a mount session for one sync run ----------

        public sealed class Session : IDisposable
        {
            /// <summary>image path -> root ("X:\") for the images that mounted.</summary>
            public readonly Dictionary<string, string> Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            /// <summary>image path -> why it didn't mount.</summary>
            public readonly Dictionary<string, string> Errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal readonly List<string> Ours = new List<string>();
            internal string DoneFile;
            internal Process Helper;
            internal Action<string> Log;

            public void Dispose()
            {
                if (DoneFile != null)
                {
                    try { File.WriteAllText(DoneFile, "done"); } catch { }
                    try { Helper?.WaitForExit(60000); } catch { }
                    string outFile = Path.ChangeExtension(DoneFile, ".out");
                    try
                    {
                        foreach (var l in File.ReadAllLines(outFile).Where(l => l.StartsWith("UNMOUNT-ERR\t")))
                            Log?.Invoke("Couldn't unmount: " + l.Substring(12));
                    }
                    catch { }
                    foreach (var f in new[] { DoneFile, outFile, Path.ChangeExtension(DoneFile, ".req") })
                        try { File.Delete(f); } catch { }
                    DoneFile = null;
                }
                else
                {
                    foreach (var img in Ours) { Log?.Invoke("Unmounting " + img); DismountLocal(img, Log); }
                    Ours.Clear();
                }
            }
        }

        /// <summary>Mounts every image read-only. Asks for admin rights once when the app isn't elevated.</summary>
        public static Session Open(IEnumerable<string> images, Action<string> log, Func<bool> stop)
        {
            var list = images.Select(i => i.Trim().Trim('"')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var s = new Session { Log = log };
            if (list.Count == 0) return s;

            if (IsAdmin())
            {
                foreach (var img in list)
                {
                    log("Mounting " + img + " (read-only)...");
                    bool ours; string err;
                    string root = MountLocal(img, out ours, out err);
                    if (root == null) { s.Errors[img] = err; continue; }
                    s.Roots[img] = root;
                    if (ours) s.Ours.Add(img);
                    log("Mounted at " + root + (ours ? "" : " (it was already mounted - it stays mounted afterwards)"));
                }
                return s;
            }

            string baseName = Path.Combine(Path.GetTempPath(), "rbfs-vhdx-" + Guid.NewGuid().ToString("N"));
            string req = baseName + ".req", outFile = baseName + ".out";
            File.WriteAllLines(req, new[] { Process.GetCurrentProcess().Id.ToString() }.Concat(list));
            log("Mounting " + list.Count + " disk image(s) needs admin rights - answer the Windows prompt...");
            Process helper;
            try
            {
                helper = Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,
                    "--vhdx-helper \"" + req + "\"") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                try { File.Delete(req); } catch { }
                foreach (var img in list) s.Errors[img] = "admin rights were refused";
                return s;
            }
            s.Helper = helper;
            s.DoneFile = baseName + ".done";

            // wait for the helper's READY (or its exit)
            var sw = Stopwatch.StartNew();
            while (true)
            {
                string[] lines = null;
                try { if (File.Exists(outFile)) lines = ReadShared(outFile); } catch { }
                if (lines != null && lines.Contains("READY"))
                {
                    foreach (var l in lines)
                    {
                        var p = l.Split('\t');
                        if (p[0] == "OK" && p.Length >= 4)
                        {
                            s.Roots[p[1]] = p[2];
                            log("Mounted " + p[1] + " at " + p[2] + (p[3] == "1" ? "" : " (it was already mounted - it stays mounted afterwards)"));
                        }
                        else if (p[0] == "ERR" && p.Length >= 3) s.Errors[p[1]] = p[2];
                    }
                    break;
                }
                if (helper.HasExited || stop() || sw.Elapsed > TimeSpan.FromMinutes(5))
                {
                    foreach (var img in list.Where(i => !s.Roots.ContainsKey(i)))
                        s.Errors[img] = helper.HasExited ? "the admin helper stopped before mounting" : "stopped";
                    break;
                }
                Thread.Sleep(300);
            }
            return s;
        }

        private static string[] ReadShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs, Encoding.UTF8))
                return r.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>The elevated helper: mounts, reports, waits for the app to finish, unmounts what it mounted.</summary>
        public static int RunHelper(string req)
        {
            string baseName = Path.ChangeExtension(req, null);
            string outFile = baseName + ".out", done = baseName + ".done";
            string[] lines;
            try { lines = File.ReadAllLines(req); } catch { return 1; }
            int parentPid; int.TryParse(lines.FirstOrDefault(), out parentPid);
            var ours = new List<string>();
            var report = new StringBuilder();
            foreach (var img in lines.Skip(1).Where(l => l.Trim().Length > 0))
            {
                bool mine; string err;
                string root = MountLocal(img, out mine, out err);
                if (root == null) report.Append("ERR\t").Append(img).Append('\t').Append((err ?? "").Replace('\t', ' ')).Append("\r\n");
                else
                {
                    report.Append("OK\t").Append(img).Append('\t').Append(root).Append('\t').Append(mine ? "1" : "0").Append("\r\n");
                    if (mine) ours.Add(img);
                }
            }
            report.Append("READY\r\n");
            File.WriteAllText(outFile, report.ToString(), Encoding.UTF8);

            Process parent = null;
            try { parent = Process.GetProcessById(parentPid); } catch { }
            while (!File.Exists(done))
            {
                try { if (parent == null || parent.HasExited) break; } catch { break; }
                Thread.Sleep(500);
            }
            var bye = new StringBuilder();
            foreach (var img in ours)
            {
                string err;
                if (PowerShell(DismountScript, img, out err) == null) bye.Append("UNMOUNT-ERR\t").Append(img).Append(": ").Append(err).Append("\r\n");
            }
            bye.Append("BYE\r\n");
            try { File.AppendAllText(outFile, bye.ToString(), Encoding.UTF8); } catch { }
            return 0;
        }
    }
}
