using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace RetroBatFolderSwitcher
{
    // "Launch" tab: rules, RetroBat paths, shortcuts.
    internal partial class SettingsForm
    {
        // ---- Launch tab ----
        private readonly CheckBox _dockOn = RuleHeader("1.  Docked");
        private readonly TextBox _dockSummary = new TextBox { ReadOnly = true };
        private List<DockDrive> _dockDrives = new List<DockDrive>();
        private string _nasShare = Paths.Nas;
        private readonly ComboBox _dockFolder = FolderCombo();
        private readonly CheckBox _homeOn = RuleHeader("2.  Home network");
        private readonly TextBox _server = new TextBox();
        private readonly TextBox _serverMac = new TextBox();
        private readonly ComboBox _homeFolder = FolderCombo();
        private readonly ComboBox _defaultFolder = FolderCombo();
        private readonly Label _now = new Label { AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        private readonly CheckBox _libsOnLaunch = new CheckBox { Text = "Update library links", AutoSize = true, Margin = new Padding(3, 3, 24, 3) };
        private readonly CheckBox _mediaOnLaunch = new CheckBox { Text = "Update media links", AutoSize = true };
        private readonly CheckBox _hideNetwork = new CheckBox { Text = "Hide network systems when away", AutoSize = true, Margin = new Padding(3, 3, 3, 3) };
        private readonly CheckBox _autoParse = new CheckBox { Text = "Use 'Parse gamelists only' with network systems", AutoSize = true };
        private readonly TextBox _rbPath = new TextBox();
        private readonly TextBox _exe = new TextBox();
        private readonly TextBox _args = new TextBox();
        private readonly TextBox _link = new TextBox();


        // =====================================================================
        // Launch tab
        // =====================================================================

        private Control BuildLaunchTab()
        {
            // Left column: the rules
            var r = Grid();
            AddFull(r, _dockOn);
            AddRow(r, Indent(Lbl("Dock drives")), _dockSummary, Btn("Choose...", ChooseDockDrives));
            AddRow(r, Indent(Lbl("Roms folder")), _dockFolder, Btn("Open", () => OpenFolder(_dockFolder.Text)));
            AddFull(r, Gap(6));
            AddFull(r, _homeOn);
            AddRow(r, Indent(Lbl("Server address")), _server, Btn("Check", CheckHome));
            AddRow(r, Indent(Lbl("Server MAC (optional)")), _serverMac, Btn("Use current", UseCurrentMac));
            AddRow(r, Indent(Lbl("Roms folder")), _homeFolder, Btn("Open", () => OpenFolder(_homeFolder.Text)));
            AddFull(r, Gap(6));
            AddFull(r, RuleTitle("3.  Anywhere else"));
            AddRow(r, Indent(Lbl("Roms folder")), _defaultFolder, Btn("Open", () => OpenFolder(_defaultFolder.Text)));
            var rules = Group("Which roms folder RetroBat uses", r, "Checked from top to bottom. The first rule that matches wins.");

            // Right column: status, options, RetroBat
            var nowGrid = Grid();
            AddFull(nowGrid, _now);
            AddFull(nowGrid, ButtonRow(Btn("Refresh", RefreshNow), Btn("Test (dry run)", TestDryRun)));
            var now = Group("Right now", nowGrid);

            var before = Group("Before launching", Flow(_libsOnLaunch, _mediaOnLaunch));
            var network = Group("Network systems", FlowDown(_hideNetwork, _autoParse));
            _tips.SetToolTip(_libsOnLaunch, "Adds library links for systems that are new since last time (Libraries tab).");
            _tips.SetToolTip(_mediaOnLaunch, "Adds media links for systems that are new since last time (Media links tab).");
            _tips.SetToolTip(_hideNetwork, "When the home server isn't on the local network, systems that come from the network are\n" +
                                           "hidden for that launch, so EmulationStation doesn't wait on network timeouts.");
            _tips.SetToolTip(_autoParse, "Turns EmulationStation's 'Parse gamelists only' on while network systems are in the roms folder\n" +
                                         "(much faster start), and back off when they aren't. New games then only appear after\n" +
                                         "their gamelist is updated.");

            var g = Grid();
            AddRow(g, Lbl("Folder"), _rbPath, Btn("Browse...", BrowseRetroBat));
            AddRow(g, Lbl("Program"), _exe);
            AddRow(g, Lbl("Arguments"), _args);
            AddRow(g, Lbl("Linked folder"), _link);
            AddFull(g, ButtonRow(Btn("Create desktop shortcuts", CreateShortcuts)));
            var retrobat = Group("RetroBat", g);
            _tips.SetToolTip(_rbPath, "Leave empty if this app is in the RetroBat folder.");

            _tips.SetToolTip(_dockSummary, "The drives in your dock. They're recognised by name and serial, so their letters don't matter.");
            _tips.SetToolTip(_homeOn, "Matches when the server answers on a wired or Wi-Fi connection.\nNever matches through WireGuard or another VPN.");
            _tips.SetToolTip(_server, "Your home server's address (IP or name), e.g. 192.168.1.6.");
            _tips.SetToolTip(_serverMac, "Optional, but recommended: the server's MAC address. Many networks use 192.168.1.x,\n" +
                                         "so this makes sure a device at the same address elsewhere doesn't count.\n" +
                                         "Click 'Use current' while you're at home.");
            _tips.SetToolTip(_link, "The folder RetroBat reads (normally 'roms'). It becomes a link to the chosen roms folder.");
            _tips.SetToolTip(_defaultFolder, "On the first run your original roms folder is renamed to this.");
            foreach (var cb in new[] { _dockFolder, _homeFolder, _defaultFolder })
                _tips.SetToolTip(cb, "A folder name inside the RetroBat folder, or a full path (e.g. a library).");

            var left = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
            left.Controls.Add(rules);
            var right = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0) };
            right.Controls.Add(retrobat);   // Top-docked: added bottom-to-top
            right.Controls.Add(network);
            right.Controls.Add(before);
            right.Controls.Add(now);

            var cols = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
            cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
            cols.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cols.Controls.Add(left, 0, 0);
            cols.Controls.Add(right, 1, 0);
            return cols;
        }

        private void TestDryRun()
        {
            var c = FromUi();
            Out("---- launch test (dry run, unsaved settings are used) ----");
            try { new Switcher(Out).Apply(c, RbDir(c), dryRun: true); }
            catch (Exception ex) { Out("ERROR: " + ex.Message); }
        }

        private void SaveAndLaunch()
        {
            if (_busy) { Out("Wait for the current task to finish (or press Stop)."); return; }
            if (!Save(false)) return;
            var c = FromUi();
            string rb = RbDir(c);
            var sw = new Switcher(s => { Out(s); Program.Log(s); });
            Program.Log("---- start (from settings) " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

            if (Switcher.IsRetroBatRunning())
            {
                Out("RetroBat is already running - close it first so the roms folder can be switched.");
                return;
            }
            try { sw.Apply(c, rb, dryRun: false); }
            catch (Exception ex)
            {
                Out("ERROR: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Couldn't switch the roms folder", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (sw.Launch(rb, c)) Close();
        }

        private void RefreshNow()
        {
            var c = FromUi();
            var lines = new List<string>();
            string folder = new Switcher(lines.Add).ChooseFolder(c, out string reason);
            _now.Text = reason + "   →   " + folder;
            _tips.SetToolTip(_now, string.Join("\n", lines));
        }

        /// <summary>Runs the local-network check and writes the details to Activity.</summary>
        private LocalCheckResult HomeCheck(bool requireMac)
        {
            string server = _server.Text.Trim();
            if (server.Length == 0) { Out("Enter the server address first."); return null; }
            _status.Text = "Looking for " + server + " on the local network...";
            Cursor = Cursors.WaitCursor;
            LocalCheckResult r;
            try { r = LocalNetwork.Check(server, requireMac ? _serverMac.Text : null); }
            finally { Cursor = Cursors.Default; }
            foreach (var d in r.Details) Out("Home network: " + d);
            if (r.Warning != null) Out("WARNING: " + r.Warning);
            _status.Text = r.Summary + ".";
            return r;
        }

        private void CheckHome()
        {
            var r = HomeCheck(requireMac: true);
            if (r == null) return;
            Out(r.Local ? "Home network: yes - " + r.Summary + "." : "Home network: no - " + r.Summary + " (away, or only reachable through the VPN).");
            RefreshNow();
        }

        private void UseCurrentMac()
        {
            var r = HomeCheck(requireMac: false);
            if (r == null) return;
            if (!r.Local)
            {
                MessageBox.Show(this,
                    "The server didn't answer on a wired or Wi-Fi connection, so its hardware address can't be read.\n\n" +
                    "Do this while you're at home, on the same network as the server.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _serverMac.Text = r.Mac;
            _homeOn.Checked = true;
            Out("Saved hardware address " + r.Mac + " for " + r.Server + " (press Save).");
            RefreshNow();
        }

        private void BrowseRetroBat()
        {
            using (var dlg = new FolderBrowserDialog { Description = "Select your RetroBat folder (the one with retrobat.exe)" })
            {
                string cur = RbDir(FromUi());
                if (Directory.Exists(cur)) dlg.SelectedPath = cur;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _rbPath.Text = PathsEqual(dlg.SelectedPath, Program.ExeDir) ? "" : dlg.SelectedPath;
                RefreshFolderLists();
            }
        }

        private void OpenFolder(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            string p = Path.Combine(RbDir(FromUi()), name.Trim());
            if (!Directory.Exists(p))
            {
                if (MessageBox.Show(this, "'" + p + "' doesn't exist. Create it?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                try { Directory.CreateDirectory(p); RefreshFolderLists(); }
                catch (Exception ex) { Out("Could not create folder: " + ex.Message); return; }
            }
            Process.Start("explorer.exe", "\"" + p + "\"");
        }

        private void ShowLog()
        {
            if (File.Exists(Program.LogPath)) Process.Start("notepad.exe", "\"" + Program.LogPath + "\"");
            else Out("No log file yet: " + Program.LogPath);
        }

        private void CreateShortcuts()
        {
            try
            {
                string exe = Assembly.GetExecutingAssembly().Location;
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var c = FromUi();
                string rbExe = Path.Combine(RbDir(c), c.RetroBatExe);
                string icon = File.Exists(rbExe) ? rbExe : exe;
                MakeShortcut(Path.Combine(desktop, "RetroBat (Folder Switcher).lnk"), exe, "", icon, "Pick the roms folder, then start RetroBat");
                MakeShortcut(Path.Combine(desktop, "RetroBat Folder Switcher Settings.lnk"), exe, "--settings", exe, "RetroBat Folder Switcher settings");
                Out("Created desktop shortcuts 'RetroBat (Folder Switcher)' and 'RetroBat Folder Switcher Settings'.");
            }
            catch (Exception ex) { Out("Could not create shortcuts: " + ex.Message); }
        }

        private static void MakeShortcut(string lnk, string target, string args, string icon, string desc)
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            var t = sc.GetType();
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            t.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { args });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
            t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { icon + ",0" });
            t.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }

        /// <summary>Fills the roms folder dropdowns with rom* folders in the RetroBat folder and the library folders.</summary>
        private void RefreshFolderLists()
        {
            var c = FromUi();
            string rb = RbDir(c);
            var names = new List<string>();
            try
            {
                if (Directory.Exists(rb))
                    names = Directory.GetDirectories(rb).Select(Path.GetFileName)
                        .Where(n => n.StartsWith("rom", StringComparison.OrdinalIgnoreCase) &&
                                    !n.Equals(c.LinkName, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(n => n).ToList();
            }
            catch { }
            foreach (var l in c.Libraries)
                if (!string.IsNullOrWhiteSpace(l.Output) && !names.Contains(l.Output.Trim(), StringComparer.OrdinalIgnoreCase))
                    names.Add(l.Output.Trim());

            bool was = _loading;
            _loading = true;
            foreach (var cb in new[] { _dockFolder, _homeFolder, _defaultFolder })
            {
                string keep = cb.Text;
                cb.Items.Clear();
                cb.Items.AddRange(names.Cast<object>().ToArray());
                cb.Text = keep;
            }
            _loading = was;
        }

        private void UpdateEnabled()
        {
            _dockSummary.Enabled = _dockFolder.Enabled = _dockOn.Checked;
            _server.Enabled = _serverMac.Enabled = _homeFolder.Enabled = _homeOn.Checked;
        }

    }
}
