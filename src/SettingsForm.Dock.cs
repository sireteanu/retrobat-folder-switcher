using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RetroBatFolderSwitcher
{
    // Choosing the dock drives for the Docked rule (by name / serial, not drive letter).
    internal partial class SettingsForm
    {
        private void UpdateDockSummary()
        {
            if (_dockDrives.Count == 0) { _dockSummary.Text = "(none chosen - click Choose...)"; return; }
            var connected = Drives.Connected();
            _dockSummary.Text = string.Join(",  ", _dockDrives.Select(d =>
            {
                var found = connected.FirstOrDefault(d.Matches);
                return d + (found != null ? " [" + found.Letter.TrimEnd('\\') + "]" : "");
            }));
        }

        private void ChooseDockDrives()
        {
            var connected = Drives.Connected().Where(d => d.Type != System.IO.DriveType.Network).ToList();

            using (var f = new Form
            {
                Text = "Dock drives", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font, ClientSize = new Size(620, 380)
            })
            {
                f.SuspendLayout();
                var intro = new Label
                {
                    Left = 12, Top = 10, Width = 596, Height = 36, AutoSize = false,
                    Text = "Tick the drives in your dock. The Docked rule matches when all of them are connected, " +
                           "whatever letters Windows gives them. Drives that aren't plugged in can be added by name."
                };
                var list = new ListView
                {
                    Left = 12, Top = 50, Width = 596, Height = 230, View = View.Details, CheckBoxes = true,
                    FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, GridLines = true
                };
                list.Columns.Add("Drive name", 200);
                list.Columns.Add("Now", 150);
                list.Columns.Add("Serial", 110);
                list.Columns.Add("Size", 100);

                // Rows: chosen drives first (connected or not), then other connected drives.
                var rows = new List<DockDrive>();
                foreach (var d in _dockDrives)
                {
                    var hit = connected.FirstOrDefault(d.Matches);
                    var entry = d.Clone();
                    if (hit != null && string.IsNullOrWhiteSpace(entry.Serial)) { entry.Serial = hit.Serial ?? ""; entry.Label = hit.Label ?? entry.Label; entry.Letter = ""; }
                    rows.Add(entry);
                    AddDockRow(list, entry, hit, true);
                }
                foreach (var c in connected)
                {
                    if (rows.Any(r => r.Matches(c))) continue;
                    var entry = new DockDrive { Label = c.Label ?? "", Serial = c.Serial ?? "" };
                    rows.Add(entry);
                    AddDockRow(list, entry, c, false);
                }

                var nameBox = new TextBox { Left = 12, Top = 292, Width = 300 };
                var add = new Button { Text = "Add by name", Left = 320, Top = 290, Width = 110, Height = 28 };
                var hint = new Label { Left = 12, Top = 322, AutoSize = true, ForeColor = SystemColors.GrayText,
                                       Text = "For a drive that isn't plugged in: type its name as shown in File Explorer." };
                add.Click += (s, e) =>
                {
                    string n = nameBox.Text.Trim();
                    if (n.Length == 0) return;
                    var entry = new DockDrive { Label = n };
                    rows.Add(entry);
                    AddDockRow(list, entry, connected.FirstOrDefault(entry.Matches), true);
                    nameBox.Clear();
                };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 452, Top = 342, Width = 75, Height = 28 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 533, Top = 342, Width = 75, Height = 28 };
                f.Controls.AddRange(new Control[] { intro, list, nameBox, add, hint, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                ScaleDialog(f);
                if (f.ShowDialog(this) != DialogResult.OK) return;

                _dockDrives = list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => ((DockDrive)i.Tag).Clone()).ToList();
                _dirty = true;
                if (_dockDrives.Count > 0) _dockOn.Checked = true;
                UpdateDockSummary();
                Out("Dock drives: " + (_dockDrives.Count == 0 ? "none" : string.Join(", ", _dockDrives)));
                RefreshNow();
            }
        }

        private static void AddDockRow(ListView list, DockDrive entry, DriveSnapshot now, bool chosen)
        {
            string name = !string.IsNullOrWhiteSpace(entry.Label) ? entry.Label
                        : !string.IsNullOrWhiteSpace(entry.Letter) ? entry.Letter + " (any drive at this letter)"
                        : now != null ? "(no name - " + now.Letter.TrimEnd('\\') + ")" : "(no name)";
            var it = new ListViewItem(name) { Checked = chosen, Tag = entry };
            it.SubItems.Add(now != null ? "connected as " + now.Letter.TrimEnd('\\') : "not connected");
            it.SubItems.Add(now?.Serial ?? entry.Serial ?? "");
            it.SubItems.Add(now != null && now.Size > 0 ? Drives.FormatSize(now.Size) : "");
            if (now == null) it.ForeColor = SystemColors.GrayText;
            list.Items.Add(it);
        }
    }
}
