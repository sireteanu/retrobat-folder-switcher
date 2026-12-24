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
    // Small layout and UI helpers shared by all tabs.
    internal partial class SettingsForm
    {
        // =====================================================================
        // Layout helpers
        // =====================================================================

        private static FlowLayoutPanel FlowDown(params Control[] items)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0) };
            f.Controls.AddRange(items);
            return f;
        }

        private static FlowLayoutPanel Flow(params Control[] items)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            f.Controls.AddRange(items);
            return f;
        }

        /// <summary>Auto-sized group (stacked from the top) with an optional one-line description.</summary>
        private static GroupBox Group(string title, Control content, string description = null)
        {
            var g = new GroupBox { Text = title, Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 6, 10, 10) };
            content.Dock = DockStyle.Top;
            g.Controls.Add(content);
            if (description != null) g.Controls.Add(Hint(description, DockStyle.Top));
            return g;
        }

        /// <summary>Group that fills its cell (for lists that should grow with the window).</summary>
        private static GroupBox FillGroup(string title, Control content)
        {
            var g = new GroupBox { Text = title, Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 10) };
            content.Dock = DockStyle.Fill;
            g.Controls.Add(content);
            return g;
        }

        /// <summary>Vertical stack: rows sized to content except those marked fill.</summary>
        private static TableLayoutPanel Stack(params Control[] rows) => StackWithFill(rows, new HashSet<Control>());

        private static TableLayoutPanel StackWithFill(Control[] rows, HashSet<Control> fill)
        {
            var t = new TableLayoutPanel { ColumnCount = 1, RowCount = rows.Length, Margin = new Padding(0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int fills = Math.Max(1, rows.Count(fill.Contains));
            for (int i = 0; i < rows.Length; i++)
            {
                bool f = fill.Contains(rows[i]);
                t.RowStyles.Add(f ? new RowStyle(SizeType.Percent, 100f / fills) : new RowStyle(SizeType.AutoSize));
                rows[i].Dock = DockStyle.Fill;
                t.Controls.Add(rows[i], 0, i);
            }
            return t;
        }

        private static TableLayoutPanel Grid()
        {
            var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, Margin = new Padding(0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            return t;
        }

        private static void AddRow(TableLayoutPanel t, Control label, Control field, Control button = null)
        {
            int row = t.RowCount++;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (field is TextBox || field is ComboBox) field.Dock = DockStyle.Fill;
            t.Controls.Add(label, 0, row);
            t.Controls.Add(field, 1, row);
            if (button != null) t.Controls.Add(button, 2, row);
        }

        private static void AddFull(TableLayoutPanel t, Control c)
        {
            int row = t.RowCount++;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(c, 0, row);
            t.SetColumnSpan(c, t.ColumnCount);
        }

        private static FlowLayoutPanel ButtonRow(params Control[] items)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 0) };
            f.Controls.AddRange(items);
            return f;
        }

        private static Label Lbl(string t) => new Label { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 10, 3) };

        private static Control Indent(Label l) { l.Margin = new Padding(24, 7, 10, 3); return l; }

        private static Label Hint(string text, DockStyle dock = DockStyle.None) => new Label
        {
            Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Dock = dock, Margin = new Padding(3, 2, 3, 6), Padding = new Padding(0, 0, 0, 6)
        };

        private static CheckBox RuleHeader(string text) => new CheckBox
        {
            Text = text, AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Margin = new Padding(3, 4, 3, 2)
        };

        private static Label RuleTitle(string text) => new Label
        {
            Text = text, AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Margin = new Padding(20, 6, 3, 2)
        };

        private static Control Gap(int h) => new Panel { Height = h, Margin = new Padding(0) };

        private static Control Line() => new Label { Height = 1, Dock = DockStyle.Fill, BorderStyle = BorderStyle.Fixed3D, AutoSize = false, Margin = new Padding(3, 10, 3, 6) };

        private static ComboBox FolderCombo() => new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };

        private static Button Btn(string text, Action onClick, bool bold = false)
        {
            var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(76, 26), Padding = new Padding(6, 1, 6, 1), Margin = new Padding(3) };
            if (bold) b.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            b.Click += (s, e) => onClick();
            return b;
        }

        /// <summary>Narrow button (Up/Down).</summary>
        private static Button Small(Button b)
        {
            b.AutoSize = false;
            b.MinimumSize = Size.Empty;
            b.Padding = new Padding(0);
            b.Size = new Size(Math.Max(48, TextRenderer.MeasureText(b.Text, b.Font).Width + 16), 26);
            return b;
        }

        private Button Busy(Button b)
        {
            _busyButtons.Add(b);
            return b;
        }

        /// <summary>Marks settings as changed when the user edits any field.</summary>
        private void TrackChanges(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c == _output) continue;
                if (c is TextBox) c.TextChanged += (s, e) => { if (!_loading) _dirty = true; };
                else if (c is ComboBox cb) { cb.TextChanged += (s, e) => { if (!_loading) _dirty = true; }; }
                else if (c is CheckBox ch) ch.CheckedChanged += (s, e) => { if (!_loading) _dirty = true; };
                TrackChanges(c);
            }
        }

        /// <summary>Dialogs are laid out at 96 DPI; this scales them like the main window.</summary>
        private static void ScaleDialog(Form f)
        {
            f.AutoScaleDimensions = new SizeF(96F, 96F);
            f.AutoScaleMode = AutoScaleMode.Dpi;
            f.ResumeLayout(false);
            f.PerformLayout();
        }

        private float DpiScale()
        {
            try { using (var g = CreateGraphics()) return Math.Max(1f, g.DpiX / 96f); }
            catch { return 1f; }
        }

        /// <summary>Keeps the window on screen (high-DPI handhelds) and sizes the log box.</summary>
        private void FitToScreen()
        {
            var wa = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(MinimumSize.Width, wa.Width), Math.Min(MinimumSize.Height, wa.Height));
            int w = Math.Min(Width, wa.Width), h = Math.Min(Height, wa.Height);
            Bounds = new Rectangle(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h);
            SizeLogBox();
        }

        private void SizeLogBox()
        {
            float k = DpiScale();
            _output.Height = Math.Max((int)(90 * k), Math.Min((int)(260 * k), ClientSize.Height / 3));
        }

        private string Prompt(string title, string text, string value)
        {
            using (var f = new Form
            {
                Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font, ClientSize = new Size(480, 110)
            })
            {
                f.SuspendLayout();
                var lbl = new Label { Text = text, Left = 10, Top = 10, Width = 460, AutoSize = false, Height = 20 };
                var tb = new TextBox { Text = value, Left = 10, Top = 34, Width = 460 };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 314, Top = 72, Width = 75, Height = 28 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 395, Top = 72, Width = 75, Height = 28 };
                f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                ScaleDialog(f);
                return f.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
            }
        }

        private static string RbDir(Config c)
        {
            try { return Switcher.ResolveRetroBatDir(c, Program.ExeDir); }
            catch { return c.RetroBatPath ?? ""; }
        }

        private static bool PathsEqual(string a, string b) =>
            string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        private static string Or(string s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s.Trim();
    }
}
