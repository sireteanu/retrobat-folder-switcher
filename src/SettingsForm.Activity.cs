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
    // Sidebar pages, the Activity log, the button bar and background tasks.
    internal partial class SettingsForm
    {
        // =====================================================================
        // Activity area, button bar, background tasks
        // =====================================================================

        private Control BuildSidebar()
        {
            var side = new Panel { Dock = DockStyle.Left, Width = 150, BackColor = SystemColors.ControlLight, Padding = new Padding(6, 10, 6, 6) };
            var nav = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            string[] names = { "Launch", "Libraries", "Media links", "Sync" };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var b = new Button
                {
                    Text = names[i], Width = 136, Height = 34, TextAlign = ContentAlignment.MiddleLeft,
                    FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 0, 2), Padding = new Padding(8, 0, 0, 0),
                    UseVisualStyleBackColor = false, BackColor = SystemColors.ControlLight, Cursor = Cursors.Hand
                };
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = SystemColors.ControlDark;
                b.Click += (s, e) => ShowPage(index);
                _navButtons.Add(b);
                nav.Controls.Add(b);
            }
            var version = new Label { Text = "v" + Updater.Current, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(10, 6, 3, 0) };
            _updateLink.Text = "Check for updates";
            _updateLink.LinkClicked += (s, e) =>
            {
                if (_updateLink.Tag is string url) UpdateNow(url);
                else CheckForUpdate();
            };
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            bottom.Controls.Add(version);
            bottom.Controls.Add(_updateLink);
            side.Controls.Add(nav);
            side.Controls.Add(bottom);
            return side;
        }

        private void AddPage(Control host, string title, Control page)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            page.Tag = title;
            _pages.Add(page);
            host.Controls.Add(page);
        }

        private void ShowPage(int index)
        {
            for (int i = 0; i < _pages.Count; i++)
            {
                _pages[i].Visible = i == index;
                var b = _navButtons.Count > i ? _navButtons[i] : null;
                if (b == null) continue;
                bool on = i == index;
                b.BackColor = on ? SystemColors.Window : SystemColors.ControlLight;
                b.Font = new Font(Font, on ? FontStyle.Bold : FontStyle.Regular);
            }
        }

        /// <summary>One row: Activity toggle, status, Stop, Save, Save &amp; launch, Close.</summary>
        private Control BuildFooter()
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 6, Padding = new Padding(6, 6, 6, 6) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _activityBtn = Btn("Activity  ▲", () => ShowActivity(!_output.Visible));
            _stopBtn = Btn("Stop", () => { _stopRequested = true; _status.Text = "Stopping..."; });
            _stopBtn.Visible = false;
            var save = Btn("Save", () => Save(true));
            var launch = Busy(Btn("Save && launch RetroBat", SaveAndLaunch, bold: true));
            var close = Btn("Close", Close);
            t.Controls.Add(_activityBtn, 0, 0);
            t.Controls.Add(_status, 1, 0);
            t.Controls.Add(_stopBtn, 2, 0);
            t.Controls.Add(save, 3, 0);
            t.Controls.Add(launch, 4, 0);
            t.Controls.Add(close, 5, 0);
            _tips.SetToolTip(_activityBtn, "Show or hide the activity log (right-click it to copy, clear or open the log file).");
            _tips.SetToolTip(save, "Ctrl+S");
            return t;
        }

        private void ShowActivity(bool show)
        {
            if (_output.Visible == show) return;
            _output.Visible = show;
            _activityBtn.Text = show ? "Activity  ▼" : "Activity  ▲";
            if (show) { SizeLogBox(); _output.SelectionStart = _output.TextLength; _output.ScrollToCaret(); }
        }

        private string _updateZip;
        private Version _updateVersion;

        /// <summary>Downloads and installs the new version, then restarts into the settings window.</summary>
        private void UpdateNow(string pageUrl)
        {
            if (_busy) { Out("Wait for the current task to finish (or press Stop)."); return; }
            if (_updateZip == null)
            {
                // no zip in the release: fall back to the download page
                try { Process.Start(pageUrl); } catch { }
                return;
            }
            if (MessageBox.Show(this, "Download and install version " + _updateVersion + " now?\n\n" +
                    "The app restarts when it's done. Your settings are kept.", Text,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            if (_dirty)
            {
                var r = MessageBox.Show(this, "Save your changes first?", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.Yes && !Save(false)) return;
            }
            string zip = _updateZip, newExe = null;
            RunTask("Updating to v" + _updateVersion + "...", logToFile: true, work: (log, stop) =>
            {
                try { newExe = Updater.Install(zip, log); return "Updated - restarting..."; }
                catch (Exception ex) { log("Update failed: " + ex.Message); return "Update failed - see the log. You can also download it from the releases page."; }
            }, after: () =>
            {
                if (newExe == null) return;
                try { Process.Start(new ProcessStartInfo(newExe, "--settings") { UseShellExecute = false }); }
                catch (Exception ex) { Out("Couldn't restart: " + ex.Message + " - start the app again yourself."); return; }
                _dirty = false;
                Close();
            });
        }

        private void CheckForUpdate()
        {
            _updateLink.Text = "Checking for updates...";
            new Thread(() =>
            {
                bool ok = Updater.TryGetLatest(out Version latest, out string url, out string zipUrl);
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!ok) { _updateLink.Text = "Check for updates"; _updateLink.Tag = null; return; }
                        if (latest > Updater.Current)
                        {
                            _updateLink.Text = "Get v" + latest;
                            _tips.SetToolTip(_updateLink, "Version " + latest + " is available - downloads and installs it, then restarts the app.");
                            _updateLink.Tag = url;
                            _updateZip = zipUrl;
                            _updateVersion = latest;
                            _updateLink.Font = new Font(Font, FontStyle.Bold);
                            _status.Text = "Version " + latest + " is available - click 'Get v" + latest + "' at the bottom left.";
                        }
                        else { _updateLink.Text = "Up to date"; _updateLink.Tag = null; }
                    }));
                }
                catch { }
            }) { IsBackground = true, Name = "update-check" }.Start();
        }

        /// <summary>
        /// Runs work on a background thread. work(log, stopRequested) returns the final status text.
        /// Output goes to the Activity log (batched) and, when logToFile, to the log file.
        /// </summary>
        private void RunTask(string status, bool logToFile, Func<Action<string>, Func<bool>, string> work, Action after = null)
        {
            if (_busy) { Out("Busy - wait for the current task or press Stop."); return; }
            SetBusy(true);
            _stopRequested = false;
            _status.Text = status;
            ShowActivity(true);
            if (logToFile)
            {
                Program.TrimLogPublic();
                try { _taskLog = new StreamWriter(Program.LogPath, append: true, encoding: new UTF8Encoding(false)); }
                catch { _taskLog = null; }
            }

            Func<bool> stop = () => _stopRequested;
            var t = new Thread(() =>
            {
                string result = "Finished.";
                try { result = work(TaskLine, stop) ?? result; }
                catch (Exception ex) { TaskLine("ERROR: " + ex.Message); result = "Failed - see the log."; }
                finally
                {
                    lock (_taskLogLock) { try { _taskLog?.Dispose(); } catch { } _taskLog = null; }
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            FlushTaskLines();
                            SetBusy(false);
                            _status.Text = result;
                            after?.Invoke();
                        }));
                    }
                    catch { }
                }
            }) { IsBackground = true, Name = "task" };
            t.Start();
        }

        private void TaskLine(string line)
        {
            _taskLines.Enqueue(line);
            lock (_taskLogLock) { try { _taskLog?.WriteLine(line); } catch { } }
        }

        private void SetStatusAsync(string text)
        {
            try { BeginInvoke((Action)(() => _status.Text = text)); } catch { }
        }

        private void FlushTaskLines()
        {
            if (_taskLines.IsEmpty) return;
            var sb = new StringBuilder();
            while (_taskLines.TryDequeue(out string l))
            {
                if (sb.Length > 0) sb.Append("\r\n");
                sb.Append(l);
            }
            // Keep the on-screen log manageable; the full output is in the log file.
            if (_output.TextLength > 2000000)
                _output.Text = "(earlier output trimmed - see the log file)\r\n" + _output.Text.Substring(_output.TextLength - 500000);
            Out(sb.ToString());
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            foreach (var b in _busyButtons) b.Enabled = !busy;
            _stopBtn.Visible = busy;
            Cursor = busy ? Cursors.AppStarting : Cursors.Default;
        }

        private void Out(string msg)
        {
            if (_output.TextLength > 0) _output.AppendText("\r\n");
            _output.AppendText(msg);
            _output.Update();
        }

    }
}
