using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using WpadManager.Core.Generator;
using WpadManager.Core.Model;
using WpadManager.Core.Simulate;

namespace WpadManager.App
{
    // Which proxy does an address get, and why: the answer first, then every step.
    internal sealed class SimulateForm : Form
    {
        // Kept while the program runs: "Go to rule" closes the window, and one comes back.
        private static string _lastUrl = "http://", _lastIp = "";

        private readonly RuleSet _rs;
        private readonly TextBox _url, _ip;
        private readonly Label _problem, _answer, _why, _warning;
        private readonly Button _go, _copy;
        private readonly DataGridView _steps;
        private string _report = "";
        private int _decided = -1;

        // The rule to show in the main window; Rules.Count is the default action. -1 = none.
        public int GoTo = -1;

        public SimulateForm(RuleSet rs)
        {
            _rs = rs;
            Text = "Simulator";
            ClientSize = new Size(680, 540);
            MinimumSize = new Size(520, 420);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            AnchorStyles top = AnchorStyles.Top | AnchorStyles.Left, wide = top | AnchorStyles.Right;

            Note("Web address:", 12, 15, 86, 18, top);
            _url = new TextBox();
            _url.MaxLength = 0;
            _url.AccessibleName = "Web address";
            _url.Text = _lastUrl;
            Put(_url, 100, 12, 456, 23, wide);
            Button run = Push("Run", 566, 10, 102, AnchorStyles.Top | AnchorStyles.Right, delegate { RunSim(); });
            Note("Client IP:", 12, 45, 86, 18, top);
            _ip = new TextBox();
            _ip.AccessibleName = "Client IP";
            _ip.Text = _lastIp;
            Ui.Hint(_ip, "only for client subnets");
            Put(_ip, 100, 42, 180, 23, top);
            _problem = Note("", 290, 45, 378, 18, wide);
            _problem.ForeColor = Theme.P.Error;

            Panel box = new Panel();
            box.BackColor = Theme.P.Input;
            box.BorderStyle = BorderStyle.FixedSingle;
            Put(box, 12, 76, 656, 84, wide);
            _answer = Note("", 10, 8, 636, 28, wide);
            _answer.Font = new Font(Font.FontFamily, 13f, FontStyle.Bold);
            _why = Note("", 10, 38, 636, 18, wide);
            _warning = Note("", 10, 58, 636, 18, wide);
            _warning.ForeColor = Theme.P.Warning;
            foreach (Label l in new Label[] { _answer, _why, _warning }) box.Controls.Add(l);

            _go = Push("Go to rule", 130, 168, 110, top, delegate { Go(_decided); });
            _copy = Push("Copy result", 12, 168, 110, top, delegate { CopyResult(); });

            _steps = Ui.Table();
            _steps.MultiSelect = false;
            Ui.Column(_steps, "rule", "Rule", 64);
            Ui.Column(_steps, "result", "Result", 110);
            Ui.Column(_steps, "why", "Why", 0);
            _steps.CellDoubleClick += delegate(object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex >= 0) Go((int)_steps.Rows[e.RowIndex].Tag);
            };
            Put(_steps, 12, 202, 656, 290, wide | AnchorStyles.Bottom);

            Button close = Push("Close", 566, 502, 102, AnchorStyles.Bottom | AnchorStyles.Right, delegate { });
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
            AcceptButton = run;

            _url.TextChanged += delegate { Clear(); };
            _ip.TextChanged += delegate { Clear(); };
            Dpi.Scale(this);
            Theme.Apply(this);
            Clear();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _url.Focus();
            _url.Select(_url.TextLength, 0);
        }

        private void Put(Control c, int x, int y, int w, int h, AnchorStyles anchor)
        {
            c.SetBounds(x, y, w, h);
            c.Anchor = anchor;
            Controls.Add(c);
        }

        private Label Note(string text, int x, int y, int w, int h, AnchorStyles anchor)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoEllipsis = true;
            l.UseMnemonic = false;
            Put(l, x, y, w, h, anchor);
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

        // The answer belongs to what was typed when Run was pressed.
        private void Clear()
        {
            _problem.Text = "";
            _answer.Text = "";
            _why.Text = "Type an address and press Enter.";
            _warning.Text = "";
            _steps.Rows.Clear();
            _go.Visible = _copy.Visible = false;
        }

        private void Go(int rule)
        {
            if (rule < 0) return;
            GoTo = rule;
            DialogResult = DialogResult.OK;
        }

        private void CopyResult()
        {
            try { Clipboard.SetText(_report); }
            catch (ExternalException) { _problem.Text = "The clipboard is in use by another program. Try again."; }
        }

        private void RunSim()
        {
            Clear();
            string url = WebAddress.Normalize(_url.Text), host = WebAddress.HostOf(url), ip = _ip.Text.Trim();
            if (host.Length == 0) { _problem.Text = "Enter a web address first."; _url.Focus(); return; }
            if (ip.Length > 0 && !ConditionList.IsAddress(ip)) { _problem.Text = "The client IP is not valid."; _ip.Focus(); return; }
            _lastUrl = _url.Text;
            _lastIp = ip;

            SimInput input = new SimInput(url, host);
            if (ip.Length > 0) input.MyIp = ip;
            input.Now = DateTime.Now;
            SimResult r = Simulator.Run(_rs, input);

            _decided = -1;
            string by;
            if (r.Error != null)
            {
                _answer.Text = "The file fails";
                _answer.ForeColor = Theme.P.Error;
                by = r.Error;
                _warning.Text = "The browser then ignores the file and usually connects directly.";
                foreach (SimStep s in r.Trace) if (s.Failed) _decided = RuleOf(s);
            }
            else
            {
                _answer.Text = r.ActionString();
                _answer.ForeColor = Ui.ActionColor(r.Action);
                if (r.Matched != null)
                {
                    _decided = _rs.Rules.IndexOf(r.Matched);
                    by = "Rule " + r.Matched.Order + " matched";
                }
                else if (r.CodeLine > 0) by = "Returned by the code on line " + r.CodeLine;
                else
                {
                    _decided = _rs.Rules.Count;
                    by = "No rule matched: this is the default action";
                }
                if (r.HasIndeterminateBeforeMatch)
                    _warning.Text = "The real result may differ: some steps depend on " +
                        (ip.Length > 0 ? "DNS or the network." : "the client IP, DNS or the network.");
            }
            _why.Text = by + ". Host: " + host;
            ShowSteps(r);
            _report = Report(r, input, ip);
            _go.Visible = _decided >= 0;
            _copy.Visible = true;
        }

        private int RuleOf(SimStep s)
        {
            return s.Order < 0 ? -1 : _rs.Rules.FindIndex(delegate(Rule r) { return r.Order == s.Order; });
        }

        private void ShowSteps(SimResult r)
        {
            Palette p = Theme.P;
            List<DataGridViewRow> rows = new List<DataGridViewRow>();
            HashSet<int> done = new HashSet<int>();
            DataGridViewRow deciding = null;
            foreach (SimStep s in r.Trace)
            {
                int index = RuleOf(s);
                Rule rule = index >= 0 ? _rs.Rules[index] : null;
                if (index >= 0) done.Add(index);
                bool off = rule != null && !rule.Enabled;
                DataGridViewRow row = Row(index, rule != null ? rule.Order.ToString() : "code",
                    s.Failed ? "Fails" : off ? "Off" : s.Result == Tri.True ? "✓ Match" : s.Result == Tri.False ? "No match" : "Not certain",
                    Why(s, rule));
                if (s.Failed) row.Cells[1].Style.ForeColor = p.Error;
                else if (s.Result == Tri.True) row.Cells[1].Style.ForeColor = p.Ok;
                else if (s.Result == Tri.Unknown) row.Cells[1].Style.ForeColor = p.Warning;
                else if (off) row.DefaultCellStyle.ForeColor = p.TextMuted;
                if (s.Failed || s.Result == Tri.True) deciding = row;
                rows.Add(row);
            }
            for (int i = 0; i < _rs.Rules.Count; i++)
            {
                if (done.Contains(i)) continue;
                DataGridViewRow row = Row(i, _rs.Rules[i].Order.ToString(), "Not reached", "");
                row.DefaultCellStyle.ForeColor = p.TextMuted;
                rows.Add(row);
            }
            DataGridViewRow last = Row(_rs.Rules.Count, "Default", r.UsedDefault ? "✓ Used" : "Not reached", r.UsedDefault ? "no rule matched" : "");
            if (r.UsedDefault) { last.Cells[1].Style.ForeColor = p.Ok; deciding = last; }
            else last.DefaultCellStyle.ForeColor = p.TextMuted;
            rows.Add(last);

            _steps.Rows.AddRange(rows.ToArray());
            if (deciding != null) _steps.CurrentCell = deciding.Cells[0];   // scrolls it into view
        }

        private DataGridViewRow Row(int index, string rule, string result, string why)
        {
            DataGridViewRow row = new DataGridViewRow();
            row.CreateCells(_steps, rule, result, why);
            row.Height = _steps.RowTemplate.Height;
            row.Tag = index;
            return row;
        }

        // The simulator only says "matched" or "condition false": show the condition it means.
        private static string Why(SimStep s, Rule rule)
        {
            if (s.Term != null) return s.Term;
            if (rule == null || !(s.Reason == "matched" || s.Reason == "condition false")) return s.Reason;
            Condition c = rule.Condition;
            if (c.Kind == ConditionKind.Composite && c.Op == CompositeOp.Or && !c.Negate && c.Children.Count > 1)
                return s.Result == Tri.True ? "one of its " + c.Children.Count + " conditions" : "none of its " + c.Children.Count + " conditions matches";
            string text = PacGenerator.GenCondition(c);
            return text.Length > 300 ? text.Substring(0, 300) + "…" : text;
        }

        private static string Report(SimResult r, SimInput input, string ip)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("URL : " + input.Url);
            sb.AppendLine("HOST: " + input.Host);
            if (ip.Length > 0) sb.AppendLine("IP  : " + ip);
            sb.AppendLine().AppendLine("Trace (in order):");
            foreach (SimStep s in r.Trace)
                sb.AppendLine("  " + s.Label() + "  " + s.Reason + (s.Term != null ? ": " + s.Term : ""));
            sb.AppendLine();
            if (r.Error != null)
            {
                sb.AppendLine("The file fails: " + r.Error);
                sb.AppendLine("The browser then ignores the file and usually connects directly.");
                return sb.ToString();
            }
            sb.AppendLine(r.Matched != null ? "Matched rule " + r.Matched.Order
                : r.CodeLine > 0 ? "Matched code on line " + r.CodeLine : "Matched: <default>");
            sb.AppendLine("Proxy: " + r.ActionString());
            if (r.HasIndeterminateBeforeMatch)
                sb.AppendLine("Some rule or code depends on the client IP, DNS or time: the real result may differ.");
            return sb.ToString();
        }
    }
}
