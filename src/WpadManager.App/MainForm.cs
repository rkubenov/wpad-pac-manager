using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using WpadManager.Core;
using WpadManager.Core.Model;
using WpadManager.Core.Parser;
using WpadManager.Core.Generator;
using WpadManager.Core.Validate;
using WpadManager.Core.Analyze;
using WpadManager.Core.Simulate;
using WpadManager.Core.Storage;
using WpadManager.Core.Resolve;

namespace WpadManager.App
{
    // Main GUI window. PacMagic-style: a grid of rules on top, a findings panel below,
    // and a toolbar. The app is a workspace of several open documents: each opened
    // .pac/.dat is one Store with its OWN current rules + history/audit, persisted in a
    // sidecar "<file>.history.json" next to that file. A small wpad-workspace.json next to
    // the .exe remembers which files are open, which is active, and the theme.
    internal class MainForm : Form
    {
        private readonly string _workspacePath;
        private readonly List<Store> _docs = new List<Store>();
        // Files of the workspace that could not be opened (network folder offline, file locked
        // or broken). They stay in the list, after the open ones, until the user removes them.
        private readonly List<string> _unavailable = new List<string>();
        private readonly Dictionary<Store, FileState> _fileState = new Dictionary<Store, FileState>();
        private readonly List<string> _startupWarnings = new List<string>();
        private string _historyDir;   // where each file's history lives (Settings → History folder)
        private int _active = -1;
        private bool _suppressSelect = false;
        private bool _appliedDark = false;
        private readonly RuleSet _emptySet = new RuleSet();

        private DataGridView _grid;
        private ListBox _findings;
        private List<Finding> _shown = new List<Finding>();   // the lines of _findings below its first one
        private Store _shownFor;                              // the file they are about
        private TextBox _search;
        private Label _searchCount;
        private ToolStripStatusLabel _status;
        private ToolStripComboBox _files;
        private SaveButton _save;
        private int _findingsHeight;   // at 100% scale

        private const string AppTitle = "WPAD / PAC File Manager " + AppVersion.Number;

        public MainForm() : this(null) { }

        // openFile: a file passed on the command line ("Open with…"); it is opened (or
        // switched to, if already in the workspace) after the workspace reloads.
        public MainForm(string openFile)
        {
            _workspacePath = RuleStore.WorkspacePath();
            // The theme must be known before building the controls.
            WorkspaceState saved = RuleStore.LoadWorkspace(_workspacePath);
            Theme.Set(saved.Theme);
            _findingsHeight = Math.Max(60, Math.Min(saved.FindingsHeight > 0 ? saved.FindingsHeight : 170, 1000));
            _historyDir = string.IsNullOrEmpty(saved.HistoryDir) ? RuleStore.DefaultHistoryDir() : saved.HistoryDir;

            Text = AppTitle;
            Width = Dpi.Px(1040);
            Height = Math.Min(Dpi.Px(700), Screen.PrimaryScreen.WorkingArea.Height);
            StartPosition = FormStartPosition.CenterScreen;
            // Reuse the icon embedded in the .exe for the title bar / taskbar.
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }

            BuildAllUi();
            FitWidthToToolbar();
            LoadWorkspace();
            if (openFile != null && !AlreadyOpen(openFile))
            {
                Store d = OpenDocument(Path.GetFullPath(openFile), false);
                if (d != null) { _docs.Add(d); _active = _docs.Count - 1; }
            }
            if (openFile != null) SaveWorkspace();
            RefreshAll();

            // "Match Windows" follows the system light/dark switch (and high contrast) live.
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += SystemThemeChanged;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            // SystemEvents is static: unsubscribe or it keeps this form alive.
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= SystemThemeChanged;
            base.OnFormClosed(e);
        }

        private void SystemThemeChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke((MethodInvoker)delegate
            {
                if (!IsDisposed && Theme.IsDark != _appliedDark) RebuildUi();
            });
        }

        // What the app knows about an open file beyond its Store; never persisted.
        private sealed class FileState
        {
            public System.Text.Encoding Encoding = TextFile.Utf8NoBom;   // written back as it was read
            public string DiskFingerprint;   // content hash when last read/written: detects edits by others
            public bool Dirty;               // edited since it was opened / last written
        }

        private string HistoryFileOf(Store d)
        {
            return RuleStore.HistoryPath(d.SourcePath, _historyDir);
        }

        private FileState StateOf(Store d)
        {
            FileState s;
            if (!_fileState.TryGetValue(d, out s)) { s = new FileState(); _fileState[d] = s; }
            return s;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Problems found while silently reopening the workspace, reported once visible.
            if (_startupWarnings.Count > 0)
                MessageBox.Show(this, string.Join("\n\n", _startupWarnings.ToArray()),
                    "Opening files", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _startupWarnings.Clear();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            List<string> dirty = new List<string>();
            for (int i = 0; i < _docs.Count; i++)
                if (StateOf(_docs[i]).Dirty) dirty.Add(Path.GetFileName(_docs[i].SourcePath));
            if (dirty.Count > 0 && e.CloseReason == CloseReason.UserClosing &&
                MessageBox.Show(this,
                    "There are unsaved changes in:\n\n" +
                    " - " + string.Join("\n - ", dirty.ToArray()) +
                    "\n\nClose without saving?",
                    "Unsaved changes",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                e.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        // ---- active document accessors ----

        private Store Doc
        {
            get { return (_active >= 0 && _active < _docs.Count) ? _docs[_active] : null; }
        }

        private RuleSet Current
        {
            get { Store d = Doc; return (d != null && d.Current != null) ? d.Current : _emptySet; }
        }

        private string SourcePath
        {
            get { Store d = Doc; return d != null ? d.SourcePath : null; }
        }

        // ---- layout ----

        private void BuildAllUi()
        {
            BuildToolbar();
            BuildGrid();
            BuildFindings();
            BuildStatusBar();
            // Docking runs from the back of the z-order to the front: the grid, which takes
            // what is left, must come last or the toolbar covers its column headers.
            _grid.Parent.BringToFront();
            Theme.Apply(this);
            _appliedDark = Theme.IsDark;
        }

        // Open wide enough that no toolbar button starts out in the overflow menu,
        // but never wider than the screen's working area.
        private void FitWidthToToolbar()
        {
            foreach (Control c in Controls)
            {
                ToolStrip ts = c as ToolStrip;
                if (ts == null || ts is StatusStrip) continue;
                // ToolStrip.GetPreferredSize under-reports once items overflow, so add them up.
                int need = ts.Padding.Horizontal + (Width - ClientSize.Width) + Dpi.Px(24);
                foreach (ToolStripItem it in ts.Items)
                    need += it.GetPreferredSize(Size.Empty).Width + it.Margin.Horizontal;
                int max = Screen.FromControl(this).WorkingArea.Width;
                Width = Math.Min(Math.Max(Width, need), max);
            }
        }

        // Rebuild the whole window after a theme change (state lives in _docs).
        private void RebuildUi()
        {
            Control[] old = new Control[Controls.Count];
            Controls.CopyTo(old, 0);
            Controls.Clear();
            for (int i = 0; i < old.Length; i++) old[i].Dispose();   // free their window handles
            BuildAllUi();
            RefreshAll();
        }

        private void BuildToolbar()
        {
            ToolStrip ts = new ToolStrip();
            ts.GripStyle = ToolStripGripStyle.Hidden;
            ts.ImageScalingSize = new Size(Icons.Size, Icons.Size);

            ToolStripDropDownButton file = new ToolStripDropDownButton("File");
            file.Image = Icons.Get(Icons.File);
            file.Overflow = ToolStripItemOverflow.Never;
            file.DropDownItems.Add(FileItem("Import…", Icons.Open, "Ctrl+O", "Open a .pac/.dat file", ImportPac));
            file.DropDownItems.Add(FileItem("New…", Icons.File, "Ctrl+N", "Create a new file", NewFile));
            file.DropDownItems.Add(FileItem("Export…", Icons.Export, null, "Save a copy to another file", ExportPac));
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add(FileItem("Close", Icons.Close, null,
                "Remove the file from the list (it stays on disk)", CloseFile));
            ts.Items.Add(file);

            _files = new ToolStripComboBox();
            _files.DropDownStyle = ComboBoxStyle.DropDownList;
            _files.ComboBox.MinimumSize = new Size(Dpi.Px(200), 0);   // the toolbar ignores Width
            _files.ToolTipText = "The file you are working on";
            _files.ComboBox.AccessibleName = "Open file";
            _files.SelectedIndexChanged += FileSelected;
            ts.Items.Add(_files);
            _save = new SaveButton();
            _save.Click += SaveToFile;
            _save.Overflow = ToolStripItemOverflow.Never;   // however narrow the window is
            _save.ToolTipText = "Write the rules to the file (Ctrl+S)";
            _save.Margin = new Padding(Dpi.Px(6), 1, Dpi.Px(6), 2);
            ts.Items.Add(_save);
            AddButton(ts, "History", Icons.History, "Earlier versions of this file", OpenHistory);
            ts.Items.Add(new ToolStripSeparator());

            AddButton(ts, "Add", Icons.Add, "Add a rule", AddRule);
            AddButton(ts, "Edit", Icons.Edit, "Edit the selected rule (Enter)", EditRule);
            AddButton(ts, "Delete", Icons.Delete, "Delete the selected rule (Delete)", DeleteRule);
            AddButton(ts, "On/off", Icons.OnOff, "Switch the selected rule on or off (Space)", ToggleEnabled);
            ts.Items.Add(new ToolStripSeparator());
            AddButton(ts, "Check", Icons.Check, "Check the file again (F5)", RunChecks);
            AddButton(ts, "DNS", Icons.Dns, "Check that the rules' domains exist in DNS", DnsResolveAll);
            AddButton(ts, "Simulator", Icons.Simulator, "See which proxy a web address gets", OpenSimulate);

            // Rarely used choices share one drop-down so the busy toolbar keeps its room.
            ToolStripDropDownButton settings = new ToolStripDropDownButton("Settings");
            settings.Image = Icons.Get(Icons.Settings);
            settings.Alignment = ToolStripItemAlignment.Right;
            settings.Overflow = ToolStripItemOverflow.Never;   // always reachable, even in a narrow window

            ToolStripMenuItem theme = new ToolStripMenuItem("Theme");
            theme.DropDownItems.Add(Choice("Match Windows", Theme.Mode == ThemeMode.System,
                delegate { SetTheme(ThemeMode.System); }));
            theme.DropDownItems.Add(Choice("Light", Theme.Mode == ThemeMode.Light,
                delegate { SetTheme(ThemeMode.Light); }));
            theme.DropDownItems.Add(Choice("Dark", Theme.Mode == ThemeMode.Dark,
                delegate { SetTheme(ThemeMode.Dark); }));

            ToolStripMenuItem history = new ToolStripMenuItem("History folder");
            ToolStripMenuItem where = new ToolStripMenuItem(_historyDir);
            where.Enabled = false;   // shows the current folder
            history.DropDownItems.Add(where);
            history.DropDownItems.Add(new ToolStripMenuItem("Choose folder…", null,
                delegate { ChangeHistoryDir(); }));
            history.DropDownItems.Add(new ToolStripMenuItem("Default (next to the program)",
                null, delegate { MoveHistoryTo(RuleStore.DefaultHistoryDir()); }));

            settings.DropDownItems.Add(theme);
            settings.DropDownItems.Add(history);
            settings.DropDownItems.Add(new ToolStripMenuItem("Allowed domains and proxies…", null,
                delegate { EditAllowed(); }));
            ts.Items.Add(settings);

            Controls.Add(ts);
        }

        private static ToolStripMenuItem Choice(string text, bool isChecked, EventHandler onClick)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            mi.Checked = isChecked;
            mi.Click += onClick;
            return mi;
        }

        private static void AddButton(ToolStrip ts, string text, char icon, string tip, EventHandler handler)
        {
            ToolStripButton b = new ToolStripButton(text, Icons.Get(icon), handler);
            b.ToolTipText = tip;
            ts.Items.Add(b);
        }

        private static ToolStripMenuItem FileItem(string text, char icon, string keys, string tip, EventHandler handler)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text, Icons.Get(icon), handler);
            mi.ShortcutKeyDisplayString = keys;
            mi.ToolTipText = tip;
            return mi;
        }

        private void BuildGrid()
        {
            _grid = new DataGridView();
            _grid.Dock = DockStyle.Fill;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.ReadOnly = true;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.MultiSelect = false;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.RowHeadersVisible = false;
            _grid.ColumnHeadersHeight = Dpi.Px(23);
            _grid.CellDoubleClick += GridDoubleClick;
            _grid.CellMouseDown += GridMouseDown;
            _grid.ContextMenuStrip = BuildGridMenu();

            _grid.Columns.Add(Col("order", "#", 40));
            _grid.Columns.Add(Col("enabled", "On", 50));
            _grid.Columns.Add(Col("problem", "!", 28));
            _grid.Columns["problem"].HeaderCell.ToolTipText = "Problems found by the check";
            _grid.Columns["problem"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _grid.Columns.Add(Col("cond", "Condition", 320));
            _grid.Columns.Add(Col("action", "Action", 200));
            _grid.Columns.Add(Col("comment", "Comment", 200));
            Share("cond", 45, 160);
            Share("action", 32, 120);
            Share("comment", 23, 80);
            if (!SystemInformation.HighContrast)
            {
                _grid.BackgroundColor = Theme.P.Input;   // no gray field below the last rule
                _grid.GridColor = Theme.P.GridLine;
            }

            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.Controls.Add(_grid);
            p.Controls.Add(BuildSearch());   // docks above the table
            Controls.Add(p);
        }

        private Panel BuildSearch()
        {
            Panel bar = new Panel();
            bar.Dock = DockStyle.Top;
            Label label = new Label();
            label.Text = "Find:";
            label.AutoSize = true;
            label.Location = new Point(Dpi.Px(6), Dpi.Px(8));
            _search = new TextBox();
            _search.SetBounds(Dpi.Px(44), Dpi.Px(5), Dpi.Px(300), Dpi.Px(20));
            _search.TextChanged += delegate { ApplySearch(); SetStatus(); };
            _searchCount = new Label();
            _searchCount.AutoSize = true;
            _searchCount.Location = new Point(Dpi.Px(352), Dpi.Px(8));
            ToolTip tip = new ToolTip();
            tip.SetToolTip(_search, "Show only the rules with this text in the condition, action or comment (Ctrl+F). Esc shows all.");
            bar.Disposed += delegate { tip.Dispose(); };
            bar.Height = _search.Bottom + Dpi.Px(6);
            bar.TabIndex = 1;   // the table gets the focus first
            bar.Controls.Add(label); bar.Controls.Add(_search); bar.Controls.Add(_searchCount);
            return bar;
        }

        // Rows that do not match are hidden, not removed: a row's position stays its rule's.
        private void ApplySearch()
        {
            string text = _search.Text.Trim();
            int found = 0;
            int rules = Current.Rules.Count;
            int firstShown = -1;
            _grid.SuspendLayout();
            for (int i = 0; i < _grid.Rows.Count; i++)
            {
                bool show = text.Length == 0 || RowHas(_grid.Rows[i], text);
                if (show && i < rules) found++;
                if (show && firstShown < 0) firstShown = i;
                if (_grid.Rows[i].Visible != show) _grid.Rows[i].Visible = show;
            }
            _grid.ResumeLayout();
            _searchCount.Text = text.Length == 0 ? "" : found + " of " + rules + (rules == 1 ? " rule" : " rules");

            // Delete and On/off act on the selected rule, so it must never be a hidden one.
            int selected = SelectedRowIndex();
            if (selected >= 0 && _grid.Rows[selected].Visible) return;
            _grid.ClearSelection();
            if (firstShown >= 0) SelectRow(firstShown);
        }

        private static bool RowHas(DataGridViewRow row, string text)
        {
            foreach (string column in new string[] { "cond", "action", "comment" })
                if (row.Cells[column].Value.ToString().IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // Right-click menu on a rule. Order is what a PAC file is about (first match wins), so
        // moving rules up/down is here too — e.g. to fix a broad rule shadowing a narrow one.
        private ContextMenuStrip BuildGridMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem edit = new ToolStripMenuItem("Edit…", null,
                delegate { EditSelected(); });
            edit.ShortcutKeyDisplayString = "Enter";
            ToolStripMenuItem toggle = new ToolStripMenuItem("On/off", null, ToggleEnabled);
            toggle.ShortcutKeyDisplayString = "Space";
            ToolStripMenuItem up = new ToolStripMenuItem("Move up", null,
                delegate { MoveSelected(-1); });
            up.ShortcutKeyDisplayString = "Ctrl+↑";
            ToolStripMenuItem down = new ToolStripMenuItem("Move down", null,
                delegate { MoveSelected(1); });
            down.ShortcutKeyDisplayString = "Ctrl+↓";
            ToolStripMenuItem del = new ToolStripMenuItem("Delete", null, DeleteRule);
            del.ShortcutKeyDisplayString = "Del";
            menu.Items.AddRange(new ToolStripItem[] { edit, toggle, new ToolStripSeparator(), up, down,
                new ToolStripSeparator(), del });

            // The "(default)" row can only be edited; the first/last rule cannot move further.
            menu.Opening += delegate
            {
                int i = SelectedRuleIndex();
                toggle.Enabled = del.Enabled = i >= 0;
                bool all = _search.Text.Trim().Length == 0;   // see MoveSelected
                up.Enabled = all && i > 0;
                down.Enabled = all && i >= 0 && i < Current.Rules.Count - 1;
            };
            Theme.StyleMenu(menu);
            return menu;
        }

        private int SelectedRowIndex()
        {
            return _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Index : -1;
        }

        // Right-click selects the row under the mouse first, so the menu acts on it.
        private void GridMouseDown(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
            _grid.ClearSelection();
            _grid.Rows[e.RowIndex].Selected = true;
            _grid.CurrentCell = _grid.Rows[e.RowIndex].Cells[Math.Max(e.ColumnIndex, 0)];
        }

        // All keyboard shortcuts of the window. The table's own act only while it has the focus,
        // so Delete, Space and Enter keep their meaning in the search box.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Action run = null;
            bool repeats = false;
            if (keyData == (Keys.Control | Keys.S)) run = delegate { SaveToFile(null, EventArgs.Empty); };
            else if (keyData == (Keys.Control | Keys.O)) run = delegate { ImportPac(null, EventArgs.Empty); };
            else if (keyData == (Keys.Control | Keys.N)) run = delegate { NewFile(null, EventArgs.Empty); };
            else if (keyData == Keys.F5) run = delegate { if (Doc != null) RunChecks(null, EventArgs.Empty); };
            else if (keyData == (Keys.Control | Keys.F)) run = delegate { _search.Focus(); _search.SelectAll(); };
            else if (_grid.Focused && Doc != null)
            {
                if (keyData == Keys.Enter) run = EditSelected;
                else if (keyData == Keys.Delete) run = delegate { DeleteRule(null, EventArgs.Empty); };
                else if (keyData == Keys.Space) run = delegate { ToggleEnabled(null, EventArgs.Empty); };
                else if (keyData == Keys.Escape && _search.Text.Length > 0) run = delegate { _search.Text = ""; };
                else if (keyData == (Keys.Control | Keys.Up)) { run = delegate { MoveSelected(-1); }; repeats = true; }
                else if (keyData == (Keys.Control | Keys.Down)) { run = delegate { MoveSelected(1); }; repeats = true; }
            }
            else if (_search.Focused)
            {
                if (keyData == Keys.Escape) run = delegate { _search.Text = ""; _grid.Focus(); };
                else if (keyData == Keys.Enter || keyData == Keys.Down) run = delegate { _grid.Focus(); };
            }
            else if (_findings.Focused && keyData == Keys.Enter) run = GoToFinding;

            if (run == null) return base.ProcessCmdKey(ref msg, keyData);
            // A key held down must not switch a rule on and off again and again.
            bool held = (msg.LParam.ToInt64() & (1L << 30)) != 0;
            if (!held || repeats) run();
            return true;
        }

        private void MoveSelected(int delta)
        {
            if (!RequireDoc()) return;
            int i = SelectedRuleIndex();
            if (i < 0) return;
            if (_search.Text.Trim().Length > 0)
            {
                // The neighbour it would change places with may be hidden.
                _status.Text = "Clear the search (Esc) to move rules.";
                return;
            }
            int to = Current.MoveRule(i, delta);
            if (to < 0) return;
            Current.Rules[to].UpdatedAt = Iso.Now();
            AfterMutation(to);
        }

        // The column takes this part of the width left over by the narrow columns.
        private void Share(string column, int percent, int least)
        {
            DataGridViewColumn c = _grid.Columns[column];
            c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            c.FillWeight = percent;
            c.MinimumWidth = Dpi.Px(least);
        }

        private DataGridViewTextBoxColumn Col(string name, string header, int width)
        {
            DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn();
            c.Name = name; c.HeaderText = header; c.Width = Dpi.Px(width);
            c.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            return c;
        }

        private void BuildFindings()
        {
            _findings = new ListBox();
            _findings.Dock = DockStyle.Bottom;
            _findings.IntegralHeight = false;
            _findings.Height = Math.Min(Dpi.Px(_findingsHeight), MostForFindings());
            _findings.HorizontalScrollbar = true;
            _findings.Font = new Font(FontFamily.GenericMonospace, 8.5f);
            // Owner-drawn so each line is colored by its severity (in both themes).
            _findings.DrawMode = DrawMode.OwnerDrawFixed;
            _findings.ItemHeight = TextRenderer.MeasureText("Ag", _findings.Font).Height + 2;
            _findings.DrawItem += FindingsDrawItem;
            _findings.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
            {
                if (_findings.IndexFromPoint(e.Location) == _findings.SelectedIndex) GoToFinding();
            };

            Splitter bar = new Splitter();   // drag to give the list more or less room
            bar.Dock = DockStyle.Bottom;
            bar.Height = Dpi.Px(5);
            bar.MinSize = Dpi.Px(60);
            bar.MinExtra = Dpi.Px(185);   // agrees with MostForFindings
            bar.SplitterMoved += delegate
            {
                _findingsHeight = (int)Math.Round(_findings.Height * 100.0 / Dpi.Px(100));
                SaveWorkspace();
            };
            Controls.Add(bar);        // before the list: docks above it
            Controls.Add(_findings);
        }

        // The toolbar, the search and a few rules always stay in view.
        private int MostForFindings()
        {
            return Math.Max(Dpi.Px(60), ClientSize.Height - Dpi.Px(230));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_findings == null || _findings.IsDisposed || WindowState == FormWindowState.Minimized) return;
            // Back to the chosen height when there is room again.
            _findings.Height = Math.Min(Dpi.Px(_findingsHeight), MostForFindings());
        }

        private void FindingsDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            string line = _findings.Items[e.Index].ToString();
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Palette p = Theme.P;
            Color back = selected ? p.Selection : _findings.BackColor;
            Color fore = selected ? p.SelectionText : Theme.SeverityColor(line, _findings.ForeColor);
            using (SolidBrush b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, line, e.Font, e.Bounds, fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            e.DrawFocusRectangle();
        }

        private void BuildStatusBar()
        {
            StatusStrip ss = new StatusStrip();
            _status = new ToolStripStatusLabel();
            // Spring: take the free width and clip a long path, instead of the StatusStrip
            // hiding the whole label once the text is wider than the window.
            _status.Spring = true;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            ss.Items.Add(_status);
            Controls.Add(ss);
        }

        // ---- allowed domains and proxies ----

        private void EditAllowed()
        {
            string path = AllowedLists.DefaultPath();
            AllowedLists lists = AllowedLists.Load(path);
            if (lists.Problem != null)
            {
                // Not opened as empty: saving would then drop the entries that are in it.
                MessageBox.Show(this, lists.Problem + "\n\nCorrect the file, or delete it to start again.",
                    "Allowed domains and proxies", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            using (AllowedForm f = new AllowedForm(lists, Doc != null ? PacGenerator.Generate(Current) : null))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                try { f.Lists.Save(path); }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not save the lists:\n" + ex.Message,
                        "Allowed domains and proxies", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
            if (Doc != null) RunChecks(null, EventArgs.Empty);
        }

        // ---- history folder ----

        private void ChangeHistoryDir()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Folder for version history. Do not pick the web server's folder: anyone could download it from there. " +
                    "A folder shared by the admins gives a shared history.";
                d.SelectedPath = _historyDir;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                MoveHistoryTo(d.SelectedPath);
            }
        }

        // Switch to another history folder, taking every history along — of open and closed
        // files alike, merged with anything already there — so no version is left behind.
        // Old copies are removed only once everything has been written to the new folder.
        private void MoveHistoryTo(string dir)
        {
            if (PathEq(dir, _historyDir)) return;
            List<string> failed = new List<string>();
            List<string> moved = new List<string>();
            try
            {
                if (Directory.Exists(_historyDir))
                    foreach (string f in Directory.GetFiles(_historyDir, "*.history.json"))
                    {
                        string aside;
                        Store s = RuleStore.LoadOrRecover(f, out aside);
                        if (aside != null) continue;   // damaged: left (renamed) in the old folder
                        RuleStore.SaveMerged(Path.Combine(dir, Path.GetFileName(f)), s);
                        moved.Add(f);
                    }
                for (int i = 0; i < _docs.Count; i++)   // plus what is only in memory so far
                    RuleStore.SaveMerged(RuleStore.HistoryPath(_docs[i].SourcePath, dir), _docs[i]);
            }
            catch (Exception ex)
            {
                failed.Add(ex.Message);
            }
            if (failed.Count == 0)
                for (int i = 0; i < moved.Count; i++)
                {
                    try { File.Delete(moved[i]); } catch { }
                }
            if (failed.Count > 0)
            {
                MessageBox.Show(this, "Folder not changed: could not write the history:\n\n" + string.Join("\n", failed.ToArray()),
                    "History folder", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            _historyDir = dir;
            SaveWorkspace();
            this.BeginInvoke((MethodInvoker)delegate { RebuildUi(); });   // refresh the menu's folder line
            MessageBox.Show(this, "History is now kept in:\n" + dir,
                "History folder", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void SetTheme(ThemeMode mode)
        {
            if (Theme.Mode == mode) return;
            Theme.Mode = mode;
            SaveWorkspace();
            this.BeginInvoke((MethodInvoker)delegate { RebuildUi(); });
        }

        // ---- workspace (multi-file) ----

        // On launch: reopen every file recorded in the workspace, attaching each one's
        // sidecar history. Falls back to a one-time import of the old single-file store.
        private void LoadWorkspace()
        {
            WorkspaceState ws = RuleStore.LoadWorkspace(_workspacePath);

            if (ws.OpenFiles.Count == 0)
            {
                // Migrate the previous single-file store, if it pointed at a real file.
                Store old;
                try { old = RuleStore.Load(RuleStore.DefaultPath()); }
                catch { return; }   // unreadable legacy store: nothing to migrate
                if (!string.IsNullOrEmpty(old.SourcePath) && File.Exists(old.SourcePath))
                {
                    Store d = OpenDocument(old.SourcePath, false);
                    if (d != null) { _docs.Add(d); _active = 0; SaveWorkspace(); }
                }
                return;
            }

            for (int i = 0; i < ws.OpenFiles.Count; i++)
            {
                Store d = OpenDocument(ws.OpenFiles[i], false);
                if (d != null) _docs.Add(d);
                else if (!string.IsNullOrEmpty(ws.OpenFiles[i])) _unavailable.Add(ws.OpenFiles[i]);
            }
            if (_unavailable.Count > 0)
                _startupWarnings.Add("Files that did not open stay in the list, marked ⚠. To try again, select the file in the list.");
            _active = _docs.Count > 0 ? 0 : -1;
            if (ws.ActiveFile != null)
                for (int i = 0; i < _docs.Count; i++)
                    if (PathEq(_docs[i].SourcePath, ws.ActiveFile)) { _active = i; break; }
        }

        // Parse a .pac/.dat from disk and attach its sidecar history. The file on disk is the
        // source of truth for the rules; the sidecar contributes versions/audit. interactive
        // controls whether problems pop dialogs now; during the silent startup reload they
        // are collected and shown once the window is visible.
        private Store OpenDocument(string path, bool interactive)
        {
            if (!File.Exists(path))
            {
                ReportProblem(interactive, "File not found:\n" + path, MessageBoxIcon.Warning);
                return null;
            }

            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception ex)
            {
                ReportProblem(interactive, "Could not read file:\n" + path + "\n" + ex.Message,
                    MessageBoxIcon.Error);
                return null;
            }
            System.Text.Encoding encoding;
            string src = TextFile.Decode(bytes, out encoding);

            PacImportResult res = PacImporter.Import(src);
            if (!res.Ok)
            {
                ReportProblem(interactive, Path.GetFileName(path) + ": " +
                    "syntax error (line " +
                    res.SyntaxErrorLine + "):\n" + res.SyntaxError, MessageBoxIcon.Error);
                return null;
            }

            // A history file next to the PAC (where older versions kept it — usually the web
            // server's folder, readable by every client) moves into the history folder.
            try
            {
                string damaged;
                if (RuleStore.MigrateLegacySidecar(path, _historyDir, out damaged))
                    ReportProblem(interactive, "The history of “" + Path.GetFileName(path) +
                        "” was moved out of the file's folder (often the web server's, where anyone could download it) to\n" +
                        _historyDir, MessageBoxIcon.Information);
                else if (damaged != null)
                    ReportProblem(interactive, "The old history of “" + Path.GetFileName(path) +
                        "” was damaged. It was kept as\n" + damaged +
                        "\nand a new history was started.", MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                ReportProblem(interactive, "Could not move the old history of “" +
                    Path.GetFileName(path) + "”:\n" + ex.Message, MessageBoxIcon.Warning);
            }

            // Existing history for this file, or empty. A corrupt history file is set aside
            // (never silently overwritten) and a fresh history started.
            string sidecar = RuleStore.HistoryPath(path, _historyDir);
            Store d;
            string movedTo;
            try { d = RuleStore.LoadOrRecover(sidecar, out movedTo); }
            catch (Exception ex)
            {
                ReportProblem(interactive, "Could not read the file's history:\n" +
                    sidecar + "\n" + ex.Message, MessageBoxIcon.Error);
                return null;
            }
            if (movedTo != null)
                ReportProblem(interactive, "The history of “" + Path.GetFileName(path) +
                    "” was damaged. It was kept as\n" + movedTo +
                    "\nand a new history was started.", MessageBoxIcon.Warning);

            d.SourcePath = path;
            d.Current = res.RuleSet;             // rules come from the .dat itself
            if (d.Versions.Count == 0)
            {
                RuleStore.Commit(d, d.Current, Environment.UserName,
                    "Import: " + Path.GetFileName(path));
                try { RuleStore.SaveMerged(sidecar, d); } catch { }
            }

            FileState st = StateOf(d);
            st.Encoding = encoding;
            st.DiskFingerprint = TextFile.Fingerprint(bytes);
            st.Dirty = false;
            return d;
        }

        // Show a problem now, or queue it for after startup.
        private void ReportProblem(bool interactive, string message, MessageBoxIcon icon)
        {
            if (interactive)
                MessageBox.Show(this, message, "Open", MessageBoxButtons.OK, icon);
            else
                _startupWarnings.Add(message);
        }

        // Before overwriting a file on disk: if its content changed since we read or wrote it
        // (another admin, another copy of this tool, a text editor), ask instead of silently
        // discarding those changes.
        private bool ConfirmOverwriteIfChanged(Store d)
        {
            string now;
            try { now = TextFile.Fingerprint(d.SourcePath); }
            catch { return true; }   // unreadable now: the write itself will report the problem
            FileState st = StateOf(d);
            if (now == null || st.DiskFingerprint == null || now == st.DiskFingerprint) return true;
            return MessageBox.Show(this,
                "The file “" + Path.GetFileName(d.SourcePath) +
                "” was changed on disk after you opened it (by another admin or program).\n\n" +
                    "Saving will discard those changes. To see them, close the file and open it again.\n\n" +
                    "Overwrite the file?",
                "File changed on disk",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        // Write the PAC text of an open document (atomically, in its own encoding) and record
        // what is now on disk.
        private void WriteSource(Store d, string pac)
        {
            FileState st = StateOf(d);
            st.Encoding = TextFile.EncodingFor(pac, st.Encoding);
            TextFile.Write(d.SourcePath, pac, st.Encoding);
            st.DiskFingerprint = TextFile.Fingerprint(d.SourcePath);
            st.Dirty = false;
        }

        private void SaveWorkspace()
        {
            // A file that has been opened since (import, "Open with…", a retry) is available again.
            _unavailable.RemoveAll(delegate(string p)
            {
                return _docs.Exists(delegate(Store d) { return PathEq(d.SourcePath, p); });
            });
            WorkspaceState ws = new WorkspaceState();
            for (int i = 0; i < _docs.Count; i++) ws.OpenFiles.Add(_docs[i].SourcePath);
            ws.OpenFiles.AddRange(_unavailable);
            ws.ActiveFile = SourcePath;
            ws.Theme = Theme.Code();
            ws.FindingsHeight = _findingsHeight;
            // The default is stored as "not set", so it keeps following the exe if moved.
            ws.HistoryDir = PathEq(_historyDir, RuleStore.DefaultHistoryDir()) ? null : _historyDir;
            try { RuleStore.SaveWorkspace(_workspacePath, ws); } catch { }
        }

        private void FileSelected(object sender, EventArgs e)
        {
            if (_suppressSelect) return;
            int idx = _files.SelectedIndex;
            if (idx < 0) return;
            if (idx >= _docs.Count)
            {
                // Not from inside the list's own event: this rebuilds the list.
                string path = _unavailable[idx - _docs.Count];
                BeginInvoke((MethodInvoker)delegate { RetryUnavailable(path); });
                return;
            }
            _active = idx;
            _search.Text = "";
            SaveWorkspace();
            UpdateTitle();
            RefreshGrid();
            SetStatus();
            RunChecks(null, null);
        }

        // A file marked ⚠ was selected: try to open it again; if that fails, offer to drop it.
        private void RetryUnavailable(string path)
        {
            Store d = OpenDocument(path, true);   // reports why it failed
            if (d != null)
            {
                _docs.Add(d);
                _active = _docs.Count - 1;
            }
            else if (MessageBox.Show(this,
                "Remove this file from the list?\n\n" + path +
                "\n\nIf it is only temporarily unavailable, keep it: the program will try to open it again.",
                "File unavailable",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                _unavailable.Remove(path);
            SaveWorkspace();
            RefreshAll();   // also puts the list back on the active file
        }

        private void CloseFile(object sender, EventArgs e)
        {
            if (Doc == null) return;
            bool dirty = StateOf(Doc).Dirty;
            if (MessageBox.Show(
                "Close file “" + Path.GetFileName(SourcePath) +
                (dirty
                    ? "”?\n\nIt has UNSAVED changes — they will be lost."
                    : "”?\n\nThe file and its history on disk remain; it is only removed from the list."),
                "Close file",
                MessageBoxButtons.YesNo, dirty ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
                dirty ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) != DialogResult.Yes)
                return;
            _fileState.Remove(Doc);
            _docs.RemoveAt(_active);
            _active = _docs.Count > 0 ? 0 : -1;
            SaveWorkspace();
            RefreshAll();
        }

        private bool AlreadyOpen(string path)
        {
            for (int i = 0; i < _docs.Count; i++)
                if (PathEq(_docs[i].SourcePath, path)) { _active = i; return true; }
            return false;
        }

        private static bool PathEq(string a, string b)
        {
            if (a == null || b == null) return false;
            try
            {
                return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        // ---- data refresh ----

        private void RefreshAll()
        {
            _search.Text = "";
            RebuildFileSelector();
            RefreshGrid();
            SetStatus();
            RunChecks(null, null);
        }

        private void RebuildFileSelector()
        {
            _suppressSelect = true;
            _files.Items.Clear();
            for (int i = 0; i < _docs.Count; i++)
            {
                string p = _docs[i].SourcePath;
                string name = string.IsNullOrEmpty(p) ? "(unnamed)" : Path.GetFileName(p);
                _files.Items.Add(StateOf(_docs[i]).Dirty ? name + " *" : name);   // * = unsaved changes
            }
            for (int i = 0; i < _unavailable.Count; i++)
                _files.Items.Add("⚠ " + Path.GetFileName(_unavailable[i]));
            if (_active >= 0 && _active < _docs.Count) _files.SelectedIndex = _active;
            _suppressSelect = false;
            UpdateTitle();
        }

        private void UpdateTitle()
        {
            Text = AppTitle + (Doc != null
                ? " — " + Path.GetFileName(SourcePath) + (StateOf(Doc).Dirty ? " *" : "")
                : "");
            _save.Unsaved = Doc != null && StateOf(Doc).Dirty;
        }

        private void RefreshGrid()
        {
            _grid.Rows.Clear();
            List<Rule> rules = Current.Rules;
            for (int i = 0; i < rules.Count; i++)
            {
                Rule r = rules[i];
                string cond = r.Condition != null ? PacGenerator.GenCondition(r.Condition) : "(empty)";
                string act = ActionText.Format(r.Action);
                string comment = r.Comment != null ? r.Comment.Replace("\r\n", "\n").Replace("\n", "  |  ") : "";
                int idx = _grid.Rows.Add(r.Order, r.Enabled ? "✓" : "—", "", cond, act, comment);
                if (!r.Enabled) _grid.Rows[idx].DefaultCellStyle.ForeColor = Theme.P.TextMuted;
                else ColorAction(_grid.Rows[idx].Cells["action"], r.Action);
            }
            // The default action row — editable via double-click.
            string def = ActionText.Format(Current.DefaultAction);
            int di = _grid.Rows.Add("→", "", "", "(default)", def,
                "double-click to edit");
            _grid.Rows[di].DefaultCellStyle.ForeColor = Theme.P.Accent;
            ColorAction(_grid.Rows[di].Cells["action"], Current.DefaultAction);
            ApplySearch();
        }

        // Where the traffic goes at first: straight out, or through a proxy.
        private static void ColorAction(DataGridViewCell cell, List<ProxyEntry> action)
        {
            if (SystemInformation.HighContrast || action == null || action.Count == 0) return;
            cell.Style.ForeColor = action[0].Kind == ProxyKind.Direct ? Theme.P.Ok : Theme.P.Info;
        }

        private bool IsDefaultRow(int rowIndex)
        {
            return rowIndex == Current.Rules.Count; // the last row, after all rules
        }

        private void SetStatus()
        {
            if (Doc == null)
            {
                _status.Text = "No files open. Use File → Import, or File → New." + UnavailableNote();
                return;
            }
            _status.Text =
                "File: " + SourcePath +
                "   |   rules: " + Current.Rules.Count +
                "   |   versions: " + Doc.Versions.Count +
                "   |   files open: " + _docs.Count + UnavailableNote();
        }

        private string UnavailableNote()
        {
            return _unavailable.Count == 0 ? "" : "   |   unavailable: " + _unavailable.Count;
        }

        private int SelectedRuleIndex()
        {
            if (_grid.SelectedRows.Count == 0) return -1;
            int idx = _grid.SelectedRows[0].Index;
            if (idx < 0 || idx >= Current.Rules.Count) return -1; // last row = default
            return idx;
        }

        private bool RequireDoc()
        {
            if (Doc != null) return true;
            MessageBox.Show("Open a file first: File → Import, or File → New.",
                "No file", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        // ---- import / new / export ----

        private void ImportPac(object sender, EventArgs e)
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Filter = "PAC / WPAD files (*.pac;*.dat;*.js;*.txt)|*.pac;*.dat;*.js;*.txt|All files (*.*)|*.*";
            if (d.ShowDialog() != DialogResult.OK) return;

            if (AlreadyOpen(d.FileName))
            {
                SaveWorkspace();
                RefreshAll();
                MessageBox.Show("This file is already open — switching to it.",
                    "Import", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Store doc = OpenDocument(d.FileName, true);
            if (doc == null) return;
            _docs.Add(doc);
            _active = _docs.Count - 1;
            SaveWorkspace();
            RefreshAll();

            string note = doc.Current.Unparsed.Count > 0
                ? ("\n\nUnrecognized blocks (kept verbatim): " + doc.Current.Unparsed.Count)
                : "";
            MessageBox.Show("Rules imported: " + doc.Current.Rules.Count + note,
                "Import", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void NewFile(object sender, EventArgs e)
        {
            SaveFileDialog d = new SaveFileDialog();
            d.Filter = "PAC file (*.pac)|*.pac|WPAD file (*.dat)|*.dat|All files (*.*)|*.*";
            d.FileName = "proxy.pac";
            if (d.ShowDialog() != DialogResult.OK) return;

            if (AlreadyOpen(d.FileName)) { SaveWorkspace(); RefreshAll(); return; }

            // If a file of that name had a history, keep it: the new content becomes its
            // latest version instead of the history being wiped.
            try { RuleStore.MigrateLegacySidecar(d.FileName, _historyDir); } catch { }
            string sidecar = RuleStore.HistoryPath(d.FileName, _historyDir);
            Store doc;
            string movedTo;
            try { doc = RuleStore.LoadOrRecover(sidecar, out movedTo); }
            catch { doc = new Store(); doc.Current = new RuleSet(); }

            RuleSet rs = new RuleSet();
            doc.Current = rs;
            doc.SourcePath = d.FileName;
            try { WriteSource(doc, PacGenerator.Generate(rs)); }
            catch (Exception ex)
            {
                _fileState.Remove(doc);
                MessageBox.Show("Could not create file:\n" + ex.Message,
                    "New file", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            RuleStore.Commit(doc, rs, Environment.UserName, "New file created");
            try { RuleStore.SaveMerged(sidecar, doc); } catch { }

            _docs.Add(doc);
            _active = _docs.Count - 1;
            SaveWorkspace();
            RefreshAll();
        }

        private void ExportPac(object sender, EventArgs e)
        {
            if (!RequireDoc()) return;
            SaveFileDialog d = new SaveFileDialog();
            d.Filter = "PAC file (*.pac)|*.pac|WPAD file (*.dat)|*.dat|All files (*.*)|*.*";
            d.FileName = !string.IsNullOrEmpty(SourcePath) ? Path.GetFileName(SourcePath) : "proxy.pac";

            // An exported file is as deployable as a saved one, so it passes the same gate.
            string pac;
            Report rep = Gate.Check(Current, Allowed(), out pac);
            if (HasBlockingIssues(rep))
            {
                MessageBox.Show(
                    "Export cancelled: the file has problems that must be fixed.\n\n" +
                    BlockingSummary(rep),
                    "Export blocked",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (d.ShowDialog() != DialogResult.OK) return;
            try
            {
                TextFile.Write(d.FileName, pac, StateOf(Doc).Encoding);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not write file:\n" + ex.Message,
                    "Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            MessageBox.Show("Saved: " + d.FileName, "Export",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ---- save back to the source file + history ----

        private void SaveToFile(object sender, EventArgs e)
        {
            if (!RequireDoc()) return;

            // Refuse to write a file that still has problems — fix them first. The text that
            // passed the gate is exactly what gets written below.
            string pac;
            Report rep = Gate.Check(Current, Allowed(), out pac);
            if (HasBlockingIssues(rep))
            {
                MessageBox.Show(
                    "Save cancelled: the file has problems that must be fixed.\n\n" +
                    BlockingSummary(rep) +
                    "\nFix the errors and warnings (check panel below), then save again.",
                    "Save blocked",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (!ConfirmOverwriteIfChanged(Doc)) return;

            string note = MainForm.Prompt("Save",
                "Version note (for history):", "");
            if (note == null) return;

            // Write the .dat first (atomically): only a file that really reached the disk
            // becomes a version in the history.
            try
            {
                WriteSource(Doc, pac);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not write the file (it is unchanged):\n" + ex.Message,
                    "Save", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            RuleStore.Commit(Doc, Current, Environment.UserName, note);
            string historyNote = "";
            try { RuleStore.SaveMerged(HistoryFileOf(Doc), Doc); }
            catch (Exception ex)
            {
                historyNote = "\n\nWARNING: the history could not be written: " + ex.Message;
            }
            SaveWorkspace();
            RebuildFileSelector();
            SetStatus();
            MessageBox.Show("Changes written to file:\n" + SourcePath +
                "\n\nHistory of this file: " + HistoryFileOf(Doc) +
                historyNote,
                "Save", MessageBoxButtons.OK,
                historyNote.Length > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        // ---- rule CRUD ----

        private void AddRule(object sender, EventArgs e)
        {
            if (!RequireDoc()) return;
            using (RuleEditForm f = new RuleEditForm(null, ProxyChoices()))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                Rule r = f.Built;

                // Duplicate / overlap guard: warn if the new rule is already covered by
                // (or would shadow) an existing one, e.g. adding "test.example.com" when ".example.com" exists.
                List<Overlap> overlaps = Shadowing.CheckCandidate(Current, r.Condition);
                if (overlaps.Count > 0)
                {
                    List<string> lines = new List<string>();
                    for (int k = 0; k < overlaps.Count; k++) lines.Add(DescribeOverlap(overlaps[k]));
                    string msg = "This rule seems to overlap existing ones:\n\n - " +
                        string.Join("\n - ", lines.ToArray()) +
                        "\n\nAdd anyway?";
                    if (MessageBox.Show(msg, "Duplicate check",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                }

                r.Comment = f.CommentText;
                r.Enabled = f.RuleEnabled;
                r.Order = Current.Rules.Count;
                r.CreatedAt = Iso.Now();
                r.UpdatedAt = r.CreatedAt;
                Current.Rules.Add(r);
                AfterMutation(r.Order);
            }
        }

        private void EditRule()
        {
            if (!RequireDoc()) return;
            int i = SelectedRuleIndex();
            if (i < 0)
            {
                MessageBox.Show("Select a rule in the table.",
                    "Edit");
                return;
            }
            Rule cur = Current.Rules[i];
            using (RuleEditForm f = new RuleEditForm(cur, ProxyChoices()))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                // keep identity/order/created; replace meaning.
                cur.Condition = f.Built.Condition;
                cur.Action = f.Built.Action;
                cur.Comment = f.CommentText;
                cur.Enabled = f.RuleEnabled;
                cur.UpdatedAt = Iso.Now();
                AfterMutation();
            }
        }

        private void EditRule(object sender, EventArgs e) { EditRule(); }

        // The new rule is appended last, so "covered by" means it would never fire, while
        // "broader than" is harmless: the existing narrower rule still fires first.
        private static string DescribeOverlap(Overlap o)
        {
            switch (o.Kind)
            {
                case OverlapKind.SameAs:
                    return "same as rule " + o.Order + ": " + o.Condition +
                        " — the new rule would never fire";
                case OverlapKind.CoveredBy:
                    return "already covered by rule " + o.Order + ": " + o.Condition +
                        " — the new rule would never fire";
                default:
                    return "broader than rule " + o.Order + " (" + o.Condition + ")" +
                        " — that rule still fires first for its traffic";
            }
        }

        // Edit the default (fall-through) action — the final return in FindProxyForURL.
        // Reached by double-clicking the "(default)" row in the grid.
        private void EditDefault()
        {
            if (!RequireDoc()) return;
            string cur = ActionText.Format(Current.DefaultAction);
            string txt = MainForm.Prompt(
                "Default action",
                "What to return when no rule matches (e.g. DIRECT or PROXY host:3128; DIRECT):",
                cur);
            if (txt == null) return;
            List<ProxyEntry> parsed = ActionText.Parse(txt);
            if (parsed.Count == 0) parsed = ActionText.Parse("DIRECT");
            Current.DefaultAction = parsed;
            AfterMutation();
        }

        private void GridDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex >= 0) EditSelected();   // not a double-click on a column header
        }

        private void EditSelected()
        {
            int row = SelectedRowIndex();
            if (Doc == null || row < 0) return;
            if (IsDefaultRow(row)) EditDefault();
            else EditRule();
        }

        private void DeleteRule(object sender, EventArgs e)
        {
            if (!RequireDoc()) return;
            int i = SelectedRuleIndex();
            if (i < 0) return;
            if (MessageBox.Show("Delete rule " + i + "?",
                "Delete",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Current.RemoveRuleAt(i);   // renumbers and keeps preserved code in place
            // The rule that took its place, or the new last one — not the "(default)" row.
            AfterMutation(Math.Max(0, Math.Min(i, Current.Rules.Count - 1)), false);
        }

        // The visible rule closest to a row, or -1.
        private int NearestShownRule(int row)
        {
            int rules = Current.Rules.Count;
            for (int d = 0; d < rules; d++)
            {
                if (row + d < rules && _grid.Rows[row + d].Visible) return row + d;
                if (row - d >= 0 && row - d < rules && _grid.Rows[row - d].Visible) return row - d;
            }
            return -1;
        }

        private void ToggleEnabled(object sender, EventArgs e)
        {
            if (!RequireDoc()) return;
            int i = SelectedRuleIndex();
            if (i < 0) return;
            Current.Rules[i].Enabled = !Current.Rules[i].Enabled;
            Current.Rules[i].UpdatedAt = Iso.Now();
            AfterMutation();
        }

        // Put the selection on a row and make sure it is visible.
        private void SelectRow(int index)
        {
            if (index < 0 || index >= _grid.Rows.Count) return;
            _grid.Rows[index].Visible = true;   // a rule just added or edited may not match the search
            _grid.CurrentCell = _grid.Rows[index].Cells[0];   // scrolls it into view
            _grid.ClearSelection();
            _grid.Rows[index].Selected = true;
        }

        private void AfterMutation() { AfterMutation(SelectedRowIndex()); }

        // After any edit: mark the file as changed, refresh UI + re-run checks.
        // (Persisting is an explicit "Save".) Refilling the grid resets its selection to
        // the first row, so select `row` again: the next On/off or Delete must not hit rule 0.
        private void AfterMutation(int row) { AfterMutation(row, true); }

        // reveal: show the row even if it does not match the search (it was just added or edited).
        // After a delete it is another rule, and a hidden one must not become the next target.
        private void AfterMutation(int row, bool reveal)
        {
            if (Doc != null) StateOf(Doc).Dirty = true;
            int top = _grid.FirstDisplayedScrollingRowIndex;
            RebuildFileSelector();
            RefreshGrid();
            if (top >= 0 && top < _grid.Rows.Count && _grid.Rows[top].Visible) _grid.FirstDisplayedScrollingRowIndex = top;
            if (!reveal)
            {
                row = NearestShownRule(row);
                if (row < 0) _grid.ClearSelection();
            }
            SelectRow(row);
            SetStatus();
            RunChecks(null, null);
        }

        // What the rule editor offers for the action: DIRECT, the allowed proxies, and those the
        // file uses already, unless a list of allowed ones leaves them out.
        private List<string> ProxyChoices()
        {
            AllowedLists allowed = Allowed();
            List<string> list = new List<string>();
            list.Add("DIRECT");
            foreach (string p in allowed.Proxies)
            {
                ProxyEntry e = ActionText.Parse("PROXY " + p)[0];
                if (e.Port > 0) list.Add(ActionText.FormatEntry(e));   // an entry for any port is no address
            }
            List<ProxyEntry> used = new List<ProxyEntry>(Current.DefaultAction);
            foreach (Rule r in Current.Rules) used.AddRange(r.Action);
            HashSet<string> have = new HashSet<string>(list);
            foreach (ProxyEntry e in used)
            {
                string text = ActionText.FormatEntry(e);
                if (e.Kind != ProxyKind.Direct && e.Port > 0 && (allowed.Proxies.Count == 0 || allowed.AllowsProxy(e)) && have.Add(text))
                    list.Add(text);
            }
            return list;
        }

        // Build a Rule from condition + action text by reusing the real parser.
        internal static Rule BuildRule(string cond, string act, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(cond)) { error = "empty condition"; return null; }
            string a = act != null ? act : "DIRECT";
            string wrapped =
                "function FindProxyForURL(url, host) {\n" +
                "  if (" + cond + ") return \"" + a.Replace("\"", "\\\"") + "\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            PacImportResult res = PacImporter.Import(wrapped);
            if (!res.Ok) { error = "syntax (line " + res.SyntaxErrorLine + ")"; return null; }
            if (res.RuleSet.Rules.Count == 0) { error = "condition not recognized"; return null; }
            // Text such as "a) return ...; if (b" would be more than one condition.
            if (res.RuleSet.Rules.Count != 1 || res.RuleSet.Unparsed.Count > 0) { error = "it must be one condition"; return null; }
            return res.RuleSet.Rules[0];
        }

        // ---- validation panel ----

        // Read each time, so that a change by another admin counts at once.
        private static AllowedLists Allowed()
        {
            return AllowedLists.Load(AllowedLists.DefaultPath());
        }

        // The combined diagnostics for the current rule set (safety + structure + shadowing),
        // from the same write gate that save / export / restore go through.
        private Report BuildReport()
        {
            string pac;
            return Gate.Check(Current, Allowed(), out pac);
        }

        // A file is "clean enough" to save / simulate only if it has no Warning, Error or
        // Critical findings. (Info — e.g. valid narrow-before-broad exceptions — is allowed.)
        private static bool HasBlockingIssues(Report rep)
        {
            return Gate.IsBlocking(rep);
        }

        private static string BlockingSummary(Report rep)
        {
            // A message box cannot scroll: hundreds of lines would push its buttons off the screen.
            const int most = 15;
            int count = 0;
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < rep.Findings.Count; i++)
            {
                Finding f = rep.Findings[i];
                if (f.Severity == Severity.Info) continue;
                if (++count > most) continue;
                string loc = f.Place;
                sb.AppendLine(" - [" + f.Severity.ToString().ToUpperInvariant() + "] " +
                    (loc.Length > 0 ? loc + " — " : "") + f.Message);
            }
            if (count > most) sb.AppendLine(" ... and " + (count - most) + " more: press Check to see all.");
            return sb.ToString();
        }

        private void RunChecks(object sender, EventArgs e)
        {
            Report rep = BuildReport();
            List<string> lines = new List<string>();

            if (rep.Findings.Count == 0)
            {
                lines.Add("No problems found. OK.");
            }
            else
            {
                lines.Add(Totals(rep) + ". Double-click a line to go to its rule.");
                for (int i = 0; i < rep.Findings.Count; i++)
                {
                    Finding f = rep.Findings[i];
                    string loc = f.Place;
                    lines.Add("[" + f.Severity.ToString().ToUpperInvariant() + "] " +
                        (loc.Length > 0 ? loc + " — " : "") + f.Message);
                }
            }

            // An owner-drawn list cannot measure its items, so size the horizontal scroll here.
            int widest = 0;
            for (int i = 0; i < lines.Count; i++)
                widest = Math.Max(widest, TextRenderer.MeasureText(lines[i], _findings.Font).Width);

            // Fixing problems one by one re-runs the check each time: stay where the list was.
            int top = Doc == _shownFor ? _findings.TopIndex : 0;
            _shown = rep.Findings;
            _shownFor = Doc;
            _findings.BeginUpdate();
            _findings.Items.Clear();
            _findings.Items.AddRange(lines.ToArray());
            _findings.HorizontalExtent = widest + 8;
            _findings.TopIndex = Math.Max(0, Math.Min(top, lines.Count - 1));
            _findings.EndUpdate();
            MarkRows(rep);
        }

        // "2 errors, 1 warning": only what there is.
        private static string Totals(Report rep)
        {
            List<string> parts = new List<string>();
            int critical = rep.Count(Severity.Critical), errors = rep.Count(Severity.Error),
                warnings = rep.Count(Severity.Warning), info = rep.Count(Severity.Info);
            if (critical > 0) parts.Add(critical + " critical");
            if (errors > 0) parts.Add(errors + (errors == 1 ? " error" : " errors"));
            if (warnings > 0) parts.Add(warnings + (warnings == 1 ? " warning" : " warnings"));
            if (info > 0) parts.Add(info + (info == 1 ? " note" : " notes"));
            return string.Join(", ", parts.ToArray());
        }

        // The table row a finding is about, or -1 (the code between the rules has no row).
        private int RowOf(Finding f)
        {
            if (f.Order == Finding.DefaultAction) return Current.Rules.Count;
            if (f.Order < 0) return -1;
            for (int i = 0; i < Current.Rules.Count; i++) if (Current.Rules[i].Order == f.Order) return i;
            return -1;
        }

        // Errors and warnings are also marked on their rules, with the messages in the tooltip.
        private void MarkRows(Report rep)
        {
            const int most = 10;   // messages in one tooltip
            Dictionary<int, int> rowOf = new Dictionary<int, int>();
            for (int i = 0; i < Current.Rules.Count; i++) rowOf[Current.Rules[i].Order] = i;
            rowOf[Finding.DefaultAction] = Current.Rules.Count;

            Dictionary<int, List<Finding>> byRow = new Dictionary<int, List<Finding>>();
            foreach (Finding f in rep.Findings)
            {
                int row;
                if (f.Severity == Severity.Info || !rowOf.TryGetValue(f.Order, out row)) continue;
                List<Finding> list;
                if (!byRow.TryGetValue(row, out list)) byRow[row] = list = new List<Finding>();
                list.Add(f);
            }

            Palette p = Theme.P;
            for (int i = 0; i < _grid.Rows.Count; i++)
            {
                DataGridViewCell cell = _grid.Rows[i].Cells["problem"];
                List<Finding> list;
                if (!byRow.TryGetValue(i, out list))
                {
                    if (cell.Value.ToString().Length > 0) { cell.Value = ""; cell.ToolTipText = ""; }
                    continue;
                }
                bool error = false;
                List<string> text = new List<string>();
                foreach (Finding f in list)
                {
                    error |= f.Severity != Severity.Warning;
                    if (text.Count < most) text.Add(f.Message);
                }
                if (list.Count > most) text.Add("... and " + (list.Count - most) + " more");
                cell.Value = error ? "✖" : "▲";   // the shape tells them apart without color, too
                cell.Style.ForeColor = SystemInformation.HighContrast ? Color.Empty : error ? p.Error : p.Warning;
                cell.ToolTipText = string.Join("\n", text.ToArray());
            }
        }

        private void GoToFinding()
        {
            int i = _findings.SelectedIndex - 1;   // the first line is the summary
            if (Doc == null || i < 0 || i >= _shown.Count) return;
            int row = RowOf(_shown[i]);
            if (row < 0)
            {
                _status.Text = "This problem is not in a rule of the table: it is in the code around the rules, or concerns the whole file.";
                return;
            }
            if (!_grid.Rows[row].Visible) _search.Text = "";
            SelectRow(row);
            SetStatus();
            _grid.Focus();
        }

        // ---- DNS resolve: is each rule's domain still live? ----

        private void DnsResolveAll(object sender, EventArgs e)
        {
            if (!RequireDoc()) return;
            List<string> names = DnsCheck.NamesFrom(Current);
            if (names.Count == 0)
            {
                MessageBox.Show("No domains (dnsDomainIs / localHostOrDomainIs) in the rules to check.",
                    "DNS check", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (_dnsRunning) return;
            _dnsRunning = true;
            UseWaitCursor = true;
            _status.Text = "DNS check: " + names.Count + " domains…";

            // Off the UI thread and a few names at a time: each lookup may take up to the
            // timeout, and a long list must not freeze the window ("Not responding").
            System.Threading.Thread worker = new System.Threading.Thread(delegate()
            {
                DnsCheck.ClearCache();
                DnsResult[] results = new DnsResult[names.Count];
                System.Threading.Tasks.ParallelOptions opts = new System.Threading.Tasks.ParallelOptions();
                opts.MaxDegreeOfParallelism = 8;
                System.Threading.Tasks.Parallel.For(0, names.Count, opts,
                    delegate(int i) { results[i] = DnsCheck.Resolve(names[i], 2000); });
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _dnsRunning = false;
                        UseWaitCursor = false;
                        SetStatus();
                        ShowDnsResults(results);
                    });
                }
                catch (InvalidOperationException) { }   // window already closed
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private bool _dnsRunning;

        private void ShowDnsResults(DnsResult[] results)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            int ok = 0, bad = 0;
            for (int i = 0; i < results.Length; i++)
            {
                DnsResult r = results[i];
                if (r.Ok)
                {
                    ok++;
                    sb.AppendLine("OK    " + r.Name + "  ->  " + string.Join(", ", r.Addresses.ToArray()));
                }
                else
                {
                    bad++;
                    string why = r.TimedOut ? "no answer (timeout)"
                        : r.NoRecords ? "no records"
                        : r.Error;
                    sb.AppendLine("FAIL  " + r.Name + "  —  " + why +
                        "   (rule may be stale)");
                }
            }
            string head = "Domains checked: " + results.Length +
                "   |   resolves: " + ok +
                "   |   fails: " + bad + "\r\n\r\n";
            ShowText("DNS check", head + sb.ToString());
        }

        // A simple read-only scrollable text dialog for longer reports.
        private void ShowText(string title, string text)
        {
            Form f = new Form();
            f.Text = title; f.ClientSize = new Size(664, 441);
            f.StartPosition = FormStartPosition.CenterParent;
            TextBox t = new TextBox();
            t.Multiline = true; t.ReadOnly = true; t.ScrollBars = ScrollBars.Both; t.WordWrap = false;
            t.Dock = DockStyle.Fill;
            t.Font = new Font(FontFamily.GenericMonospace, 9f);
            t.Text = text;
            f.Controls.Add(t);
            Panel bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.Height = 42;
            Button close = new Button(); close.Text = "Close"; close.DialogResult = DialogResult.OK;
            close.SetBounds(580, 7, 84, 28); bottom.Controls.Add(close);
            f.Controls.Add(bottom);
            f.AcceptButton = close;
            Dpi.Scale(f);
            Theme.Apply(f);
            f.ShowDialog(this);
            f.Dispose();
        }

        // ---- simulator ----

        private void OpenSimulate(object sender, EventArgs e)
        {
            if (!RequireDoc()) return;

            // A file with problems must not be simulated — the result would be misleading.
            // What is not on the allowed lists can still be simulated correctly.
            string pac;
            Report rep = Gate.Check(Current, out pac);
            if (HasBlockingIssues(rep))
            {
                MessageBox.Show(
                    "Simulation unavailable: the file has problems.\n\n" +
                    BlockingSummary(rep) +
                    "\nFix them, then run the simulator again.",
                    "Simulator blocked",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            using (SimulateForm f = new SimulateForm(Current))
            {
                f.ShowDialog(this);
                if (f.GoTo < 0 || f.GoTo >= _grid.Rows.Count) return;
                if (!_grid.Rows[f.GoTo].Visible) _search.Text = "";
                SelectRow(f.GoTo);
                SetStatus();
                _grid.Focus();
            }
        }

        // ---- history / rollback (per active file) ----

        private void OpenHistory(object sender, EventArgs e)
        {
            if (!RequireDoc()) return;
            if (Doc.Versions.Count == 0)
            {
                MessageBox.Show("History is empty. Save the file first.",
                    "History", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (HistoryForm h = new HistoryForm(Doc))
            {
                if (h.ShowDialog(this) == DialogResult.OK && h.SelectedVersionId != null)
                {
                    if (!PrepareRestore(h.SelectedVersionId)) return;
                    RuleStore.Rollback(Doc, h.SelectedVersionId, Environment.UserName);
                    AfterMutation();   // restored in the editor; not yet on disk

                    // The history lives in an editable JSON sidecar, so a restored version gets
                    // the same gate as a normal save before it may overwrite the live file.
                    string pac;
                    Report rep = Gate.Check(Current, Allowed(), out pac);
                    if (HasBlockingIssues(rep))
                    {
                        MessageBox.Show(
                            "The version was restored in the editor, but the file was NOT rewritten: it has problems.\n\n" +
                            BlockingSummary(rep) +
                            "\nFix them (check panel below) and press “Save to file”.",
                            "Restore", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    // Reflect the restored variant in the actual source file + sidecar too.
                    if (!string.IsNullOrEmpty(SourcePath))
                    {
                        if (!ConfirmOverwriteIfChanged(Doc)) return;   // stays restored in the editor only
                        try
                        {
                            WriteSource(Doc, pac);
                            RuleStore.SaveMerged(HistoryFileOf(Doc), Doc);
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show("Restored in the app, but the file could not be rewritten:\n" + ex.Message,
                                "Restore", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        RebuildFileSelector();
                    }
                    MessageBox.Show("Version restored.",
                        "History", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        // Before a restore replaces the rules and the file: show what would change, ask, and
        // put unsaved edits into the history so they are not lost. False = do not restore.
        private bool PrepareRestore(string versionId)
        {
            VersionEntry version = Doc.Versions.Find(delegate(VersionEntry v) { return v.Id == versionId; });
            if (version == null || version.Snapshot == null)
            {
                MessageBox.Show(this, "The history has no rules for this version.",
                    "Restore", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            bool dirty = StateOf(Doc).Dirty;
            using (RestoreForm f = new RestoreForm(version, SourcePath, dirty,
                LineDiff.Compare(ComparableText(Current), ComparableText(version.Snapshot))))
                if (f.ShowDialog(this) != DialogResult.OK) return false;
            if (!dirty) return true;

            RuleStore.Commit(Doc, Current, Environment.UserName,
                "Unsaved edits before a restore");
            try { RuleStore.SaveMerged(HistoryFileOf(Doc), Doc); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Restore cancelled: your unsaved edits could not be saved to the history.\n" + ex.Message,
                    "Restore", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            return true;
        }

        // The PAC text without its "Generated: <time>" line, which always differs.
        private static string ComparableText(RuleSet rs)
        {
            string[] lines = PacGenerator.Generate(rs).Split('\n');
            return string.Join("\n", Array.FindAll(lines,
                delegate(string s) { return !s.StartsWith("// Generated: ", StringComparison.Ordinal); }));
        }

        // ---- a tiny modal text prompt (WinForms has none built in) ----

        internal static string Prompt(string title, string label, string initial)
        {
            Form f = new Form();
            f.Text = title; f.ClientSize = new Size(514, 141);
            f.StartPosition = FormStartPosition.CenterParent;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MinimizeBox = false; f.MaximizeBox = false;

            Label l = new Label(); l.Text = label; l.SetBounds(12, 12, 480, 36);
            TextBox t = new TextBox(); t.Text = initial; t.SetBounds(12, 52, 480, 24);
            Button ok = new Button(); ok.Text = "OK"; ok.DialogResult = DialogResult.OK;
            ok.SetBounds(316, 90, 80, 28);
            Button cancel = new Button(); cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(412, 90, 80, 28);

            f.Controls.Add(l); f.Controls.Add(t); f.Controls.Add(ok); f.Controls.Add(cancel);
            f.AcceptButton = ok; f.CancelButton = cancel;
            Dpi.Scale(f);
            Theme.Apply(f);

            using (f)
                return f.ShowDialog() == DialogResult.OK ? t.Text : null;
        }
    }
}
