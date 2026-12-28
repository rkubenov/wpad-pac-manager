using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WpadManager.Core.Model;

namespace WpadManager.App
{
    // Pieces shared by the dialogs.
    internal static class Ui
    {
        // A table of whole rows. Its columns are added by the caller; the dialog scales its size.
        public static DataGridView Table()
        {
            DataGridView g = new DataGridView();
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.RowHeadersVisible = false;
            g.ReadOnly = true;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.ColumnHeadersHeight = Dpi.Px(23);
            g.RowTemplate.Height = Dpi.Px(22);
            g.StandardTab = true;   // Tab leaves the table
            if (!SystemInformation.HighContrast)
            {
                g.BackgroundColor = Theme.P.Input;
                g.GridColor = Theme.P.GridLine;
            }
            return g;
        }

        // width 0: the column takes the rest of the table.
        public static void Column(DataGridView g, string name, string header, int width)
        {
            DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn();
            c.Name = name;
            c.HeaderText = header;
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            c.MaxInputLength = int.MaxValue;
            if (width > 0) c.Width = Dpi.Px(width);
            else c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            g.Columns.Add(c);
        }

        public static Color ActionColor(List<ProxyEntry> action)
        {
            if (SystemInformation.HighContrast || action == null || action.Count == 0) return Theme.P.Text;
            return action[0].Kind == ProxyKind.Direct ? Theme.P.Ok : Theme.P.Info;
        }

        // Gray text in an empty field.
        public static void Hint(Control c, string text)
        {
            c.HandleCreated += delegate { SetHint(c, text); };
        }

        public static void SetHint(Control c, string text)
        {
            // CB_SETCUEBANNER; EM_SETCUEBANNER, where 1 keeps the text while the field has the focus
            if (c is ComboBox) SendMessage(c.Handle, 0x1703, IntPtr.Zero, text);
            else SendMessage(c.Handle, 0x1501, new IntPtr(1), text);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr w, string l);
    }

    // A one-line field that takes a pasted column of values. Windows itself would keep only the
    // first line of it.
    internal sealed class ValuesBox : TextBox
    {
        public ValuesBox() { MaxLength = 0; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0302 && !ReadOnly)   // WM_PASTE
            {
                string text = null;
                try { text = Clipboard.GetText(); }
                catch (ExternalException) { }   // another program holds the clipboard
                if (!string.IsNullOrEmpty(text))
                    SelectedText = text.Trim().Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
                return;
            }
            base.WndProc(ref m);
        }
    }
}
