using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace RetroBatFolderSwitcher
{
    public class Config
    {
        /// <summary>RetroBat install folder. Empty = the folder this exe is in.</summary>
        public string RetroBatPath { get; set; } = "";
        public string RetroBatExe { get; set; } = "retrobat.exe";
        public string LaunchArguments { get; set; } = "";

        /// <summary>Name of the folder RetroBat reads (becomes a junction).</summary>
        public string LinkName { get; set; } = "roms";

        /// <summary>Rule 1 (Docked): all of these drives are connected (matched by name/serial, not letter).</summary>
        public bool DockedRuleEnabled { get; set; } = true;
        public List<DockDrive> DockDrives { get; set; } = new List<DockDrive>();
        public string DockedFolder { get; set; } = "roms-docked";

        /// <summary>Rule 2 (Home network): this server answers on a wired or Wi-Fi adapter (not through a VPN).</summary>
        public bool HomeRuleEnabled { get; set; } = true;
        public string HomeServer { get; set; } = "192.168.1.6";
        /// <summary>Optional: the server's hardware address, so a different network using the same IPs doesn't count.</summary>
        public string HomeServerMac { get; set; } = "";
        public string HomeFolder { get; set; } = "roms-local";

        /// <summary>Sync jobs only run when the home server is on the local network.</summary>
        public bool SyncOnlyOnHomeNetwork { get; set; } = true;

        /// <summary>Rule 3: everything else. The original roms folder is moved here on first run.</summary>
        public string DefaultFolder { get; set; } = "roms-default";

        // ---------- Library builder ----------

        /// <summary>Folders that get built out of per-system links to the source folders.</summary>
        public List<LibraryGroup> Libraries { get; set; } = LibraryGroup.Defaults();


        /// <summary>Auto (symlink, else junction), Symlink, or Junction.</summary>
        public string LinkType { get; set; } = "Auto";

        /// <summary>Add library links for new system folders before RetroBat is launched.</summary>
        public bool BuildLibrariesOnLaunch { get; set; } = false;

        // ---------- Media links ----------

        /// <summary>Add &lt;rom folder&gt;\&lt;system&gt;\media links before RetroBat is launched.</summary>
        public bool MediaLinksOnLaunch { get; set; } = false;
        /// <summary>Holds one folder per system, each containing a "media" folder (copy of MEDIA_FULL).</summary>
        public string MediaFolder { get; set; } = @"C:\Games\RetroBat\media";
        /// <summary>Rom folders whose system folders get a media link (e.g. the robocopy /XD media destination).</summary>
        public List<string> MediaRomFolders { get; set; } = new List<string> { @"E:\Roms", @"C:\Games\Roms" };
        /// <summary>Name of the link inside each system folder, and of the folder it points to.</summary>
        public string MediaLinkName { get; set; } = "media";

        // ---------- Robocopy sync ----------

        /// <summary>robocopy IN OUT /MIR /XD media - run individually from the Sync tab.</summary>
        public List<SyncJob> RomSyncs { get; set; } = SyncJob.DefaultRomSyncs();
        /// <summary>robocopy IN OUT /MIR /XD &lt;excluded folders&gt;</summary>
        public List<SyncJob> MediaSyncs { get; set; } = SyncJob.DefaultMediaSyncs();
        /// <summary>Extra robocopy switches added to every sync.</summary>
        public string RobocopyOptions { get; set; } = DefaultRobocopyOptions;
        public const string DefaultRobocopyOptions = "/R:2 /W:5 /NP /MT:16";

        // ---------- Network / EmulationStation ----------

        /// <summary>The NAS share; old X:\ paths are converted to it.</summary>
        public string NasShare { get; set; } = @"\\192.168.1.6\Emulation";
        /// <summary>When the home server isn't on the local network, hide systems that link to network locations.</summary>
        public bool HideNetworkSystemsWhenAway { get; set; } = true;
        /// <summary>Turn EmulationStation's "Parse gamelists only" on while network systems are in the roms folder.</summary>
        public bool AutoParseGamelistOnly { get; set; } = true;
    }

    /// <summary>A docking-station drive, recognised by its serial or name (drive letters change).</summary>
    public class DockDrive
    {
        public string Label { get; set; } = "";
        public string Serial { get; set; } = "";
        /// <summary>Only for settings from older versions: matches any drive at this letter.</summary>
        public string Letter { get; set; } = "";

        public DockDrive Clone() => new DockDrive { Label = Label, Serial = Serial, Letter = Letter };

        public bool Matches(DriveSnapshot d)
        {
            if (!string.IsNullOrWhiteSpace(Serial)) return string.Equals(Serial.Trim(), d.Serial, StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(Label)) return string.Equals(Label.Trim(), (d.Label ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(Letter)) return string.Equals(Switcher.NormalizeDrive(Letter), d.Letter, StringComparison.OrdinalIgnoreCase);
            return false;
        }

        public override string ToString()
        {
            if (!string.IsNullOrWhiteSpace(Label)) return Label.Trim() + (string.IsNullOrWhiteSpace(Serial) ? "" : " (" + Serial + ")");
            if (!string.IsNullOrWhiteSpace(Serial)) return "Drive " + Serial;
            return Letter + " (any drive)";
        }
    }

    public class LibraryGroup
    {
        public bool Enabled { get; set; } = true;
        /// <summary>The folder that gets filled with links.</summary>
        public string Output { get; set; } = "";
        /// <summary>Checked in order: when two sources have the same system folder, the first one wins.</summary>
        public List<string> Sources { get; set; } = new List<string>();

        public override string ToString()
        {
            string name = string.IsNullOrWhiteSpace(Output) ? "(no output folder)" : Output;
            return (Enabled ? "" : "[off] ") + name;
        }

        public LibraryGroup Clone() => new LibraryGroup
        {
            Enabled = Enabled, Output = Output, Sources = new List<string>(Sources ?? new List<string>())
        };

        public static List<LibraryGroup> Defaults() => new List<LibraryGroup>
        {
            new LibraryGroup { Output = @"D:\roms1\roms_local",
                               Sources = new List<string> { @"E:\roms", @"D:\roms" } },
            new LibraryGroup { Output = @"D:\roms1\roms_network",
                               Sources = new List<string> { Paths.Nas + @"\sets\mapping\retrobat\NETWORK", @"E:\roms" } },
            new LibraryGroup { Output = @"D:\roms1\roms_docked",
                               Sources = new List<string> { Paths.Nas + @"\roms", Paths.Nas + @"\sets\mapping\retrobat\NETWORK", @"E:\roms" } },
        };
    }

    internal static class ConfigStore
    {
        public static Config Load(string path, Action<string> log)
        {
            if (!File.Exists(path))
            {
                var def = new Config();
                Save(path, def);
                log?.Invoke("Wrote default config: " + path);
                return def;
            }
            var js = new JavaScriptSerializer();
            string json = File.ReadAllText(path);
            var c = js.Deserialize<Config>(json) ?? new Config();

            // Settings from before the Wi-Fi rule was replaced: keep its roms folder for the home network rule.
            try
            {
                var raw = js.Deserialize<Dictionary<string, object>>(json);
                if (raw != null && !raw.ContainsKey("HomeFolder") && raw.TryGetValue("WifiFolder", out object wf) && wf is string s && s.Trim().Length > 0)
                    c.HomeFolder = s;
                if (raw != null && !raw.ContainsKey("HomeRuleEnabled") && raw.TryGetValue("WifiRuleEnabled", out object we) && we is bool b)
                    c.HomeRuleEnabled = b;
                // Dock drives used to be letters (G:\, H:\).
                if (raw != null && !raw.ContainsKey("DockDrives") && raw.TryGetValue("DockedDrives", out object dd) && dd is System.Collections.IEnumerable letters)
                    foreach (var l in letters.OfType<string>().Where(x => x.Trim().Length > 0))
                        c.DockDrives.Add(new DockDrive { Letter = Switcher.NormalizeDrive(l) });
                // Robocopy defaults gained /MT:16.
                if (c.RobocopyOptions != null && c.RobocopyOptions.Trim() == "/R:2 /W:5 /NP")
                    c.RobocopyOptions = Config.DefaultRobocopyOptions;
            }
            catch { }
            if (c.Libraries == null) c.Libraries = new List<LibraryGroup>();
            if (c.DockDrives == null) c.DockDrives = new List<DockDrive>();
            if (c.MediaRomFolders == null) c.MediaRomFolders = new List<string>();
            if (c.RomSyncs == null) c.RomSyncs = new List<SyncJob>();
            if (c.MediaSyncs == null) c.MediaSyncs = new List<SyncJob>();
            Paths.MigrateToNetworkPaths(c, log);
            return c;
        }

        public static void Save(string path, Config c)
        {
            File.WriteAllText(path, Pretty(new JavaScriptSerializer().Serialize(c)) + "\r\n", new UTF8Encoding(false));
        }

        /// <summary>Indents compact JSON. String contents (including escapes) are copied untouched.</summary>
        internal static string Pretty(string json)
        {
            var sb = new StringBuilder();
            int indent = 0;
            bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < json.Length) sb.Append(json[++i]);
                    else if (c == '"') inStr = false;
                    continue;
                }
                switch (c)
                {
                    case '"': inStr = true; sb.Append(c); break;
                    case '{':
                    case '[':
                        // keep empty {} / [] on one line
                        if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']')) { sb.Append(c).Append(json[++i]); break; }
                        sb.Append(c).Append("\r\n").Append(' ', ++indent * 2); break;
                    case '}':
                    case ']': sb.Append("\r\n").Append(' ', --indent * 2).Append(c); break;
                    case ',': sb.Append(c).Append("\r\n").Append(' ', indent * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }

    internal class Switcher
    {
        private readonly Action<string> _log;
        private LocalCheckResult _lastHome;
        public Switcher(Action<string> log) { _log = log ?? (_ => { }); }

        public static string ResolveRetroBatDir(Config cfg, string exeDir) =>
            Path.GetFullPath(string.IsNullOrWhiteSpace(cfg.RetroBatPath) ? exeDir : cfg.RetroBatPath);

        // ---------- Rules ----------

        /// <summary>Rules in order: 1) docked drives, 2) home network, 3) anywhere else.</summary>
        public string ChooseFolder(Config cfg, out string reason)
        {
            // 1) Docked: all listed drives connected (matched by serial or name, so letters don't matter)
            if (cfg.DockedRuleEnabled && cfg.DockDrives != null && cfg.DockDrives.Count > 0)
            {
                var connected = Drives.Connected();
                var states = cfg.DockDrives.Select(d => new { Drive = d, Found = connected.FirstOrDefault(d.Matches) }).ToList();
                _log("Dock drives: " + string.Join(", ", states.Select(s =>
                    s.Drive + (s.Found != null ? " connected as " + s.Found.Letter.TrimEnd('\\') : " not connected"))));
                if (states.All(s => s.Found != null))
                {
                    reason = "Docked (" + string.Join(" + ", states.Select(s => s.Drive.ToString())) + " connected)";
                    return cfg.DockedFolder;
                }
            }

            // 2) Home network: the server answers on a wired / Wi-Fi adapter (never through the VPN)
            if (cfg.HomeRuleEnabled && !string.IsNullOrWhiteSpace(cfg.HomeServer))
            {
                var r = LocalNetwork.Check(cfg.HomeServer, cfg.HomeServerMac);
                _lastHome = r;
                foreach (var d in r.Details) _log("Home network: " + d);
                if (r.Warning != null) _log("WARNING: " + r.Warning);
                if (r.Local)
                {
                    reason = "Home network (" + r.Summary + ")";
                    return cfg.HomeFolder;
                }
            }

            // 3) Anywhere else
            reason = "Anywhere else";
            return cfg.DefaultFolder;
        }

        public static bool DriveReady(string drive)
        {
            try
            {
                string root = NormalizeDrive(drive);
                var di = new DriveInfo(root);
                return di.IsReady && Directory.Exists(root);
            }
            catch { return false; }
        }

        public static string NormalizeDrive(string drive)
        {
            string root = (drive ?? "").Trim();
            if (root.Length == 1) root += ":\\";
            else if (root.Length == 2 && root[1] == ':') root += "\\";
            return root.ToUpperInvariant();
        }

        // ---------- Apply ----------

        /// <summary>Decides the folder and points the link at it. Returns the folder actually used (or null).</summary>
        public string Apply(Config cfg, string rbDir, bool dryRun)
        {
            string chosen = ChooseFolder(cfg, out string reason);
            _log("Rule matched: " + reason + " -> " + chosen);

            string linkPath = Path.Combine(rbDir, cfg.LinkName);
            string targetPath = Path.Combine(rbDir, chosen ?? "");
            string defaultPath = Path.Combine(rbDir, cfg.DefaultFolder);

            if (!dryRun) MigrateOriginalFolder(linkPath, defaultPath);
            else if (Directory.Exists(linkPath) && !IsReparsePoint(linkPath))
                _log("Dry run: '" + cfg.LinkName + "' is a real folder; first real run renames it to '" + cfg.DefaultFolder + "'.");

            bool defaultWillExist = Directory.Exists(defaultPath) ||
                                    (dryRun && Directory.Exists(linkPath) && !IsReparsePoint(linkPath));

            if (!Directory.Exists(targetPath) && !PathsEqual(targetPath, defaultPath))
            {
                _log("Target folder missing: " + targetPath + " - falling back to " + cfg.DefaultFolder);
                targetPath = defaultPath;
            }

            if (!Directory.Exists(targetPath) && !(PathsEqual(targetPath, defaultPath) && defaultWillExist))
            {
                _log("Folder missing: " + targetPath + " - leaving '" + cfg.LinkName + "' as is.");
                return null;
            }

            if (dryRun) _log("Dry run: would point " + linkPath + " -> " + targetPath);
            else PointJunction(linkPath, targetPath);

            try { PrepareForEmulationStation(cfg, rbDir, targetPath, dryRun); }
            catch (Exception ex) { _log("Network systems / EmulationStation settings: " + ex.Message); }
            return targetPath;
        }

        /// <summary>
        /// Hides network systems while the home server isn't local, and keeps EmulationStation's
        /// "Parse gamelists only" on while network systems are in the roms folder.
        /// </summary>
        private void PrepareForEmulationStation(Config cfg, string rbDir, string romsFolder, bool dryRun)
        {
            if (!cfg.HideNetworkSystemsWhenAway && !cfg.AutoParseGamelistOnly) return;

            bool serverLocal = true;
            if (cfg.HideNetworkSystemsWhenAway && !string.IsNullOrWhiteSpace(cfg.HomeServer))
            {
                if (_lastHome == null)
                {
                    _lastHome = LocalNetwork.Check(cfg.HomeServer, cfg.HomeServerMac);
                    foreach (var d in _lastHome.Details) _log("Home network: " + d);
                }
                serverLocal = _lastHome.Local;
            }

            int networkSystems = NetworkSystems.Update(romsFolder, serverLocal, cfg.HideNetworkSystemsWhenAway, dryRun, _log);
            if (networkSystems > 0) _log(networkSystems + " system(s) in the roms folder come from the network.");

            if (!cfg.AutoParseGamelistOnly) return;
            var state = StateStore.Load();
            bool? current = EsSettings.GetParseGamelistOnly(rbDir);
            if (networkSystems > 0 && current != true)
            {
                if (dryRun) { _log("Dry run: would turn on EmulationStation's 'Parse gamelists only'."); return; }
                if (EsSettings.SetParseGamelistOnly(rbDir, true, _log))
                    StateStore.Update(s => s.ParseGamelistOnlySetByApp = true);
            }
            else if (networkSystems == 0 && current == true && state.ParseGamelistOnlySetByApp)
            {
                if (dryRun) { _log("Dry run: would turn EmulationStation's 'Parse gamelists only' back off."); return; }
                if (EsSettings.SetParseGamelistOnly(rbDir, false, _log))
                    StateStore.Update(s => s.ParseGamelistOnlySetByApp = false);
            }
        }

        private static bool IsReparsePoint(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch { return false; }
        }

        /// <summary>First run: the real roms folder becomes the default library and roms becomes a link.</summary>
        private void MigrateOriginalFolder(string linkPath, string defaultPath)
        {
            if (!Directory.Exists(linkPath) || IsReparsePoint(linkPath)) return;

            if (Directory.Exists(defaultPath))
            {
                // Never merge or delete real data.
                throw new InvalidOperationException(
                    "'" + linkPath + "' is a real folder and '" + defaultPath + "' already exists. " +
                    "Move or merge them yourself, then run again.");
            }

            if (!string.Equals(Path.GetPathRoot(Path.GetFullPath(linkPath)), Path.GetPathRoot(Path.GetFullPath(defaultPath)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "'" + linkPath + "' is a real folder and the default folder '" + defaultPath + "' is on another drive. " +
                    "Move your roms folder yourself, then run again.");

            _log("First run: moving real folder " + linkPath + " -> " + defaultPath);
            Directory.Move(linkPath, defaultPath);
        }

        private void PointJunction(string linkPath, string targetPath)
        {
            if (File.Exists(linkPath))
                throw new InvalidOperationException("'" + linkPath + "' is a file, not a folder.");

            if (IsReparsePoint(linkPath))
            {
                string current = Junction.GetTarget(linkPath);
                if (current != null && PathsEqual(current, targetPath))
                {
                    _log("Link already points to " + targetPath);
                    return;
                }
                // Removing a junction removes only the link, never the target's contents.
                Directory.Delete(linkPath, false);
            }
            else if (Directory.Exists(linkPath))
            {
                throw new InvalidOperationException("'" + linkPath + "' is a real folder; refusing to replace it.");
            }

            Junction.Create(linkPath, targetPath);
            _log("Link set: " + linkPath + " -> " + targetPath);
        }

        private static bool PathsEqual(string a, string b) =>
            string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        // ---------- Launch ----------

        public static bool IsRetroBatRunning()
        {
            int self = Process.GetCurrentProcess().Id;
            foreach (var name in new[] { "emulationstation", "retrobat" })
            {
                var procs = Process.GetProcessesByName(name);
                bool found = procs.Any(p => p.Id != self);
                foreach (var p in procs) p.Dispose();
                if (found) return true;
            }
            return false;
        }

        public bool Launch(string rbDir, Config cfg)
        {
            string exe = Path.Combine(rbDir, cfg.RetroBatExe);
            if (!File.Exists(exe))
            {
                _log("Cannot find " + exe + " - set the RetroBat folder in settings.");
                return false;
            }
            _log("Launching " + exe);
            Process.Start(new ProcessStartInfo(exe, cfg.LaunchArguments ?? "")
            {
                WorkingDirectory = rbDir,
                UseShellExecute = true
            });
            return true;
        }
    }
}
