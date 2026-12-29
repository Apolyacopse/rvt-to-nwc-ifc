using System.Diagnostics;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace AvaTools.RvtToNwc
{
    /// <summary>The only window: pick models, choose the output, run, watch the status of every model.</summary>
    internal sealed class MainForm : Form
    {
        private const string Title = "AVA Tools - RVT to NWC Converter";
        private static readonly Color Brand = ColorTranslator.FromHtml("#C70D19");
        private static readonly Color Border = ColorTranslator.FromHtml("#D0D0D0");
        private static readonly Color TextColor = ColorTranslator.FromHtml("#202020");
        private static readonly Color MutedText = ColorTranslator.FromHtml("#595959");
        private static readonly Regex Backup = new Regex(@"\.\d{4}\.rvt$", RegexOptions.IgnoreCase);

        private const int DesignWidth = 860, DesignHeight = 600;
        private readonly float _scale;
        private readonly RunOptions _options;
        private readonly ListView _models;
        private readonly TextBox _output;
        private readonly ComboBox _together;
        private readonly Label _state;
        private readonly Button _run, _stop, _openFolder;
        private readonly List<Control> _inputs = new List<Control>();
        private CancellationTokenSource _cancel;
        private bool _running;
        private string _lastOutput;

        public MainForm(RunOptions options)
        {
            _options = options;
            _scale = ScreenScale();
            AutoScaleMode = AutoScaleMode.None;
            Text = Title + " " + Job.ProgramVersion;
            Font = MakeFont(FontStyle.Regular);
            BackColor = Color.White;
            ForeColor = TextColor;
            ClientSize = new Size(Px(DesignWidth), Px(DesignHeight));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            AddLabel("&Models to convert", 16, 12, 400);
            _models = new ListView
            {
                View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true,
                AccessibleName = "Models to convert", ShowItemToolTips = true
            };
            foreach (var column in new[] { new { T = "Model", W = 210 }, new { T = "Folder", W = 210 },
                                           new { T = "Saved in", W = 66 }, new { T = "Status", W = 180 } })
                _models.Columns.Add(column.T, Px(column.W));
            Place(_models, 16, 34, 688, 264);
            _models.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete && !_running) RemoveSelected(); };
            _inputs.Add(AddButton("Add &files...", 716, 34, 128, PickFiles));
            _inputs.Add(AddButton("Add f&older...", 716, 71, 128, PickFolder));
            _inputs.Add(AddButton("Remo&ve", 716, 108, 128, RemoveSelected));
            _inputs.Add(AddButton("C&lear", 716, 145, 128, () => _models.Items.Clear()));

            AddLabel("O&utput folder", 16, 312, 400);
            _output = new TextBox { Text = options.Output, AccessibleName = "Output folder" };
            Place(_output, 16, 334, 688, 24);
            _inputs.Add(_output);
            _inputs.Add(AddButton("&Browse...", 716, 330, 128, PickOutput));

            AddLabel("Fixed master 3D view", 16, 372, 400);
            AddLabel("Included: model categories, detail level Fine, all phases, original elements, all Revit parameters, shared coordinates.\n"
                     + "Left out: DWG and other CAD, grids, levels, rooms, spaces, annotation, linked models. No section box.",
                     16, 394, 828, 40, MutedText);
            AddLabel("Reads the RVT files directly. Neither Revit nor Navisworks is started or has to be installed.\n"
                     + "Models are only read and existing files are never replaced. Linked models are not included: add them to the list.\n"
                     + "Missing or incomplete elements are listed in a _check.csv file next to each NWC. Read it before using the model.",
                     16, 454, 828, 58, MutedText);
            _state = AddLabel("Add the Revit models, then choose Run.", 16, 532, 414, 56);
            _state.UseMnemonic = false;
            _together = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Models at the same time" };
            _together.Items.AddRange(new object[] { "Automatic", "1", "2", "3", "4" });
            _together.SelectedIndex = Math.Clamp(options.Parallel, 0, 4);
            AddLabel("Models at the &same time", 716, 192, 140);
            Place(_together, 716, 214, 128, 24);
            _inputs.Add(_together);
            _openFolder = AddButton("Open fol&der", 440, 554, 128, OpenOutput);
            _openFolder.Visible = false;
            _stop = AddButton("S&top", 578, 554, 128, RequestStop);
            _stop.Enabled = false;
            _run = AddButton("&Run", 716, 554, 128, StartRun, true);
            _inputs.Add(_run);

            Shown += (s, e) => AddModels(options.Models.Where(File.Exists));
            FormClosing += OnClosing;
        }

        // ---- Building blocks --------------------------------------------------------------------------

        private static float ScreenScale()
        {
            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero))
            {
                // Keep the window and its title bar inside the usable screen.
                float fits = Math.Min(Screen.PrimaryScreen.WorkingArea.Height / (DesignHeight + 48f),
                                      Screen.PrimaryScreen.WorkingArea.Width / (DesignWidth + 16f));
                return Math.Min(Math.Max(1f, graphics.DpiX / 96f), fits);
            }
        }

        private int Px(int design)
        {
            return (int)Math.Round(design * _scale);
        }

        private Font MakeFont(FontStyle style)
        {
            return new Font("Tahoma", Px(12), style, GraphicsUnit.Pixel);
        }

        private void Place(Control control, int x, int y, int width, int height)
        {
            control.Location = new Point(Px(x), Px(y));
            control.Size = new Size(Px(width), Px(height));
            Controls.Add(control);
        }

        private Label AddLabel(string text, int x, int y, int width, int height = 20, Color? color = null)
        {
            var label = new Label { Text = text, ForeColor = color ?? TextColor };
            Place(label, x, y, width, height);
            return label;
        }

        private Button AddButton(string text, int x, int y, int width, Action click, bool primary = false)
        {
            var button = new Button
            {
                Text = text, FlatStyle = FlatStyle.Flat, Font = MakeFont(FontStyle.Bold),
                BackColor = primary ? Brand : Color.White, ForeColor = primary ? Color.White : TextColor
            };
            button.FlatAppearance.BorderColor = primary ? Brand : Border;
            button.Click += (s, e) => click();
            Place(button, x, y, width, 30);
            return button;
        }

        private void Warn(string text)
        {
            MessageBox.Show(this, text, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // ---- The model list ---------------------------------------------------------------------------

        private void AddModels(IEnumerable<string> paths)
        {
            var known = new HashSet<string>(_models.Items.Cast<ListViewItem>().Select(i => (string)i.Tag),
                                            StringComparer.OrdinalIgnoreCase);
            Cursor = Cursors.WaitCursor;
            foreach (string path in paths.Where(p => !Backup.IsMatch(p)).ToList())
            {
                if (!known.Add(path))
                    continue;
                string version;
                try
                {
                    version = new RvtIO.RvtFileReader().ReadMetadata(path).RevitVersion ?? "?";
                }
                catch (Exception)
                {
                    version = "?";
                }
                _models.Items.Add(new ListViewItem(new[]
                {
                    Path.GetFileName(path), Path.GetDirectoryName(path), version, version == "?" ? "Version not readable" : "Ready"
                }) { Tag = path, ToolTipText = path });
            }
            Cursor = Cursors.Default;
        }

        private void PickFiles()
        {
            using (var dialog = new OpenFileDialog { Filter = "Revit models (*.rvt)|*.rvt", Multiselect = true })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    AddModels(dialog.FileNames);
        }

        private void PickFolder()
        {
            using (var dialog = new FolderBrowserDialog { Description = "Folder with Revit models (subfolders included)" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                try
                {
                    AddModels(Directory.GetFiles(dialog.SelectedPath, "*.rvt", SearchOption.AllDirectories).OrderBy(p => p));
                }
                catch (Exception ex)
                {
                    Warn(ex.Message);
                }
            }
        }

        private void RemoveSelected()
        {
            foreach (ListViewItem item in _models.SelectedItems.Cast<ListViewItem>().ToList())
                _models.Items.Remove(item);
        }

        private void PickOutput()
        {
            using (var dialog = new FolderBrowserDialog { Description = "Output folder" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    _output.Text = dialog.SelectedPath;
        }

        private void OpenOutput()
        {
            try
            {
                Process.Start(new ProcessStartInfo(_lastOutput) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Warn(ex.Message);
            }
        }

        // ---- The run ----------------------------------------------------------------------------------

        private void StartRun()
        {
            string output = _output.Text.Trim().Trim('"');
            if (_models.Items.Count == 0)
            {
                Warn("Add at least one model.");
                return;
            }
            if (!Path.IsPathRooted(output) || !Directory.Exists(output))
            {
                Warn("Select an existing output folder.");
                return;
            }
            _options.Models = _models.Items.Cast<ListViewItem>().Select(i => (string)i.Tag).ToList();
            _options.Output = output;
            _options.Parallel = _together.SelectedIndex;
            _options.Save();

            _lastOutput = output;
            _cancel = new CancellationTokenSource();
            SetRunning(true);
            _state.Text = "Converting...";
            foreach (ListViewItem item in _models.Items)
                item.SubItems[3].Text = Status.Waiting;

            var runner = new BatchRunner(_options, _cancel.Token,
                (index, state, result) => BeginInvoke((Action)(() => ShowState(index, state, result))));
            new Thread(() =>
            {
                string problem = null;
                try
                {
                    runner.Run();
                }
                catch (Exception ex)
                {
                    problem = ex.Message;
                }
                BeginInvoke((Action)(() => EndRun(runner, problem)));
            }).Start();
        }

        private void ShowState(int index, string state, ModelResult result)
        {
            ListViewItem item = _models.Items[index];
            string notes = result == null ? "" : string.Join("\n", result.Notes);
            item.SubItems[3].Text = notes.Length > 0 ? state + ": " + result.Notes[0] : state;
            item.ToolTipText = (string)item.Tag + "\n" + notes;
            if (result == null)
                item.EnsureVisible();
        }

        private void EndRun(BatchRunner runner, string problem)
        {
            SetRunning(false);
            _openFolder.Visible = true;
            if (problem != null)
            {
                _state.Text = "Stopped: " + problem;
                return;
            }
            _state.Text = string.Join(", ", runner.Results.GroupBy(p => p.Status).OrderBy(g => g.Key)
                .Select(g => g.Key + ": " + g.Count())) + "\nLog: " + Path.GetFileName(runner.LogPath);
        }

        private void SetRunning(bool running)
        {
            _running = running;
            foreach (Control control in _inputs)
                control.Enabled = !running;
            _stop.Enabled = running;
            _stop.Text = "S&top";
        }

        private void RequestStop()
        {
            _cancel.Cancel();
            _stop.Enabled = false;
            _state.Text = "Stopping...";
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (!_running)
                return;
            e.Cancel = true;
            Warn("A conversion is running. Choose Stop first.");
        }
    }
}
