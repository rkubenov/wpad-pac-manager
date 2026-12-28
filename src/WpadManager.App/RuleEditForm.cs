using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using WpadManager.Core.Generator;
using WpadManager.Core.Model;

namespace WpadManager.App
{
    // Add / edit a rule. The condition is a list of addresses of which any may match; one that
    // is not such a list (AND, a negation) is edited as text, and any other can be, too.
    internal sealed class RuleEditForm : Form
    {
        private List<ConditionTerm> _terms;
        private readonly List<ProxyEntry> _action;
        private bool _asText;
        private bool _rejected;   // the last edit of a line was not accepted

        private readonly Label _title, _count, _error, _actionError;
        private readonly Button _mode, _remove, _add;
        private readonly TextBox _find, _text, _comment;
        private readonly DataGridView _list, _hops;
        private readonly ComboBox _type, _proxy;
        private readonly ValuesBox _value;
        private readonly CheckBox _enabled;

        // The condition and action when the dialog closes with OK.
        public Rule Built;

        public string CommentText
        {
            get
            {
                string s = _comment.Text.Replace("\r\n", "\n").Trim();
                return s.Length > 0 ? s : null;
            }
        }

        public bool RuleEnabled { get { return _enabled.Checked; } }

        // existing: null for a new rule. proxies: what to offer for the action.
        public RuleEditForm(Rule existing, List<string> proxies)
        {
            Text = existing == null ? "New rule" : "Edit rule " + existing.Order;
            ClientSize = new Size(640, 610);
            MinimumSize = new Size(560, 560);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false; ShowIcon = false;

            AnchorStyles top = AnchorStyles.Top | AnchorStyles.Left, bottom = AnchorStyles.Bottom | AnchorStyles.Left;
            AnchorStyles right = AnchorStyles.Right;

            _title = Caption("When any of these matches", 12, 14, 400, top);
            _mode = Push("Edit as text", 518, 9, 110, AnchorStyles.Top | right, delegate { SwitchMode(); });

            _find = new TextBox();
            _find.AccessibleName = "Find in list";
            Ui.Hint(_find, "Find in list");
            _find.TextChanged += delegate { ShowTerms(null); };
            Put(_find, 12, 42, 300, 23, top | right);
            _count = Note("", 320, 45, 190, AnchorStyles.Top | right);
            _remove = Push("Remove", 518, 40, 110, AnchorStyles.Top | right, delegate { RemoveTerms(); });

            _list = Ui.Table();
            _list.ReadOnly = false;
            _list.EditMode = DataGridViewEditMode.EditOnF2;
            Ui.Column(_list, "type", "Type", 120);
            Ui.Column(_list, "value", "Value (double-click to change)", 0);
            _list.Columns["type"].ReadOnly = true;
            _list.CellDoubleClick += delegate(object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                _list.CurrentCell = _list.Rows[e.RowIndex].Cells["value"];
                _list.BeginEdit(true);
            };
            _list.CellBeginEdit += BeginTermEdit;
            _list.CellEndEdit += EndTermEdit;
            _list.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Delete) return;
                RemoveTerms();
                e.Handled = true;
            };
            Put(_list, 12, 72, 616, 186, AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | right);

            _type = new ComboBox();
            _type.DropDownStyle = ComboBoxStyle.DropDownList;
            _type.AccessibleName = "Type";
            for (int i = 0; i < (int)TermType.Other; i++) _type.Items.Add(ConditionList.TypeNames[i]);
            _type.SelectedIndexChanged += delegate { TypeChosen(); };
            Put(_type, 12, 266, 120, 24, bottom);
            _value = new ValuesBox();
            _value.AccessibleName = "New values";
            _value.HandleCreated += delegate { Ui.SetHint(_value, _hint); };
            Put(_value, 140, 266, 370, 24, bottom | right);
            _add = Push("Add", 518, 265, 110, AnchorStyles.Bottom | right, delegate { AddTerms(); });

            _text = new TextBox();
            _text.Multiline = true;
            _text.MaxLength = 0;
            _text.AcceptsReturn = true;
            _text.WordWrap = false;
            _text.ScrollBars = ScrollBars.Both;
            _text.Font = new Font(FontFamily.GenericMonospace, 9f);
            _text.AccessibleName = "Condition as text";
            _text.Visible = false;
            Put(_text, 12, 42, 616, 248, AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | right);

            _error = Note("", 12, 294, 616, bottom | right);
            _error.ForeColor = Theme.P.Error;

            Caption("Send through, the next one only if the one before does not answer", 12, 322, 616, bottom);
            _hops = Ui.Table();
            _hops.MultiSelect = false;
            _hops.ColumnHeadersVisible = false;
            Ui.Column(_hops, "order", "", 60);
            Ui.Column(_hops, "address", "", 0);
            _hops.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Delete) return;
                RemoveHop();
                e.Handled = true;
            };
            Put(_hops, 12, 344, 498, 84, bottom | right);
            Push("Move up", 518, 343, 110, AnchorStyles.Bottom | right, delegate { MoveHop(-1); });
            Push("Move down", 518, 372, 110, AnchorStyles.Bottom | right, delegate { MoveHop(1); });
            Push("Remove", 518, 401, 110, AnchorStyles.Bottom | right, delegate { RemoveHop(); });
            _proxy = new ComboBox();
            _proxy.AccessibleName = "New proxy";
            Ui.Hint(_proxy, "Choose a proxy or type host:port");
            _proxy.Items.AddRange(proxies.ToArray());
            Put(_proxy, 12, 436, 498, 24, bottom | right);
            Push("Add", 518, 435, 110, AnchorStyles.Bottom | right, delegate { AddHops(); });
            _actionError = Note("", 12, 464, 616, bottom | right);
            _actionError.ForeColor = Theme.P.Error;

            Caption("Comment", 12, 488, 100, bottom);
            // Several lines: an imported rule can carry several comment lines, and editing the
            // rule must not glue them together.
            _comment = new TextBox();
            _comment.Multiline = true;
            _comment.AcceptsReturn = true;
            _comment.ScrollBars = ScrollBars.Vertical;
            _comment.AccessibleName = "Comment";
            if (existing != null && existing.Comment != null)
                _comment.Text = existing.Comment.Replace("\r\n", "\n").Replace("\n", "\r\n");
            Put(_comment, 12, 508, 616, 48, bottom | right);

            _enabled = new CheckBox();
            _enabled.Text = "Rule is on";
            _enabled.Checked = existing == null || existing.Enabled;
            Put(_enabled, 12, 571, 200, 22, bottom);

            AcceptButton = Push("OK", 424, 568, 98, AnchorStyles.Bottom | right, delegate { Finish(); });
            Button cancel = Push("Cancel", 530, 568, 98, AnchorStyles.Bottom | right, delegate { });
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;

            // A new rule starts without one: DIRECT as a default would win over the proxy added next.
            _action = existing != null ? ActionText.Parse(ActionText.Format(existing.Action)) : new List<ProxyEntry>();
            Condition condition = existing != null ? existing.Condition : null;
            _terms = ConditionList.Read(condition);
            if (_terms == null)
            {
                _terms = new List<ConditionTerm>();
                _text.Text = PacGenerator.GenConditionPretty(condition);
                _asText = true;
            }
            _type.SelectedIndex = 0;

            Dpi.Scale(this);
            Theme.Apply(this);
            ShowMode();
            ShowTerms(null);
            ShowHops(0);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_asText) { _text.Select(0, 0); _text.Focus(); }
            else _value.Focus();
        }

        // Enter in a field adds what is in it; it closes the dialog only from the other places.
        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (keyData == Keys.Enter)
            {
                if (ActiveControl == _value) { AddTerms(); return true; }
                if (ActiveControl == _proxy) { AddHops(); return true; }
                if (ActiveControl == _find) return true;
            }
            if (keyData == Keys.Escape && ActiveControl == _find && _find.TextLength > 0) { _find.Clear(); return true; }
            return base.ProcessDialogKey(keyData);
        }

        // ---- layout ----

        private void Put(Control c, int x, int y, int w, int h, AnchorStyles anchor)
        {
            c.SetBounds(x, y, w, h);
            c.Anchor = anchor;
            Controls.Add(c);
        }

        private Label Note(string text, int x, int y, int w, AnchorStyles anchor)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoEllipsis = true;
            l.UseMnemonic = false;
            Put(l, x, y, w, 18, anchor);
            return l;
        }

        private Label Caption(string text, int x, int y, int w, AnchorStyles anchor)
        {
            Label l = Note(text, x, y, w, anchor);
            l.Font = new Font(l.Font, FontStyle.Bold);
            return l;
        }

        private Button Push(string text, int x, int y, int w, AnchorStyles anchor, EventHandler click)
        {
            Button b = new Button();
            b.Text = text;
            b.Click += click;
            Put(b, x, y, w, 26, anchor);
            return b;
        }

        // ---- condition ----

        private void ShowMode()
        {
            _title.Text = _asText ? "When this condition is true" : "When any of these matches";
            _mode.Text = _asText ? "Edit as list" : "Edit as text";
            foreach (Control c in new Control[] { _find, _count, _remove, _list, _type, _value, _add }) c.Visible = !_asText;
            _text.Visible = _asText;
        }

        private void SwitchMode()
        {
            Say("");
            if (_asText)
            {
                List<ConditionTerm> terms = new List<ConditionTerm>();
                if (_text.Text.Trim().Length > 0)
                {
                    string error;
                    Rule r = MainForm.BuildRule(_text.Text.Trim(), "DIRECT", out error);
                    if (r == null) { Say("The text has a mistake: " + error + "."); return; }
                    terms = ConditionList.Read(r.Condition);
                    if (terms == null) { Say("This condition is not a list of parts joined with ||, so it stays as text."); return; }
                }
                _terms = terms;
                _asText = false;
                ShowMode();
                _find.Clear();
                ShowTerms(null);
                _value.Focus();
                return;
            }
            if (_value.Text.Trim().Length > 0 && !AddTerms()) return;
            _text.Text = TermsText();
            _asText = true;
            ShowMode();
            _text.Select(0, 0);
            _text.Focus();
        }

        private string TermsText()
        {
            return _terms.Count == 0 ? "" : PacGenerator.GenConditionPretty(ConditionList.Write(_terms));
        }

        private void Say(string error)
        {
            _error.Text = error;
            _rejected = false;
        }

        private void TypeChosen()
        {
            TermType t = (TermType)_type.SelectedIndex;
            _value.Enabled = t != TermType.PlainName;
            if (t == TermType.PlainName) _value.Clear();
            string example =
                t == TermType.Domain ? ".example.com" :
                t == TermType.HostPattern ? "*.example.com" :
                t == TermType.UrlPattern ? "http://www.example.com/*" :
                t == TermType.PlainName ? "" : "10.0.0.0/24";
            _hint = example.Length > 0 ? "One or many, such as " + example : "";
            if (_value.IsHandleCreated) Ui.SetHint(_value, _hint);
            Say("");
        }

        private string _hint = "";

        // Fill the list with the lines that match the search and select one of them.
        private void ShowTerms(ConditionTerm select)
        {
            if (_list.IsCurrentCellInEditMode) _list.CancelEdit();
            string find = _find.Text.Trim();
            List<DataGridViewRow> rows = new List<DataGridViewRow>();
            int at = -1;
            foreach (ConditionTerm t in _terms)
            {
                string type = ConditionList.TypeNames[(int)t.Type];
                if (find.Length > 0 && t.Value.IndexOf(find, StringComparison.OrdinalIgnoreCase) < 0 &&
                    type.IndexOf(find, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (t == select) at = rows.Count;
                DataGridViewRow row = new DataGridViewRow();
                row.CreateCells(_list, type, t.Value);
                row.Height = _list.RowTemplate.Height;
                row.Tag = t;
                rows.Add(row);
            }
            _list.Rows.Clear();
            _list.Rows.AddRange(rows.ToArray());
            if (at >= 0)
            {
                _list.ClearSelection();
                _list.CurrentCell = _list.Rows[at].Cells["value"];   // scrolls it into view
            }
            _count.Text = find.Length > 0 ? rows.Count + " of " + _terms.Count
                : _terms.Count == 1 ? "1 condition" : _terms.Count + " conditions";
        }

        // False when something in the field cannot be added; then nothing is.
        private bool AddTerms()
        {
            TermType type = (TermType)_type.SelectedIndex;
            string[] values = type == TermType.PlainName ? new string[] { "" } : ConditionList.Split(type, _value.Text);
            if (values.Length == 0) { Say("Enter a value first."); return false; }
            HashSet<string> known = new HashSet<string>(StringComparer.Ordinal);
            foreach (ConditionTerm t in _terms) known.Add(t.Key());
            List<ConditionTerm> added = new List<ConditionTerm>();
            int repeated = 0;
            foreach (string v in values)
            {
                string error;
                ConditionTerm t = ConditionList.Create(type, v, out error);
                if (t == null) { Say(error); return false; }
                if (known.Add(t.Key())) added.Add(t);
                else repeated++;
            }
            _terms.AddRange(added);
            _value.Clear();
            Say("");
            if (_find.Text.Length > 0) _find.Clear();   // what was added must be in view
            ShowTerms(added.Count > 0 ? added[added.Count - 1] : null);
            if (repeated > 0) Say(repeated == 1 ? "1 was already in the list." : repeated + " were already in the list.");
            return true;
        }

        private void RemoveTerms()
        {
            if (_list.SelectedRows.Count == 0) return;
            HashSet<ConditionTerm> gone = new HashSet<ConditionTerm>();
            int first = int.MaxValue;
            foreach (DataGridViewRow row in _list.SelectedRows)
            {
                gone.Add((ConditionTerm)row.Tag);
                first = Math.Min(first, row.Index);
            }
            ConditionTerm next = null;   // the line that takes the place of the first removed one
            for (int i = first; i < _list.Rows.Count && next == null; i++)
                if (!gone.Contains((ConditionTerm)_list.Rows[i].Tag)) next = (ConditionTerm)_list.Rows[i].Tag;
            if (next == null && first > 0) next = (ConditionTerm)_list.Rows[first - 1].Tag;
            _terms.RemoveAll(delegate(ConditionTerm t) { return gone.Contains(t); });
            Say("");
            ShowTerms(next);
        }

        private void BeginTermEdit(object sender, DataGridViewCellCancelEventArgs e)
        {
            TermType type = ((ConditionTerm)_list.Rows[e.RowIndex].Tag).Type;
            Say("");
            if (type != TermType.Other && type != TermType.PlainName) return;
            e.Cancel = true;
            if (type == TermType.Other) Say("This condition can only be changed with Edit as text.");
        }

        private void EndTermEdit(object sender, DataGridViewCellEventArgs e)
        {
            DataGridViewRow row = _list.Rows[e.RowIndex];
            ConditionTerm old = (ConditionTerm)row.Tag;
            string typed = Convert.ToString(row.Cells["value"].Value).Trim();
            if (typed == old.Value) return;
            string error;
            ConditionTerm t = ConditionList.Create(old.Type, typed, out error);
            if (t != null)
                foreach (ConditionTerm other in _terms)
                    if (other != old && other.Key() == t.Key()) { error = "Already in the list: " + typed; t = null; break; }
            if (t == null)
            {
                row.Cells["value"].Value = old.Value;
                Say(error + " (not changed)");
                _rejected = true;
                return;
            }
            _terms[_terms.IndexOf(old)] = t;
            row.Tag = t;
            row.Cells["value"].Value = t.Value;
        }

        // ---- action ----

        private void ShowHops(int select)
        {
            _hops.Rows.Clear();
            for (int i = 0; i < _action.Count; i++)
            {
                int row = _hops.Rows.Add(i == 0 ? "First" : "Then", ActionText.FormatEntry(_action[i]));
                _hops.Rows[row].Cells["address"].Style.ForeColor =
                    Ui.ActionColor(new List<ProxyEntry>(new ProxyEntry[] { _action[i] }));
            }
            if (_action.Count > 0) _hops.CurrentCell = _hops.Rows[Math.Max(0, Math.Min(select, _action.Count - 1))].Cells[1];
            _actionError.Text = "";
        }

        private int SelectedHop() { return _hops.CurrentRow != null ? _hops.CurrentRow.Index : -1; }

        private void MoveHop(int by)
        {
            int i = SelectedHop(), to = i + by;
            if (i < 0 || to < 0 || to >= _action.Count) return;
            ProxyEntry e = _action[i];
            _action[i] = _action[to];
            _action[to] = e;
            ShowHops(to);
        }

        private void RemoveHop()
        {
            int i = SelectedHop();
            if (i < 0) return;
            _action.RemoveAt(i);
            ShowHops(i);
        }

        private bool AddHops()
        {
            string error;
            List<ProxyEntry> typed = ActionText.ParseTyped(_proxy.Text, out error);
            if (typed != null)
                foreach (ProxyEntry e in typed)
                    foreach (ProxyEntry have in _action)
                        if (ActionText.FormatEntry(e) == ActionText.FormatEntry(have)) error = "Already in the list: " + ActionText.FormatEntry(e);
            if (error != null) { _actionError.Text = error; return false; }
            // Nothing after DIRECT is ever tried, so a proxy goes before it.
            int at = _action.Count;
            if (at > 0 && _action[at - 1].Kind == ProxyKind.Direct) at--;
            _action.InsertRange(at, typed);
            _proxy.SelectedIndex = -1;
            _proxy.Text = "";
            ShowHops(at + typed.Count - 1);
            return true;
        }

        // ---- OK ----

        private void Finish()
        {
            if (_list.IsCurrentCellInEditMode) _list.EndEdit();
            if (_rejected) { _rejected = false; return; }   // the click itself ended a wrong edit: show why
            // What is typed but not added yet is meant to be in the rule.
            if (!_asText && _value.Text.Trim().Length > 0 && !AddTerms()) return;
            if (_proxy.Text.Trim().Length > 0 && !AddHops()) return;
            string condition = _asText ? _text.Text.Trim() : TermsText();
            if (condition.Length == 0) { Say(_asText ? "Write a condition." : "Add at least one condition."); return; }
            if (_action.Count == 0) { _actionError.Text = "Add a proxy or DIRECT."; return; }
            string error;
            Rule r = MainForm.BuildRule(condition, ActionText.Format(_action), out error);
            if (r == null) { Say("The condition has a mistake: " + error + "."); return; }
            Built = r;
            DialogResult = DialogResult.OK;
        }
    }
}
