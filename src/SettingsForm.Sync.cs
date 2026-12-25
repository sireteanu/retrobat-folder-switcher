using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace RetroBatFolderSwitcher
{
    // "Sync" tab: robocopy mirror jobs, run one or several at a time.
    internal partial class SettingsForm
    {
        private List<SyncJob> _romJobs = new List<SyncJob>();
        private List<SyncJob> _mediaJobs = new List<SyncJob>();
        private readonly ListView _romView = JobView(media: false);
        private readonly ListView _mediaView = JobView(media: true);
        private readonly TextBox _roboOpts = new TextBox();
        private readonly CheckBox _syncLocalOnly = new CheckBox { Text = "Only run when the home server is on the local network (never over WireGuard)", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };

        private Control BuildSyncTab()
        {
            var intro = Hint("Mirror folders with robocopy. Select one or more jobs and run only those. " +
                             "Files in the output that aren't in the input are deleted.");

            var romBox = FillGroup("Rom sync   -   robocopy IN OUT /MIR /XD media", JobPanel(false));
            var mediaBox = FillGroup("Media sync   -   robocopy IN OUT /MIR /XD <excluded folders>", JobPanel(true));

            var opts = Grid();
            AddFull(opts, _syncLocalOnly);
            AddRow(opts, Lbl("Extra robocopy options"), _roboOpts);
            _tips.SetToolTip(_syncLocalOnly, "Uses the server address (and MAC) from the Home network rule on the Launch tab.\n" +
                                             "Jobs are skipped when the server can only be reached through the VPN.");

            _romView.DoubleClick += (s, e) => EditSelected(false);
            _mediaView.DoubleClick += (s, e) => EditSelected(true);
            foreach (var v in new[] { _romView, _mediaView })
            {
                var view = v;
                view.KeyDown += (s, e) =>
                {
                    if (e.Control && e.KeyCode == Keys.A) { foreach (ListViewItem it in view.Items) it.Selected = true; e.SuppressKeyPress = true; }
                };
                _tips.SetToolTip(view, "Ctrl/Shift-click to select several jobs, Ctrl+A for all. Double-click to edit.");
            }
            _tips.SetToolTip(_roboOpts, "Added to every job. /R:2 /W:5 = retry a failed file twice, 5 s apart " +
                                        "(robocopy's default can wait for days). /NP = no % progress in the log.");

            // column widths are measured from the font; measure again once the window has its final (DPI-scaled) font
            Shown += (s, e) => { RefreshJobs(false, -1); RefreshJobs(true, -1); };

            return StackWithFill(new Control[] { intro, romBox, mediaBox, opts }, new HashSet<Control> { romBox, mediaBox });
        }

        private Control JobPanel(bool media)
        {
            var view = JobList(media);
            var preview = Busy(Btn("Preview", () => RunJobs(media, preview: true)));
            var run = Busy(Btn("Run", () => RunJobs(media, preview: false), bold: true));
            var buttons = new List<Control> { Btn("Add...", () => AddJob(media)) };
            if (!media)
            {
                var imgs = Btn("Add images...", AddImages);
                _tips.SetToolTip(imgs, "One job per .vhdx in a folder, all into one output root (for example D:\\Roms\\<system>).");
                buttons.Add(imgs);
            }
            buttons.AddRange(new Control[] { Btn("Edit...", () => EditSelected(media)), Btn("Remove", () => RemoveJob(media)), new Label { Width = 24 }, preview, run });
            var row = ButtonRow(buttons.ToArray());
            _tips.SetToolTip(preview, "Runs robocopy with /L: lists what would be copied and deleted, changes nothing.");
            _tips.SetToolTip(run, "Mirrors the selected job(s). You'll be asked to confirm first.");
            return StackWithFill(new Control[] { view, row }, new HashSet<Control> { view });
        }

        private static ListView JobView(bool media)
        {
            var v = new ListView
            {
                View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false,
                GridLines = true, HeaderStyle = ColumnHeaderStyle.Nonclickable
            };
            v.Columns.Add("Input folder", 260);
            v.Columns.Add("Output folder", 200);
            if (media) v.Columns.Add("Excluded folders", 200);
            v.Columns.Add("Last run", 160);
            return v;
        }

        // ---------- config <-> UI ----------

        private void LoadSync(Config c)
        {
            _romJobs = (c.RomSyncs ?? new List<SyncJob>()).Select(j => j.Clone()).ToList();
            _mediaJobs = (c.MediaSyncs ?? new List<SyncJob>()).Select(j => j.Clone()).ToList();
            _roboOpts.Text = c.RobocopyOptions ?? "";
            _syncLocalOnly.Checked = c.SyncOnlyOnHomeNetwork;
            RefreshJobs(false, -1);
            RefreshJobs(true, -1);
        }

        private void ApplySync(Config c)
        {
            c.RomSyncs = _romJobs.Select(j => j.Clone()).ToList();
            c.MediaSyncs = _mediaJobs.Select(j => j.Clone()).ToList();
            c.RobocopyOptions = _roboOpts.Text.Trim();
            c.SyncOnlyOnHomeNetwork = _syncLocalOnly.Checked;
        }

        private List<SyncJob> Jobs(bool media) => media ? _mediaJobs : _romJobs;
        private ListView JobList(bool media) => media ? _mediaView : _romView;

        private void RefreshJobs(bool media, int select)
        {
            var v = JobList(media);
            var runs = StateStore.Load().SyncRuns;
            v.BeginUpdate();
            v.Items.Clear();
            foreach (var j in Jobs(media))
            {
                var it = new ListViewItem(j.Source ?? "");
                it.SubItems.Add(j.Destination ?? "");
                if (media) it.SubItems.Add(JoinExcludes(j.Exclude));
                bool known = runs.TryGetValue(StateStore.SyncKey(media, j), out SyncRun last);
                it.SubItems.Add(known ? last.Time + "  -  " + last.Result : "never");
                if (known && last.Code >= 8) it.SubItems[it.SubItems.Count - 1].ForeColor = Color.Firebrick;
                it.UseItemStyleForSubItems = false;
                v.Items.Add(it);
            }
            if (select >= 0 && select < v.Items.Count) { v.Items[select].Selected = true; v.Items[select].Focused = true; }
            // Fit columns to their contents, but never narrower than the header.
            for (int c = 0; c < v.Columns.Count; c++)
            {
                int w = TextRenderer.MeasureText(v.Columns[c].Text, v.Font).Width + 24;
                foreach (ListViewItem it in v.Items)
                    if (c < it.SubItems.Count) w = Math.Max(w, TextRenderer.MeasureText(it.SubItems[c].Text, v.Font).Width + 18);
                v.Columns[c].Width = Math.Max(w, 90);
            }
            v.EndUpdate();
        }

        private int FirstSelected(bool media) => JobList(media).SelectedIndices.Count > 0 ? JobList(media).SelectedIndices[0] : -1;

        private void AddJob(bool media)
        {
            var j = new SyncJob();
            if (!EditJobDialog(j, media, media ? "Add media sync" : "Add rom sync")) return;
            Jobs(media).Add(j);
            _dirty = true;
            RefreshJobs(media, Jobs(media).Count - 1);
        }

        private void EditSelected(bool media)
        {
            int i = FirstSelected(media);
            if (i < 0) return;
            var j = Jobs(media)[i].Clone();
            if (!EditJobDialog(j, media, media ? "Edit media sync" : "Edit rom sync")) return;
            Jobs(media)[i] = j;
            _dirty = true;
            RefreshJobs(media, i);
        }

        private void RemoveJob(bool media)
        {
            int i = FirstSelected(media);
            if (i < 0) return;
            Jobs(media).RemoveAt(i);
            _dirty = true;
            RefreshJobs(media, Math.Min(i, Jobs(media).Count - 1));
        }

        private bool EditJobDialog(SyncJob job, bool media, string title)
        {
            using (var f = new Form
            {
                Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font,
                ClientSize = new Size(560, media ? 200 : 150)
            })
            {
                f.SuspendLayout();
                var src = new TextBox { Text = job.Source, Left = 120, Top = 14, Width = 250 };
                var dst = new TextBox { Text = job.Destination, Left = 120, Top = 48, Width = 330 };
                var ex = new TextBox { Text = JoinExcludes(job.Exclude), Left = 120, Top = 82, Width = 420, Visible = media };
                Func<TextBox, Button> browse = tb =>
                {
                    var b = new Button { Text = "Browse...", Left = 458, Top = tb.Top - 2, Width = 82, Height = 26 };
                    b.Click += (s, e) =>
                    {
                        using (var d = new FolderBrowserDialog { ShowNewFolderButton = true })
                        {
                            if (Directory.Exists(tb.Text)) d.SelectedPath = tb.Text;
                            if (d.ShowDialog(f) == DialogResult.OK) tb.Text = d.SelectedPath;
                        }
                    };
                    return b;
                };
                var img = new Button { Text = "Image...", Left = 376, Top = 12, Width = 76, Height = 26 };
                img.Click += (s, e) =>
                {
                    using (var d = new OpenFileDialog { Filter = "Disk images (*.vhdx;*.vhd)|*.vhdx;*.vhd", Title = "Disk image to mirror" })
                    {
                        if (File.Exists(src.Text)) d.FileName = src.Text;
                        if (d.ShowDialog(f) == DialogResult.OK) src.Text = d.FileName;
                    }
                };
                var note = new Label
                {
                    Text = media ? "Folder names, separated by spaces or commas. Quote names with spaces: \"my folder\""
                                 : "media folders are always excluded. The input can be a .vhdx disk image (mounted read-only); an image is copied whole, media included. Another job's output inside this one's is left alone.",
                    Left = 120, Top = media ? 108 : 80, AutoSize = true, ForeColor = SystemColors.GrayText
                };
                int by = media ? 156 : 108;
                var ok = new Button { Text = "OK", Left = 384, Top = by, Width = 75, Height = 28 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 465, Top = by, Width = 75, Height = 28 };
                ok.Click += (s, e) =>
                {
                    if (string.IsNullOrWhiteSpace(src.Text) || string.IsNullOrWhiteSpace(dst.Text))
                    {
                        MessageBox.Show(f, "Enter both an input and an output folder.", title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    f.DialogResult = DialogResult.OK;
                };
                f.Controls.AddRange(new Control[]
                {
                    new Label { Text = "Input folder", Left = 12, Top = 17, AutoSize = true }, src, img, browse(src),
                    new Label { Text = "Output folder", Left = 12, Top = 51, AutoSize = true }, dst, browse(dst),
                    new Label { Text = "Excluded folders", Left = 12, Top = 85, AutoSize = true, Visible = media }, ex,
                    note, ok, cancel
                });
                f.AcceptButton = ok; f.CancelButton = cancel;
                ScaleDialog(f);
                if (f.ShowDialog(this) != DialogResult.OK) return false;

                job.Source = src.Text.Trim().Trim('"');
                job.Destination = dst.Text.Trim().Trim('"');
                job.Exclude = media ? Robocopy.ParseExcludes(ex.Text) : new List<string>();
                return true;
            }
        }

        private static string JoinExcludes(List<string> ex) =>
            string.Join(" ", (ex ?? new List<string>()).Select(x => x.IndexOf(' ') >= 0 ? "\"" + x + "\"" : x));

        // ---------- running ----------

        private void RunJobs(bool media, bool preview)
        {
            if (_busy) { Out("Busy - wait for the current task or press Stop."); return; }

            var list = Jobs(media);
            var idx = JobList(media).SelectedIndices.Cast<int>().OrderBy(i => i).ToList();
            if (idx.Count == 0) { Out("Select a job first (Ctrl/Shift-click for several, Ctrl+A for all)."); return; }

            string opts = _roboOpts.Text.Trim();
            var runs = new List<Tuple<string, string, SyncJob>>(); // (label, args, job)
            var allJobs = Jobs(false).Concat(Jobs(true)).ToList();
            var problems = new List<string>();
            // disk images (.vhdx) sitting in a rom job's input folder: each is mirrored out as the folder <name>
            var inner = new Dictionary<int, List<Tuple<string, string>>>();   // run index -> (image, output folder)
            foreach (int i in idx)
            {
                var j = Robocopy.WithNestedOutputs(list[i], allJobs);
                string label = (media ? "Media" : "Rom") + " sync: " + j.Source + "  ->  " + j.Destination;
                string why = Robocopy.Check(j);
                if (why != null) { problems.Add(label + "\n    " + why); continue; }
                string jobOpts = opts;
                if (!media && !Vhdx.IsImage(j.Source))
                {
                    var imgs = Robocopy.ImagesIn(j.Source);
                    if (imgs.Count > 0)
                    {
                        var pairs = imgs.Select(x => Tuple.Create(x, Path.Combine(j.Destination.Trim().Trim('"'), Path.GetFileNameWithoutExtension(x)))).ToList();
                        // by folder name: robocopy matches a full /XD path only on the input side, so a full
                        // output path wouldn't stop /MIR from deleting the image's folder in the output
                        foreach (var pr in pairs)
                        {
                            string leaf = Path.GetFileName(pr.Item2);
                            if (!j.Exclude.Contains(leaf, StringComparer.OrdinalIgnoreCase)) j.Exclude.Add(leaf);
                        }
                        jobOpts = (opts + " /XF *.vhdx *.vhd").Trim();   // the images themselves aren't copied as files
                        inner[runs.Count] = pairs;
                    }
                }
                runs.Add(Tuple.Create(label, Robocopy.BuildArgs(j, romSync: !media, options: jobOpts, preview: preview), j.Clone()));
            }

            if (problems.Count > 0)
            {
                string msg = "Can't run:\n\n" + string.Join("\n\n", problems);
                foreach (var p in problems) Out("Skipped - " + p.Replace("\n    ", ": "));
                if (runs.Count == 0) { MessageBox.Show(this, msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                if (MessageBox.Show(this, msg + "\n\nRun the other " + runs.Count + " job(s)?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            }

            string routeWarning = null;
            if (_syncLocalOnly.Checked)
            {
                if (string.IsNullOrWhiteSpace(_server.Text))
                {
                    MessageBox.Show(this, "Set the home server address on the Launch tab (Home network), or turn off " +
                                          "'Only run when the home server is on the local network'.", Text,
                                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                var home = HomeCheck(requireMac: true);
                if (home == null) return;
                if (!home.Local)
                {
                    Out("Sync skipped - " + home.Summary + ".");
                    MessageBox.Show(this, "Sync skipped: " + home.Summary + ".\n\n" +
                                          "You're away from home, or the server is only reachable through WireGuard.",
                                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    _status.Text = "Sync skipped - server not on the local network.";
                    return;
                }
                routeWarning = home.Warning;
            }

            if (!preview)
            {
                var sb = new StringBuilder("Mirror these folders?\n\n");
                for (int n = 0; n < runs.Count; n++)
                {
                    sb.Append("robocopy ").Append(runs[n].Item2).Append("\n\n");
                    if (inner.TryGetValue(n, out var ims))
                        sb.Append("then ").Append(ims.Count).Append(" disk image(s) mirrored into: ")
                          .Append(string.Join(", ", ims.Select(x => Path.GetFileName(x.Item2)))).Append("\n\n");
                }
                sb.Append("Files in the output folder that aren't in the input will be DELETED (excluded folders are kept).");
                if (routeWarning != null) sb.Append("\n\nWARNING: ").Append(routeWarning);
                if (MessageBox.Show(this, sb.ToString(), Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            }

            RunTask(preview ? "Previewing sync..." : "Syncing...", logToFile: !preview, work: (log, stop) =>
            {
                int failed = 0;
                log("==== " + (preview ? "SYNC PREVIEW (nothing is changed)" : "SYNC") + " " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                var allImages = runs.Select(x => x.Item3.Source).Where(Vhdx.IsImage)
                    .Concat(inner.Values.SelectMany(v => v.Select(x => x.Item1)));
                using (var vhd = Vhdx.Open(allImages, log, stop))
                for (int n = 0; n < runs.Count; n++)
                {
                    var r = runs[n];
                    SetStatusAsync((preview ? "Previewing " : "Syncing ") + (n + 1) + " of " + runs.Count + ": " + r.Item1);
                    log("");
                    log("==== " + r.Item1);
                    string args = r.Item2;
                    if (Vhdx.IsImage(r.Item3.Source))
                    {
                        string img = r.Item3.Source.Trim().Trim('"'), root, err;
                        if (!vhd.Roots.TryGetValue(img, out root))
                        {
                            vhd.Errors.TryGetValue(img, out err);
                            log("==== skipped - couldn't mount the disk image: " + (err ?? "unknown error"));
                            failed++;
                            continue;
                        }
                        string why = Robocopy.CheckMounted(root, r.Item3.Destination);
                        if (why != null) { log("==== skipped - " + why); failed++; continue; }
                        var mounted = r.Item3.Clone(); mounted.Source = root;
                        args = Robocopy.BuildArgs(mounted, romSync: !media, options: opts, preview: preview, fromImage: true);
                    }
                    log("==== robocopy " + args);
                    int code;
                    var report = new Robocopy.RunReport { Base = Vhdx.IsImage(r.Item3.Source) && vhd.Roots.ContainsKey(r.Item3.Source.Trim().Trim('"')) ? vhd.Roots[r.Item3.Source.Trim().Trim('"')] : r.Item3.Source };
                    try { code = Robocopy.Run(args, line => { log(line); report.Feed(line); }, stop); }
                    catch (Exception ex) { log("ERROR starting robocopy: " + ex.Message); code = 16; }
                    log("==== exit code " + code + ": " + Robocopy.DescribeExit(code));
                    if (code >= 0) foreach (var line in report.Summary(preview)) log(line);
                    if (code >= 8) failed++;
                    if (!preview && code >= 0 && Vhdx.IsImage(r.Item3.Source)) Robocopy.Unhide(r.Item3.Destination, log);
                    if (!preview)
                    {
                        var job = r.Item3;
                        int c = code;
                        StateStore.Update(st => st.SyncRuns[StateStore.SyncKey(media, job)] = new SyncRun
                        {
                            Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                            Code = c,
                            Result = c < 0 ? "stopped" : c >= 8 ? "failed" : (c & 1) != 0 ? "copied" : "in sync"
                        });
                    }
                    if (code < 0) { log("==== stopped - remaining jobs not run."); break; }

                    // the disk images in this job's input, each into its own folder
                    if (inner.TryGetValue(n, out var images))
                    {
                        bool halted = false;
                        foreach (var im in images)
                        {
                            log("");
                            log("==== disk image " + Path.GetFileName(im.Item1) + "  ->  " + im.Item2);
                            if (!vhd.Roots.TryGetValue(im.Item1, out string root))
                            {
                                vhd.Errors.TryGetValue(im.Item1, out string err);
                                log("==== skipped - couldn't mount it: " + (err ?? "unknown error"));
                                failed++;
                                continue;
                            }
                            string why2 = Robocopy.CheckMounted(root, im.Item2);
                            if (why2 != null) { log("==== skipped - " + why2); failed++; continue; }
                            var sub = new SyncJob { Source = root, Destination = im.Item2 };
                            string subArgs = Robocopy.BuildArgs(sub, romSync: true, options: opts, preview: preview, fromImage: true);
                            log("==== robocopy " + subArgs);
                            var rep = new Robocopy.RunReport { Base = root };
                            int sc;
                            try { sc = Robocopy.Run(subArgs, line => { log(line); rep.Feed(line); }, stop); }
                            catch (Exception ex) { log("ERROR starting robocopy: " + ex.Message); sc = 16; }
                            log("==== exit code " + sc + ": " + Robocopy.DescribeExit(sc));
                            if (sc >= 0) foreach (var line in rep.Summary(preview)) log(line);
                            if (sc >= 8) failed++;
                            if (!preview && sc >= 0) Robocopy.Unhide(im.Item2, log);
                            if (sc < 0) { halted = true; break; }
                        }
                        if (halted) { log("==== stopped - remaining jobs not run."); break; }
                    }
                }
                log("==== done" + (failed > 0 ? " - " + failed + " job(s) failed" : ""));
                return stop() ? "Stopped." : failed > 0 ? failed + " sync job(s) failed - see the log."
                     : (preview ? "Preview finished - nothing was changed." : "Sync finished.");
            }, after: () => RefreshJobs(media, FirstSelected(media)));
        }
    }
}
