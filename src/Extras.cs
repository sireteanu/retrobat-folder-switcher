using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace RetroBatFolderSwitcher
{
    // ================= Network paths =================

    internal static class Paths
    {
        /// <summary>Default NAS share (the old X: drive).</summary>
        public const string Nas = @"\\192.168.1.6\Emulation";

        /// <summary>RetroBat's folders of links that romm-tools builds on the server (one per place).</summary>
        public const string RomLinks = @"\\192.168.1.6\app_data\romm-tools\rom-links\retrobat";

        private static readonly Regex DrivePath = new Regex(@"^([A-Za-z]):\\(.*)$");

        /// <summary>
        /// Replaces mapped-drive paths with \\server\share paths, so nothing depends on drive letters:
        /// any currently mapped network drive is converted to its share, and the old X: (NAS) and
        /// Z:\Sync\Platform\RetroBat\NETWORK paths are converted when those drives aren't there.
        /// </summary>
        public static void MigrateToNetworkPaths(Config c, Action<string> log)
        {
            string nas = string.IsNullOrWhiteSpace(c.NasShare) ? Nas : c.NasShare.Trim().TrimEnd('\\');
            var present = new HashSet<char>();
            try { foreach (var d in DriveInfo.GetDrives()) present.Add(char.ToUpperInvariant(d.Name[0])); } catch { }

            Func<string, string> convert = p =>
            {
                if (string.IsNullOrWhiteSpace(p)) return p;
                var m = DrivePath.Match(p.Trim());
                if (!m.Success) return p;
                char letter = char.ToUpperInvariant(m.Groups[1].Value[0]);
                string rest = m.Groups[2].Value;

                string share = Drives.MappedShare(letter);
                if (share != null) return share.TrimEnd('\\') + (rest.Length > 0 ? "\\" + rest : "");
                if (present.Contains(letter)) return p; // a real local drive: leave it

                if (letter == 'X') return nas + (rest.Length > 0 ? "\\" + rest : "");
                const string oldNetwork = @"Sync\Platform\RetroBat\NETWORK";
                if (letter == 'Z' && rest.StartsWith(oldNetwork, StringComparison.OrdinalIgnoreCase))
                    return nas + @"\sets\mapping\retrobat\NETWORK" + rest.Substring(oldNetwork.Length);
                return p;
            };

            int changed = 0;
            Func<string, string> conv = p =>
            {
                string n = convert(p);
                if (!string.Equals(n, p, StringComparison.Ordinal)) { changed++; log?.Invoke("Path updated: " + p + "  ->  " + n); }
                return n;
            };

            foreach (var l in c.Libraries)
            {
                l.Output = conv(l.Output);
                l.Sources = (l.Sources ?? new List<string>()).Select(conv).ToList();
            }
            foreach (var j in c.RomSyncs.Concat(c.MediaSyncs))
            {
                j.Source = conv(j.Source);
                j.Destination = conv(j.Destination);
            }
            c.MediaFolder = conv(c.MediaFolder);
            c.MediaRomFolders = c.MediaRomFolders.Select(conv).ToList();
            c.DockedFolder = conv(c.DockedFolder);
            c.HomeFolder = conv(c.HomeFolder);
            c.DefaultFolder = conv(c.DefaultFolder);
            if (changed > 0) log?.Invoke(changed + " path(s) now use network addresses instead of drive letters - press Save to keep them.");
        }
    }

    // ================= Small state file (sync history, flags) =================

    public class SyncRun
    {
        public string Time { get; set; } = "";
        public int Code { get; set; }
        public string Result { get; set; } = "";
    }

    public class AppState
    {
        public Dictionary<string, SyncRun> SyncRuns { get; set; } = new Dictionary<string, SyncRun>();
        /// <summary>True when this app turned "Parse gamelists only" on, so it may turn it off again.</summary>
        public bool ParseGamelistOnlySetByApp { get; set; }
    }

    /// <summary>FolderSwitcher.state.json next to the exe: things the app remembers, not settings.</summary>
    internal static class StateStore
    {
        private static readonly object Lock = new object();
        private static string FilePath => Path.Combine(Program.ExeDir, "FolderSwitcher.state.json");

        public static AppState Load()
        {
            lock (Lock)
            {
                try
                {
                    if (File.Exists(FilePath))
                    {
                        var s = new JavaScriptSerializer().Deserialize<AppState>(File.ReadAllText(FilePath)) ?? new AppState();
                        if (s.SyncRuns == null) s.SyncRuns = new Dictionary<string, SyncRun>();
                        return s;
                    }
                }
                catch { }
                return new AppState();
            }
        }

        public static void Update(Action<AppState> change)
        {
            lock (Lock)
            {
                var s = Load();
                change(s);
                try { File.WriteAllText(FilePath, ConfigStore.Pretty(new JavaScriptSerializer().Serialize(s)) + "\r\n", new UTF8Encoding(false)); }
                catch { }
            }
        }

        public static string SyncKey(bool media, SyncJob j) =>
            (media ? "media" : "rom") + "|" + (j.Source ?? "").Trim().ToLowerInvariant() + "|" + (j.Destination ?? "").Trim().ToLowerInvariant();
    }

    // ================= EmulationStation settings =================

    internal static class EsSettings
    {
        public static string FileFor(string rbDir) => Path.Combine(rbDir, "emulationstation", ".emulationstation", "es_settings.cfg");

        private static readonly Regex Setting = new Regex(@"<bool\s+name=""ParseGamelistOnly""\s+value=""(true|false)""\s*/>", RegexOptions.IgnoreCase);

        /// <summary>Current value, or null if the file or setting is missing.</summary>
        public static bool? GetParseGamelistOnly(string rbDir)
        {
            try
            {
                string f = FileFor(rbDir);
                if (!File.Exists(f)) return null;
                var m = Setting.Match(File.ReadAllText(f));
                return m.Success ? (bool?)(m.Groups[1].Value.ToLowerInvariant() == "true") : null;
            }
            catch { return null; }
        }

        /// <summary>Sets "Parse gamelists only". Only this one line is changed; a backup is kept the first time.</summary>
        public static bool SetParseGamelistOnly(string rbDir, bool on, Action<string> log)
        {
            string f = FileFor(rbDir);
            if (!File.Exists(f))
            {
                log("EmulationStation settings not found (" + f + ") - start RetroBat once so it creates them.");
                return false;
            }
            string text = File.ReadAllText(f);
            string line = "<bool name=\"ParseGamelistOnly\" value=\"" + (on ? "true" : "false") + "\" />";
            string updated;
            if (Setting.IsMatch(text)) updated = Setting.Replace(text, line, 1);
            else if (text.Contains("</config>")) updated = text.Replace("</config>", "\t" + line + "\r\n</config>");
            else updated = text.TrimEnd() + "\r\n" + line + "\r\n";
            if (updated == text) return true;

            string backup = f + ".folderswitcher.bak";
            if (!File.Exists(backup)) File.Copy(f, backup);
            File.WriteAllText(f, updated, new UTF8Encoding(false));
            log("EmulationStation: 'Parse gamelists only' turned " + (on ? "on" : "off") + ".");
            return true;
        }
    }

    // ================= Network systems while away =================

    internal static class NetworkSystems
    {
        public const string OfflineSuffix = ".offline";

        /// <summary>
        /// In the roms folder: when the server isn't local, renames links that point to network locations to
        /// "&lt;system&gt;.offline" so EmulationStation skips them (no network timeouts); when it is local, renames them back.
        /// Only links are renamed; nothing is deleted. Returns how many network systems are visible afterwards.
        /// </summary>
        public static int Update(string folder, bool serverLocal, bool hide, bool dryRun, Action<string> log)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return 0;
            string[] entries;
            try { entries = Directory.GetDirectories(folder); } catch { return 0; }

            int visible = 0, hidden = 0, restored = 0;
            foreach (var dir in entries)
            {
                if (!Links.IsLink(dir)) continue;
                string name = Path.GetFileName(dir);
                string target = Junction.GetTarget(dir);
                bool network = target != null && Links.IsNetworkPath(target);
                bool isOffline = name.EndsWith(OfflineSuffix, StringComparison.OrdinalIgnoreCase);

                if (isOffline)
                {
                    if (!serverLocal || !hide) continue;
                    string restoredPath = Path.Combine(folder, name.Substring(0, name.Length - OfflineSuffix.Length));
                    if (Directory.Exists(restoredPath) || Links.IsLink(restoredPath)) continue;
                    if (!dryRun) TryMove(dir, restoredPath, log);
                    restored++;
                    if (network) visible++;
                }
                else if (network)
                {
                    if (hide && !serverLocal)
                    {
                        string offlinePath = dir + OfflineSuffix;
                        if (!Directory.Exists(offlinePath) && !Links.IsLink(offlinePath))
                        {
                            if (!dryRun) TryMove(dir, offlinePath, log);
                            hidden++;
                            continue;
                        }
                    }
                    visible++;
                }
            }
            if (hidden > 0) log((dryRun ? "Dry run: would hide " : "Hid ") + hidden + " network system(s) - the home server isn't on the local network.");
            if (restored > 0) log((dryRun ? "Dry run: would restore " : "Restored ") + restored + " network system(s).");
            return visible;
        }

        private static void TryMove(string from, string to, Action<string> log)
        {
            try { Directory.Move(from, to); } // moves the link itself
            catch (Exception ex) { log("Could not rename " + from + ": " + ex.Message); }
        }
    }

    // ================= Update check =================

    internal static class Updater
    {
        public const string ReleasesPage = "https://github.com/sireteanu/retrobat-folder-switcher/releases/latest";
        private const string Api = "https://api.github.com/repos/sireteanu/retrobat-folder-switcher/releases/latest";

        public static Version Current
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        public static bool TryGetLatest(out Version latest, out string url) => TryGetLatest(out latest, out url, out _);

        /// <summary>Asks GitHub for the latest release (and its zip). Returns false if it can't tell.</summary>
        public static bool TryGetLatest(out Version latest, out string url, out string zipUrl)
        {
            latest = null;
            url = ReleasesPage;
            zipUrl = null;
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
                var req = (HttpWebRequest)WebRequest.Create(Api);
                req.UserAgent = "RetroBatFolderSwitcher";
                req.Accept = "application/vnd.github+json";
                req.Timeout = 8000;
                using (var resp = req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream()))
                {
                    var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(r.ReadToEnd());
                    string tag = d != null && d.TryGetValue("tag_name", out object t) ? t as string : null;
                    if (d != null && d.TryGetValue("html_url", out object u) && u is string s) url = s;
                    if (d != null && d.TryGetValue("assets", out object a) && a is System.Collections.IEnumerable assets && !(a is string))
                        foreach (var item in assets)
                            if (item is Dictionary<string, object> asset && asset.TryGetValue("name", out object n) && n is string name
                                && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && asset.TryGetValue("browser_download_url", out object du))
                            { zipUrl = du as string; break; }
                    if (tag == null || !Version.TryParse(tag.TrimStart('v', 'V'), out Version v)) return false;
                    latest = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
                    return true;
                }
            }
            catch { return false; }
        }

        private static string ExePath => Assembly.GetExecutingAssembly().Location;

        /// <summary>Removes the previous version left behind by an update (it can't be deleted while it runs).</summary>
        public static void CleanUpOld()
        {
            try { string old = ExePath + ".old"; if (File.Exists(old)) File.Delete(old); } catch { }
        }

        /// <summary>
        /// Downloads the release zip, swaps the exe (the running one is renamed to .old - Windows allows
        /// renaming a running exe, not overwriting it) and returns the path of the new exe.
        /// Settings (FolderSwitcher.json and the state file) are separate files and stay as they are.
        /// </summary>
        public static string Install(string zipUrl, Action<string> log)
        {
            string exe = ExePath, dir = Path.GetDirectoryName(exe);
            string tmpZip = Path.Combine(Path.GetTempPath(), "rbfs-update-" + Guid.NewGuid().ToString("N") + ".zip");
            string tmpExe = exe + ".new";
            try
            {
                log("Downloading " + zipUrl);
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "RetroBatFolderSwitcher";
                    wc.DownloadFile(zipUrl, tmpZip);
                }
                using (var zip = System.IO.Compression.ZipFile.OpenRead(tmpZip))
                {
                    var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals("RetroBatFolderSwitcher.exe", StringComparison.OrdinalIgnoreCase))
                                ?? zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                    if (entry == null) throw new InvalidOperationException("the download has no .exe in it");
                    if (File.Exists(tmpExe)) File.Delete(tmpExe);
                    using (var src = entry.Open())
                    using (var dst = File.Create(tmpExe)) src.CopyTo(dst);
                }
                var ver = FileVersionInfo.GetVersionInfo(tmpExe);
                log("Downloaded version " + ver.FileVersion);
                string old = exe + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(exe, old);
                try { File.Move(tmpExe, exe); }
                catch { File.Move(old, exe); throw; }     // put the running version back
                log("Installed. Restarting...");
                return exe;
            }
            finally
            {
                try { File.Delete(tmpZip); } catch { }
                try { if (File.Exists(tmpExe)) File.Delete(tmpExe); } catch { }
            }
        }
    }
}
