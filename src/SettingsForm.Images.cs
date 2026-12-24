using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace RetroBatFolderSwitcher
{
    // Rom sync -> "Add images...": one job per .vhdx, all into one output root, names checked in a table first.
    internal partial class SettingsForm
    {
        private static string _lastImageFolder = "", _lastImageRoot = "";

        /// <summary>
        /// The system folder an image probably belongs in: "adrenaline-retrobat" -> "adrenaline",
        /// "RGS_Teknoparrot_Segaer_V1.0" -> "segaer"; anything else keeps its name.
        /// </summary>
        internal static string GuessSystemFolder(string imagePath)
        {
            string n = Path.GetFileNameWithoutExtension(imagePath ?? "").Trim();
            var m = Regex.Match(n, @"^RGS_[A-Za-z0-9]+_([A-Za-z0-9]+)", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
            return Regex.Replace(n, @"[-_ ]retrobat$", "", RegexOptions.IgnoreCase);
        }

        private static bool IsUnfinishedImage(string path) =>
            Path.GetFileNameWithoutExtension(path ?? "").EndsWith(".partial", StringComparison.OrdinalIgnoreCase);

        private void AddImages()
        {
            using (var f = new Form
            {
                Text = "Add disk images", StartPosition = FormStartPosition.CenterParent, Font = Font,
                ClientSize = new Size(760, 520), MinimizeBox = false, MaximizeBox = true, ShowIcon = false, ShowInTaskbar = false
            })
            {
                f.SuspendLayout();
                var folder = new TextBox { Text = _lastImageFolder, Left = 120, Top = 14, Width = 450, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                var pickFolder = new Button { Text = "Folder...", Left = 578, Top = 12, Width = 80, Height = 28, Anchor = AnchorStyles.Top | AnchorStyles.Right };
                var pickFiles = new Button { Text = "Files...", Left = 664, Top = 12, Width = 80, Height = 28, Anchor = AnchorStyles.Top | AnchorStyles.Right };
                var root = new TextBox { Text = _lastImageRoot, Left = 120, Top = 48, Width = 450, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                var pickRoot = new Button { Text = "Browse...", Left = 578, Top = 46, Width = 80, Height = 28, Anchor = AnchorStyles.Top | AnchorStyles.Right };
                var note = new Label
                {
                    Left = 12, Top = 80, Width = 732, Height = 34, ForeColor = SystemColors.GrayText,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Text = "One rom sync job per ticked image: image -> output root\\folder. Fix any folder name in the table. " +
                           "Images that already have a job and unfinished .partial images are left out."
                };
                var grid = new DataGridView
                {
                    Left = 12, Top = 116, Width = 732, Height = 350,
                    Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                    AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
                    SelectionMode = DataGridViewSelectionMode.CellSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                    BackgroundColor = SystemColors.Window, EditMode = DataGridViewEditMode.EditOnEnter
                };
                grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Add", Name = "add", FillWeight = 10 });
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Image", Name = "img", ReadOnly = true, FillWeight = 50 });
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Output folder", Name = "name", FillWeight = 22 });
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Copied to", Name = "dest", ReadOnly = true, FillWeight = 40 });
                var status = new Label { Left = 12, Top = 478, Width = 480, Height = 30, Anchor = AnchorStyles.Bottom | AnchorStyles.Left, ForeColor = SystemColors.GrayText };
                var ok = new Button { Text = "Add jobs", Left = 578, Top = 474, Width = 80, Height = 30, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
                var cancel = new Button { Text = "Cancel", Left = 664, Top = 474, Width = 80, Height = 30, Anchor = AnchorStyles.Bottom | AnchorStyles.Right, DialogResult = DialogResult.Cancel };

                var images = new List<string>();
                Action updateDest = () =>
                {
                    string r = root.Text.Trim().Trim('"').TrimEnd('\\');
                    foreach (DataGridViewRow row in grid.Rows)
                    {
                        string n = (row.Cells["name"].Value as string ?? "").Trim();
                        row.Cells["dest"].Value = r.Length > 0 && n.Length > 0 ? r + "\\" + n : "";
                    }
                    int ticked = grid.Rows.Cast<DataGridViewRow>().Count(x => x.Cells["add"].Value is bool b && b);
                    status.Text = images.Count == 0 ? "Pick a folder of .vhdx files, or the files themselves." : ticked + " of " + grid.Rows.Count + " ticked";
                };
                Action fill = () =>
                {
                    grid.Rows.Clear();
                    var have = new HashSet<string>(_romJobs.Select(j => (j.Source ?? "").Trim().Trim('"')), StringComparer.OrdinalIgnoreCase);
                    int skipped = 0;
                    foreach (var img in images.OrderBy(x => Path.GetFileName(x), StringComparer.OrdinalIgnoreCase))
                    {
                        if (IsUnfinishedImage(img) || have.Contains(img)) { skipped++; continue; }
                        grid.Rows.Add(true, Path.GetFileName(img), GuessSystemFolder(img), "");
                        grid.Rows[grid.Rows.Count - 1].Tag = img;
                    }
                    updateDest();
                    if (skipped > 0) status.Text += "  (" + skipped + " left out: already a job, or unfinished)";
                };
                Action<string> loadFolder = dir =>
                {
                    images.Clear();
                    try
                    {
                        if (Directory.Exists(dir))
                            images.AddRange(Directory.GetFiles(dir).Where(Vhdx.IsImage));
                    }
                    catch (Exception ex) { status.Text = ex.Message; }
                    fill();
                };

                pickFolder.Click += (s, e) =>
                {
                    using (var d = new FolderBrowserDialog { Description = "Folder with the .vhdx images", SelectedPath = Directory.Exists(folder.Text) ? folder.Text : "" })
                        if (d.ShowDialog(f) == DialogResult.OK) { folder.Text = d.SelectedPath; loadFolder(d.SelectedPath); }
                };
                pickFiles.Click += (s, e) =>
                {
                    using (var d = new OpenFileDialog { Filter = "Disk images (*.vhdx;*.vhd)|*.vhdx;*.vhd", Multiselect = true, Title = "Images to add" })
                    {
                        if (Directory.Exists(folder.Text)) d.InitialDirectory = folder.Text;
                        if (d.ShowDialog(f) != DialogResult.OK) return;
                        images.Clear(); images.AddRange(d.FileNames);
                        folder.Text = Path.GetDirectoryName(d.FileNames[0]);
                        fill();
                    }
                };
                pickRoot.Click += (s, e) =>
                {
                    using (var d = new FolderBrowserDialog { Description = "Output root - each image goes into a folder inside it (for example D:\\Roms)", ShowNewFolderButton = true, SelectedPath = Directory.Exists(root.Text) ? root.Text : "" })
                        if (d.ShowDialog(f) == DialogResult.OK) { root.Text = d.SelectedPath; updateDest(); }
                };
                folder.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { loadFolder(folder.Text.Trim().Trim('"')); e.SuppressKeyPress = true; } };
                folder.Leave += (s, e) => { string d = folder.Text.Trim().Trim('"'); if (images.Count == 0 && Directory.Exists(d)) loadFolder(d); };
                root.TextChanged += (s, e) => updateDest();
                grid.CellValueChanged += (s, e) => { if (e.RowIndex >= 0) updateDest(); };
                grid.CurrentCellDirtyStateChanged += (s, e) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };

                ok.Click += (s, e) =>
                {
                    grid.EndEdit();
                    string r = root.Text.Trim().Trim('"').TrimEnd('\\');
                    if (r.Length == 0) { MessageBox.Show(f, "Choose the output root first (for example D:\\Roms).", "Add disk images"); return; }
                    var rows = grid.Rows.Cast<DataGridViewRow>().Where(x => x.Cells["add"].Value is bool b && b).ToList();
                    if (rows.Count == 0) { MessageBox.Show(f, "Tick at least one image.", "Add disk images"); return; }
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var taken = new HashSet<string>(_romJobs.Select(j => (j.Destination ?? "").Trim().TrimEnd('\\')), StringComparer.OrdinalIgnoreCase);
                    foreach (var row in rows)
                    {
                        string n = (row.Cells["name"].Value as string ?? "").Trim().Trim('\\');
                        if (n.Length == 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        { MessageBox.Show(f, "\"" + row.Cells["img"].Value + "\" needs a valid folder name.", "Add disk images"); return; }
                        if (!names.Add(n))
                        { MessageBox.Show(f, "Two images go into \"" + n + "\" - give each its own folder.", "Add disk images"); return; }
                        if (taken.Contains(r + "\\" + n))
                        { MessageBox.Show(f, "Another rom sync job already copies into " + r + "\\" + n + ".", "Add disk images"); return; }
                    }
                    foreach (var row in rows)
                        _romJobs.Add(new SyncJob { Source = (string)row.Tag, Destination = r + "\\" + ((string)row.Cells["name"].Value).Trim().Trim('\\') });
                    _lastImageFolder = folder.Text.Trim(); _lastImageRoot = r;
                    _dirty = true;
                    RefreshJobs(false, _romJobs.Count - 1);
                    Out("Added " + rows.Count + " disk image job(s) into " + r + ". Save to keep them.");
                    f.DialogResult = DialogResult.OK;
                };

                f.Controls.AddRange(new Control[]
                {
                    new Label { Text = "Images", Left = 12, Top = 17, AutoSize = true }, folder, pickFolder, pickFiles,
                    new Label { Text = "Output root", Left = 12, Top = 51, AutoSize = true }, root, pickRoot,
                    note, grid, status, ok, cancel
                });
                f.CancelButton = cancel;   // no AcceptButton: Enter in the Images box loads the folder
                ScaleDialog(f);   // laid out at 100%; scaled up on high-DPI screens like the other dialogs
                f.Shown += (s, e) => { if (Directory.Exists(folder.Text)) loadFolder(folder.Text); else updateDest(); };
                f.ShowDialog(this);
            }
        }
    }
}
