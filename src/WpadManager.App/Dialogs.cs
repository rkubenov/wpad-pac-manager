using System;
using System.Drawing;
using System.Windows.Forms;
using WpadManager.Core.Model;
using WpadManager.Core.Storage;
using WpadManager.Core.Validate;

namespace WpadManager.App
{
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
