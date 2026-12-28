using System;
using System.Drawing;
using System.Windows.Forms;
using WpadManager.Core.Model;
using WpadManager.Core.Simulate;
using WpadManager.Core.Storage;
using WpadManager.Core.Validate;

namespace WpadManager.App
{
    // Rule editor used for both "Add" and "Edit".
    // Top half is a friendly builder (pick a type, type a value/proxy, click "insert");
    // the resulting condition/action text stays fully editable below so url/host/domain
    // values can be added, changed or removed by hand too.
    internal class RuleEditForm : Form
    {
        private ComboBox _condType;
        private TextBox _condValue;
        private TextBox _condText;

        private ComboBox _actKind;
        private TextBox _actHostPort;
        private CheckBox _actFallback;
        private TextBox _actText;

        private TextBox _comment;
        private CheckBox _enabled;

        public string ConditionText { get { return _condText.Text.Trim(); } }
        public string ActionTextValue { get { return _actText.Text.Trim(); } }
        public string CommentText
        {
            get
            {
                string s = _comment.Text.Replace("\r\n", "\n").Trim();
                return s.Length > 0 ? s : null;
            }
        }
        public bool RuleEnabled { get { return _enabled.Checked; } }

        public RuleEditForm(Rule existing) : this(existing, "", "DIRECT") { }

        public RuleEditForm(Rule existing, string cond, string act)
        {
            Text = existing == null ? "New rule" : "Edit rule";
            ClientSize = new Size(594, 531);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false; MaximizeBox = false;

            // ----- condition builder -----
            Add(new Label(), "Condition — builder:", 12, 12, 560, 18, FontStyle.Bold);

            Add(new Label(), "Type:", 12, 40, 40, 20, FontStyle.Regular);
            _condType = new ComboBox();
            _condType.DropDownStyle = ComboBoxStyle.DropDownList;
            _condType.Items.AddRange(new object[] {
                "Domain (host)",
                "URL pattern",
                "Client subnet (CIDR)",
                "Plain name (intranet)" });
            _condType.SelectedIndex = 0;
            _condType.SetBounds(56, 38, 200, 24);
            _condType.SelectedIndexChanged += delegate { _condValue.Enabled = _condType.SelectedIndex != 3; };
            Controls.Add(_condType);

            Add(new Label(), "Value:", 266, 40, 70, 20, FontStyle.Regular);
            _condValue = new TextBox();
            _condValue.SetBounds(338, 38, 152, 24);
            Controls.Add(_condValue);

            Button condInsert = new Button();
            condInsert.Text = "→ add";
            condInsert.SetBounds(496, 37, 80, 26);
            condInsert.Click += delegate { InsertCondition(); };
            Controls.Add(condInsert);

            // Label is kept narrow so it cannot overlap (and swallow clicks on) the Clear button.
            Add(new Label(),
                "Condition — freely editable text (values are appended with OR):",
                12, 72, 470, 18, FontStyle.Regular);

            Button condClear = new Button();
            condClear.Text = "Clear";
            condClear.SetBounds(496, 68, 80, 24);
            condClear.Click += delegate { _condText.Clear(); _condText.Focus(); };
            Controls.Add(condClear);

            _condText = new TextBox();
            _condText.Multiline = true;
            _condText.ScrollBars = ScrollBars.Both;
            _condText.WordWrap = false;
            _condText.AcceptsTab = false;
            _condText.ReadOnly = false;          // always hand-editable
            _condText.Font = new Font(FontFamily.GenericMonospace, 9f);
            _condText.SetBounds(12, 94, 564, 138);
            _condText.Text = cond;
            Controls.Add(_condText);

            // ----- action builder -----
            Add(new Label(), "Action — builder:", 12, 242, 560, 18, FontStyle.Bold);

            Add(new Label(), "Type:", 12, 270, 40, 20, FontStyle.Regular);
            _actKind = new ComboBox();
            _actKind.DropDownStyle = ComboBoxStyle.DropDownList;
            _actKind.Items.AddRange(new object[] { "DIRECT", "PROXY", "SOCKS", "SOCKS5", "HTTPS", "HTTP" });
            _actKind.SelectedIndex = 0;
            _actKind.SetBounds(56, 268, 100, 24);
            _actKind.SelectedIndexChanged += delegate { _actHostPort.Enabled = _actKind.SelectedIndex != 0; };
            Controls.Add(_actKind);

            Add(new Label(), "host:port:", 166, 270, 60, 20, FontStyle.Regular);
            _actHostPort = new TextBox();
            _actHostPort.SetBounds(230, 268, 154, 24);
            _actHostPort.Enabled = false;
            Controls.Add(_actHostPort);

            _actFallback = new CheckBox();
            _actFallback.Text = "+ DIRECT";
            _actFallback.SetBounds(390, 269, 80, 22);
            Controls.Add(_actFallback);

            Button actInsert = new Button();
            actInsert.Text = "→ insert";
            actInsert.SetBounds(476, 267, 100, 26);   // wide enough for the text on one line
            actInsert.Click += delegate { _actText.Text = ComposeAction(); };
            Controls.Add(actInsert);

            Add(new Label(), "Action (editable by hand):",
                12, 300, 560, 18, FontStyle.Regular);
            _actText = new TextBox();
            _actText.SetBounds(12, 320, 564, 24);
            _actText.Text = act;
            Controls.Add(_actText);

            // ----- meta -----
            Add(new Label(), "Comment:", 12, 354, 90, 20, FontStyle.Regular);
            // Multi-line: an imported rule can carry several comment lines, and editing the rule
            // must not glue them together.
            _comment = new TextBox();
            _comment.Multiline = true;
            _comment.AcceptsReturn = true;
            _comment.ScrollBars = ScrollBars.Vertical;
            _comment.SetBounds(104, 352, 472, 52);
            if (existing != null && existing.Comment != null)
                _comment.Text = existing.Comment.Replace("\r\n", "\n").Replace("\n", "\r\n");
            Controls.Add(_comment);

            _enabled = new CheckBox();
            _enabled.Text = "Rule enabled";
            _enabled.SetBounds(12, 414, 200, 22);
            _enabled.Checked = existing == null ? true : existing.Enabled;
            Controls.Add(_enabled);

            // ----- buttons -----
            Button ok = new Button(); ok.Text = "OK"; ok.DialogResult = DialogResult.OK;
            ok.SetBounds(400, 472, 80, 30);
            Button cancel = new Button(); cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(492, 472, 84, 30);
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            Dpi.Scale(this);
            Theme.Apply(this);
        }

        private void Add(Label l, string text, int x, int y, int w, int h, FontStyle style)
        {
            l.Text = text; l.SetBounds(x, y, w, h);
            if (style == FontStyle.Bold) l.Font = new Font(l.Font, FontStyle.Bold);
            Controls.Add(l);
        }

        // Build ONE predicate from the builder inputs. Returns null when the input is not
        // usable — the caller must then leave the existing condition untouched.
        private string ComposeCondition()
        {
            string raw = _condValue.Text.Trim();
            string v = raw.Replace("\"", "\\\"");

            // Everything except "plain host name" needs a value.
            if (_condType.SelectedIndex != 3 && raw.Length == 0)
            {
                MessageBox.Show("Enter a value (domain, URL pattern or subnet).",
                    "Value", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }

            switch (_condType.SelectedIndex)
            {
                case 0: return "dnsDomainIs(host, \"" + v + "\")";
                case 1: return "shExpMatch(url, \"" + v + "\")";
                case 2:
                    string net, mask;
                    if (!ParseCidr(raw, out net, out mask))
                    {
                        MessageBox.Show("Subnet as 10.0.0.0/24 or 10.0.0.0/255.255.255.0",
                            "Subnet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return null;
                    }
                    return "isInNet(myIpAddress(), \"" + net + "\", \"" + mask + "\")";
                case 3: return "isPlainHostName(host)";
                default: return null;
            }
        }

        // Append the composed predicate to the condition instead of replacing it, so adding a
        // value never wipes what is already there. Existing text is joined with "||" (the usual
        // PAC idiom for a list of domains); change it to "&&" by hand if you need AND.
        private void InsertCondition()
        {
            string fragment = ComposeCondition();
            if (string.IsNullOrEmpty(fragment)) return;   // invalid input: keep condition as-is

            string current = _condText.Text.Trim();
            _condText.Text = current.Length == 0
                ? fragment
                : current + " ||" + Environment.NewLine + fragment;

            _condValue.Clear();
            _condText.SelectionStart = _condText.TextLength;
            _condText.ScrollToCaret();
            _condText.Focus();
        }

        private string ComposeAction()
        {
            if (_actKind.SelectedIndex == 0) return "DIRECT";
            string kind = _actKind.SelectedItem.ToString();
            string hp = _actHostPort.Text.Trim();
            string a = kind + " " + hp;
            if (_actFallback.Checked) a += "; DIRECT";
            return a;
        }

        // Accepts "10.0.0.0/24" or "10.0.0.0/255.255.255.0" or a bare IP.
        internal static bool ParseCidr(string s, out string net, out string mask)
        {
            net = null; mask = null;
            if (string.IsNullOrEmpty(s)) return false;
            s = s.Trim();
            int slash = s.IndexOf('/');
            if (slash < 0) { net = s; mask = "255.255.255.255"; return IsIp(net); }
            net = s.Substring(0, slash).Trim();
            string rest = s.Substring(slash + 1).Trim();
            if (rest.IndexOf('.') >= 0) mask = rest;
            else
            {
                int p;
                if (!int.TryParse(rest, out p) || p < 0 || p > 32) return false;
                mask = PrefixToMask(p);
            }
            return IsIp(net) && IsIp(mask);
        }

        private static string PrefixToMask(int p)
        {
            uint m = p == 0 ? 0u : (0xFFFFFFFFu << (32 - p));
            return ((m >> 24) & 255) + "." + ((m >> 16) & 255) + "." + ((m >> 8) & 255) + "." + (m & 255);
        }

        private static bool IsIp(string s)
        {
            string[] parts = s.Split('.');
            if (parts.Length != 4) return false;
            for (int i = 0; i < 4; i++)
            {
                int v;
                if (!int.TryParse(parts[i], out v) || v < 0 || v > 255) return false;
            }
            return true;
        }
    }

    // Simulator dialog: URL + Host + optional client IP (for isInNet(myIpAddress(), ...)).
    internal class SimulateForm : Form
    {
        private readonly RuleSet _rs;
        private TextBox _url, _host, _myip, _result;

        public SimulateForm(RuleSet rs)
        {
            _rs = rs;
            Text = "Simulator";
            // Size the client area, not the outer window: the title bar's height differs
            // between Windows versions, and an outer Height left the Close button clipped.
            ClientSize = new Size(624, 500);
            MinimumSize = Size;
            StartPosition = FormStartPosition.CenterParent;

            _url = new TextBox(); _url.SetBounds(120, 12, 490, 24); _url.Text = "http://";
            _url.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_url);
            // Host is the domain part of the URL; the browser derives it the same way,
            // so we auto-extract it and show it read-only rather than asking for it.
            _host = new TextBox(); _host.SetBounds(120, 42, 490, 24);
            _host.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _host.ReadOnly = true; _host.BackColor = SystemColors.Control; Controls.Add(_host);
            _myip = new TextBox(); _myip.SetBounds(120, 72, 200, 24); Controls.Add(_myip);
            _url.TextChanged += delegate { _host.Text = ExtractHost(_url.Text); };
            _host.Text = ExtractHost(_url.Text);
            Lbl("URL:", 12, 14, 100);
            Lbl("Host (from URL):", 12, 44, 100);
            Lbl("Client IP:", 12, 74, 100);
            Lbl("(host comes from the URL; client IP is only needed for isInNet(myIpAddress()) rules)",
                12, 100, 600);

            Button run = new Button();
            run.Text = "Run";
            run.SetBounds(120, 124, 120, 30);
            run.Click += delegate { RunSim(); };
            Controls.Add(run);

            _result = new TextBox();
            _result.Multiline = true;
            _result.ReadOnly = true;
            _result.ScrollBars = ScrollBars.Vertical;
            _result.Font = new Font(FontFamily.GenericMonospace, 9f);
            _result.SetBounds(12, 164, 600, 290);
            _result.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_result);

            Button close = new Button();
            close.Text = "Close"; close.DialogResult = DialogResult.Cancel;
            close.SetBounds(528, 462, 84, 28);
            close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            Controls.Add(close);
            CancelButton = close;
            Dpi.Scale(this);
            Theme.Apply(this);
        }

        private void Lbl(string text, int x, int y, int w)
        {
            Label l = new Label(); l.Text = text; l.SetBounds(x, y, w, 18); Controls.Add(l);
        }

        // Pull the host out of a URL the same way a browser would: strip scheme,
        // userinfo, path/query/fragment and port. "http://u@www.x.com:8080/p" -> "www.x.com".
        internal static string ExtractHost(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            string s = url.Trim();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s.Substring(scheme + 3);
            int cut = s.IndexOfAny(new char[] { '/', '?', '#' });
            if (cut >= 0) s = s.Substring(0, cut);
            int at = s.IndexOf('@');
            if (at >= 0) s = s.Substring(at + 1);
            int colon = s.IndexOf(':');
            if (colon >= 0) s = s.Substring(0, colon);
            return s.Trim();
        }

        private void RunSim()
        {
            SimInput input = new SimInput(_url.Text.Trim(), ExtractHost(_url.Text));
            string ip = _myip.Text.Trim();
            if (ip.Length > 0) input.MyIp = ip;
            input.Now = DateTime.Now;

            SimResult r = Simulator.Run(_rs, input);
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.AppendLine("URL : " + input.Url);
            sb.AppendLine("HOST: " + input.Host);
            if (ip.Length > 0) sb.AppendLine("IP  : " + ip);
            sb.AppendLine();
            sb.AppendLine("Trace (in order):");
            for (int i = 0; i < r.Trace.Count; i++)
            {
                SimStep s = r.Trace[i];
                sb.AppendLine("  " + s.Label() + "  " + s.Reason);
            }
            sb.AppendLine();
            if (r.Error != null)
            {
                sb.AppendLine("⚠ The file fails: " + r.Error);
                sb.AppendLine("The browser then ignores the file and usually connects directly.");
                _result.Text = sb.ToString();
                return;
            }
            sb.AppendLine(r.Matched != null
                ? ("➤ Matched rule " + r.Matched.Order)
                : r.CodeLine > 0 ? ("➤ Matched code on line " + r.CodeLine)
                : ("➤ Matched: <default>"));
            sb.AppendLine("➤ Proxy: " + r.ActionString());
            if (r.HasIndeterminateBeforeMatch)
                sb.AppendLine("\r\n⚠ Some rule or code is indeterminate (no client IP / DNS / time) — the real network result may differ. Provide the client IP if subnet rules are used.");
            _result.Text = sb.ToString();
        }
    }

    // The approved domains and proxies, one entry per line.
    internal class AllowedForm : Form
    {
        public AllowedLists Lists;   // set when the dialog closes with OK
        private readonly string _pac;
        private readonly TextBox _domains, _proxies;

        // pac: the text of the open file, or null when there is none.
        public AllowedForm(AllowedLists lists, string pac)
        {
            _pac = pac;
            Text = "Allowed domains and proxies";
            ClientSize = new Size(624, 470);
            MinimumSize = Size;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; MaximizeBox = false;

            Lbl("The check reports every domain and proxy that is not listed here, and a file with such findings\n" +
                "cannot be saved or exported. An empty list is not checked. DIRECT is always allowed.", 12, 10, 600, 36);
            Lbl("Domains (example.com includes its subdomains):", 12, 54, 296, 18);
            Lbl("Proxies (host:port, or host for any port):", 316, 54, 296, 18);
            _domains = Box(12, lists.Domains);
            _proxies = Box(316, lists.Proxies);

            Button add = new Button(); add.Text = "Add from the open file";
            add.SetBounds(12, 430, 180, 28);
            add.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            add.Enabled = pac != null;
            add.Click += delegate { AddFromFile(); };
            Button ok = new Button(); ok.Text = "OK";
            ok.SetBounds(436, 430, 84, 28);
            ok.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            ok.Click += delegate
            {
                AllowedLists read = ReadBoxes();
                if (read == null) return;
                Lists = read;
                DialogResult = DialogResult.OK;
            };
            Button cancel = new Button(); cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(528, 430, 84, 28);
            cancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            Controls.Add(add); Controls.Add(ok); Controls.Add(cancel);
            CancelButton = cancel;
            Dpi.Scale(this);
            Theme.Apply(this);
        }

        private void Lbl(string text, int x, int y, int w, int h)
        {
            Label l = new Label(); l.Text = text; l.SetBounds(x, y, w, h); Controls.Add(l);
        }

        private TextBox Box(int x, System.Collections.Generic.List<string> lines)
        {
            TextBox t = new TextBox();
            t.Multiline = true; t.AcceptsReturn = true; t.WordWrap = false;
            t.MaxLength = 0;   // no limit
            t.ScrollBars = ScrollBars.Vertical;
            t.Font = new Font(FontFamily.GenericMonospace, 9f);
            t.SetBounds(x, 74, 296, 344);
            t.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
            t.Text = string.Join("\r\n", lines.ToArray());
            t.Select(0, 0);
            Controls.Add(t);
            return t;
        }

        // Null when a line is not a valid entry; it is then selected and explained.
        private AllowedLists ReadBoxes()
        {
            AllowedLists lists = new AllowedLists();
            foreach (TextBox box in new TextBox[] { _domains, _proxies })
            {
                string[] lines = box.Text.Replace("\r\n", "\n").Split('\n');
                int at = 0;
                foreach (string line in lines)
                {
                    string why = box == _domains ? lists.AddDomain(line) : lists.AddProxy(line);
                    if (why != null)
                    {
                        box.Focus();
                        box.Select(at, line.Length);
                        box.ScrollToCaret();
                        MessageBox.Show(this, "“" + line.Trim() + "”: " + why + ".", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return null;
                    }
                    at += line.Length + 2;
                }
            }
            return lists;
        }

        private void AddFromFile()
        {
            AllowedLists lists = ReadBoxes();
            if (lists == null) return;
            lists.AddFrom(AllowedCheck.Scan(_pac));
            _domains.Text = string.Join("\r\n", lists.Domains.ToArray());
            _proxies.Text = string.Join("\r\n", lists.Proxies.ToArray());
        }
    }

    // Confirms a restore: which version, which file it overwrites and which lines change.
    internal class RestoreForm : Form
    {
        public RestoreForm(VersionEntry version, string file, bool unsavedEdits, System.Collections.Generic.List<string> diff)
        {
            Text = "Restore version?";
            ClientSize = new Size(760, 480);
            MinimumSize = new Size(560, 360);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;

            TextBox changes = new TextBox();
            changes.Multiline = true; changes.ReadOnly = true; changes.WordWrap = false;
            changes.ScrollBars = ScrollBars.Both;
            changes.Font = new Font(FontFamily.GenericMonospace, 9f);
            changes.Dock = DockStyle.Fill;
            changes.Text = diff.Count == 0
                ? "No differences: the rules are the same as now."
                : string.Join("\r\n", diff.ToArray());

            Label head = new Label();
            head.Dock = DockStyle.Top;
            head.Height = 104;
            head.Padding = new Padding(10, 10, 10, 4);
            head.UseMnemonic = false;
            head.Text = "Version: " + version.Timestamp + "  " + version.Author + "  " + version.Note + "\n" +
                "This file will be overwritten: " + file + "\n" +
                (unsavedEdits ? "Your unsaved edits will be kept in the history as a version of their own." + "\n" : "") +
                "What changes (“-” goes away, “+” appears):";

            Panel bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.Height = 46;
            bottom.Width = ClientSize.Width;   // the right-anchored buttons are placed against this
            Button ok = new Button(); ok.Text = "Restore and overwrite the file";
            ok.DialogResult = DialogResult.OK;
            ok.SetBounds(bottom.Width - 354, 9, 240, 28);
            Button cancel = new Button(); cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(bottom.Width - 104, 9, 94, 28);
            ok.Anchor = cancel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bottom.Controls.Add(ok); bottom.Controls.Add(cancel);

            Controls.Add(changes);   // the Fill control first, so the others are docked before it
            Controls.Add(head);
            Controls.Add(bottom);
            CancelButton = cancel;
            ActiveControl = cancel;   // Enter must not overwrite the live file by accident
            Dpi.Scale(this);
            Theme.Apply(this);
        }
    }

    // History / rollback dialog (newest first).
    internal class HistoryForm : Form
    {
        public string SelectedVersionId;
        private readonly Store _store;
        private ListBox _list;

        public HistoryForm(Store store)
        {
            _store = store;
            Text = "Version history";
            ClientSize = new Size(664, 421);
            StartPosition = FormStartPosition.CenterParent;

            _list = new ListBox();
            _list.Dock = DockStyle.Fill;
            _list.Font = new Font(FontFamily.GenericMonospace, 8.5f);
            for (int i = _store.Versions.Count - 1; i >= 0; i--)
            {
                VersionEntry v = _store.Versions[i];
                int rules = v.Snapshot != null ? v.Snapshot.Rules.Count : 0;
                _list.Items.Add(v.Timestamp + "  " + v.Author + "  (" + rules + " rules)  " +
                    (v.Note != null ? v.Note : ""));
            }
            Controls.Add(_list);

            Panel bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.Height = 46;
            Button rollback = new Button(); rollback.Text = "Restore selected version";
            rollback.SetBounds(10, 9, 240, 28);
            rollback.Click += delegate { DoRollback(); };
            Button close = new Button(); close.Text = "Close"; close.DialogResult = DialogResult.Cancel;
            close.SetBounds(576, 9, 84, 28);
            bottom.Controls.Add(rollback); bottom.Controls.Add(close);
            Controls.Add(bottom);
            Dpi.Scale(this);
            Theme.Apply(this);
        }

        private void DoRollback()
        {
            int sel = _list.SelectedIndex;
            if (sel < 0) return;
            int idx = _store.Versions.Count - 1 - sel; // list is newest-first
            SelectedVersionId = _store.Versions[idx].Id;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
