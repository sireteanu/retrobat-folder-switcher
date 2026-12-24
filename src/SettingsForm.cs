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
    /// <summary>
    /// Settings window. Tabs: Launch (SettingsForm.Launch.cs), Libraries + Media links (SettingsForm.Links.cs), Sync (SettingsForm.Sync.cs).
    /// This file: the window, loading and saving settings. Sidebar/activity log/tasks: SettingsForm.Activity.cs; layout helpers: SettingsForm.Layout.cs.
    /// Below the tabs: the Activity log (with status + Stop) and Save / Save & launch / Close.
    /// </summary>
    internal partial class SettingsForm : Form
    {
        // ---- Activity area + background tasks ----
        private readonly TextBox _output = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
            Dock = DockStyle.Bottom, Height = 180, Font = new Font("Consolas", 9f), BackColor = SystemColors.Window, Visible = false
        };
        private Button _activityBtn;
        private readonly LinkLabel _updateLink = new LinkLabel { AutoSize = true, Margin = new Padding(10, 4, 3, 8) };
        private readonly List<Button> _navButtons = new List<Button>();
        private readonly List<Control> _pages = new List<Control>();
        private readonly Label _status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Text = "Ready.", Margin = new Padding(8, 3, 3, 3) };
        private Button _stopBtn;
        private readonly List<Button> _busyButtons = new List<Button>();
        private volatile bool _busy, _stopRequested;
        private readonly ConcurrentQueue<string> _taskLines = new ConcurrentQueue<string>();
        private readonly System.Windows.Forms.Timer _flushTimer = new System.Windows.Forms.Timer { Interval = 150 };
        private StreamWriter _taskLog;
        private readonly object _taskLogLock = new object();

        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 15000 };
        private bool _dirty, _loading;

        public SettingsForm()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);   // laid out at 100%; scaled up on high-DPI screens
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9f);
            Text = "RetroBat Folder Switcher";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1180, 640);     // wide rather than tall: fits 1080p at 150%
            MinimumSize = new Size(900, 520);
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 12, 6) };
            AddPage(content, "Launch", BuildLaunchTab());
            AddPage(content, "Libraries", BuildLibrariesTab());
            AddPage(content, "Media links", BuildMediaTab());
            AddPage(content, "Sync", BuildSyncTab());
            var sidebar = BuildSidebar();
            var footer = BuildFooter();

            // Dock order: Fill first, then Left, then Bottom controls from top to bottom.
            Controls.Add(content);
            Controls.Add(sidebar);
            Controls.Add(_output);
            Controls.Add(footer);
            ShowPage(0);

            var menu = new ContextMenuStrip();
            menu.Items.Add("Copy all", null, (s, e) => { if (_output.TextLength > 0) Clipboard.SetText(_output.Text); });
            menu.Items.Add("Clear", null, (s, e) => _output.Clear());
            menu.Items.Add("Open log file", null, (s, e) => ShowLog());
            _output.ContextMenuStrip = menu;

            LoadConfig();
            TrackChanges(this);

            _dockOn.CheckedChanged += (s, e) => UpdateEnabled();
            _homeOn.CheckedChanged += (s, e) => UpdateEnabled();
            _rbPath.Leave += (s, e) => RefreshFolderLists();
            _flushTimer.Tick += (s, e) => FlushTaskLines();
            _flushTimer.Start();

            KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.S) { Save(true); e.SuppressKeyPress = true; } };
            FormClosing += OnClosingAsk;
            Load += (s, e) => FitToScreen();
            Resize += (s, e) => SizeLogBox();
            Shown += (s, e) => { RefreshNow(); CheckForUpdate(); };

            ResumeLayout(false);
            PerformLayout();
        }

        private void LoadConfig()
        {
            _loading = true;
            Config c;
            try { c = ConfigStore.Load(Program.ConfigPath, Out); }
            catch (Exception ex)
            {
                Out("Could not read " + Program.ConfigFileName + ": " + ex.Message + " - showing defaults.");
                c = new Config();
            }

            _dockOn.Checked = c.DockedRuleEnabled;
            _dockDrives = (c.DockDrives ?? new List<DockDrive>()).Select(d => d.Clone()).ToList();
            UpdateDockSummary();
            _nasShare = c.NasShare;
            _hideNetwork.Checked = c.HideNetworkSystemsWhenAway;
            _autoParse.Checked = c.AutoParseGamelistOnly;
            _homeOn.Checked = c.HomeRuleEnabled;
            _server.Text = c.HomeServer;
            _serverMac.Text = c.HomeServerMac;
            _libsOnLaunch.Checked = c.BuildLibrariesOnLaunch;
            _mediaOnLaunch.Checked = c.MediaLinksOnLaunch;
            _rbPath.Text = c.RetroBatPath;
            _exe.Text = c.RetroBatExe;
            _args.Text = c.LaunchArguments;
            _link.Text = c.LinkName;

            LoadLinks(c);
            LoadSync(c);

            RefreshFolderLists();
            _dockFolder.Text = c.DockedFolder;
            _homeFolder.Text = c.HomeFolder;
            _defaultFolder.Text = c.DefaultFolder;
            UpdateEnabled();
            _loading = false;
            _dirty = false;
        }

        private Config FromUi()
        {
            CommitLib();
            var c = new Config
            {
                RetroBatPath = _rbPath.Text.Trim(),
                RetroBatExe = Or(_exe.Text, "retrobat.exe"),
                LaunchArguments = _args.Text.Trim(),
                LinkName = Or(_link.Text, "roms"),
                DockedRuleEnabled = _dockOn.Checked,
                DockDrives = _dockDrives.Select(d => d.Clone()).ToList(),
                NasShare = _nasShare,
                HideNetworkSystemsWhenAway = _hideNetwork.Checked,
                AutoParseGamelistOnly = _autoParse.Checked,
                DockedFolder = Or(_dockFolder.Text, "roms-docked"),
                HomeRuleEnabled = _homeOn.Checked,
                HomeServer = _server.Text.Trim(),
                HomeServerMac = _serverMac.Text.Trim(),
                HomeFolder = Or(_homeFolder.Text, "roms-local"),
                DefaultFolder = Or(_defaultFolder.Text, "roms-default"),
                BuildLibrariesOnLaunch = _libsOnLaunch.Checked,
                MediaLinksOnLaunch = _mediaOnLaunch.Checked,
            };
            ApplyLinks(c);
            ApplySync(c);
            return c;
        }

        private bool CheckConfig(Config c)
        {
            var errors = new List<string>();
            var warnings = new List<string>();
            string rb = RbDir(c);
            if (!Directory.Exists(rb)) warnings.Add("RetroBat folder not found: " + rb);
            else if (!File.Exists(Path.Combine(rb, c.RetroBatExe))) warnings.Add(c.RetroBatExe + " not found in " + rb);

            var names = new[] { c.HomeFolder, c.DockedFolder, c.DefaultFolder }
                .Concat(c.Libraries.Select(l => l.Output ?? "")).ToList();
            if (names.Any(n => n.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || n.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0))
                errors.Add("Folder names can't contain * ? \" < > |");
            else
            {
                string linkFull = Path.Combine(rb, c.LinkName);
                if (names.Where(n => n.Length > 0).Any(n => { try { return PathsEqual(Path.Combine(rb, n), linkFull); } catch { return false; } }))
                    errors.Add("No roms or library folder can be '" + linkFull + "' - that becomes the link.");
            }

            if (errors.Count > 0)
            {
                MessageBox.Show(this, string.Join("\n", errors), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            if (warnings.Count == 0) return true;
            return MessageBox.Show(this, string.Join("\n", warnings) + "\n\nSave anyway?", Text,
                       MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        }

        private bool Save(bool announce)
        {
            var c = FromUi();
            if (!CheckConfig(c)) return false;
            try
            {
                ConfigStore.Save(Program.ConfigPath, c);
                _dirty = false;
                _status.Text = "Settings saved.";
                if (announce) Out("Saved " + Program.ConfigPath);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save settings:\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private void OnClosingAsk(object sender, FormClosingEventArgs e)
        {
            if (_busy)
            {
                if (MessageBox.Show(this, "A task is still running. Stop it and close?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) { e.Cancel = true; return; }
                _stopRequested = true;
                for (int i = 0; i < 50 && _busy; i++) { Thread.Sleep(100); Application.DoEvents(); }
            }
            if (!_dirty) return;
            var r = MessageBox.Show(this, "Save changes before closing?", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) e.Cancel = true;
            else if (r == DialogResult.Yes && !Save(false)) e.Cancel = true;
        }

    }
}
