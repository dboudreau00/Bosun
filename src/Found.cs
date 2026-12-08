// What the last Deep scan survey found, one line per folder or file, with a way to keep any of them.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

class FoundDialog : Form
{
    readonly ListView list = new ListView();
    readonly FlatButton keep = new FlatButton(), open = new FlatButton(), close = new FlatButton();
    readonly List<DeepFind> found;
    public bool KeptAny;

    public FoundDialog(List<DeepFind> found)
    {
        this.found = found.OrderByDescending(f => f.Bytes).ToList();
        Text = "Deep scan found";
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Surface;
        Font = Theme.Ui;
        int pad = Theme.S(18);
        ClientSize = new Size(Theme.S(760), Theme.S(460));
        MinimumSize = new Size(Theme.S(520), Theme.S(320));

        var hint = new Label
        {
            Text = "Biggest first. Never touch keeps the selected folders or files out of every Hygiene item from now on.",
            Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = false, AutoEllipsis = true,
            Location = new Point(pad, pad), Size = new Size(ClientSize.Width - pad * 2, Theme.S(20)),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        list.View = View.Details;
        list.FullRowSelect = true;
        list.MultiSelect = true;
        list.HideSelection = false;
        list.BorderStyle = BorderStyle.FixedSingle;
        list.BackColor = Theme.Field;
        list.ForeColor = Theme.Text;
        list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        list.Columns.Add("Kind", Theme.S(120));
        list.Columns.Add("Where", Theme.S(470));
        list.Columns.Add("Size", Theme.S(110), HorizontalAlignment.Right);
        foreach (DeepFind f in this.found)
        {
            var item = new ListViewItem(new[] { f.Kind, Folders.Show(f.Path), Format.Bytes(f.Bytes) }) { Tag = f };
            list.Items.Add(item);
        }
        list.SetBounds(pad, pad + Theme.S(28), ClientSize.Width - pad * 2, ClientSize.Height - pad * 3 - Theme.S(28) - Theme.S(36));
        list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        list.SelectedIndexChanged += delegate { Buttons(); };
        list.DoubleClick += delegate { OpenSelected(); };
        list.KeyDown += (s, e) =>
        {
            if (e.Control && e.KeyCode == Keys.A) { foreach (ListViewItem i in list.Items) i.Selected = true; e.Handled = true; }
            if (e.KeyCode == Keys.Enter) { OpenSelected(); e.Handled = true; }
        };

        int by = ClientSize.Height - pad - Theme.S(36);
        close.Outline = true; close.Text = "Close"; close.DialogResult = DialogResult.Cancel;
        open.Outline = true; open.Text = "Show in Explorer";
        keep.Primary = true; keep.Text = "Never touch";
        close.SetBounds(ClientSize.Width - pad - Theme.S(96), by, Theme.S(96), Theme.S(36));
        keep.SetBounds(pad, by, Theme.S(130), Theme.S(36));
        open.SetBounds(keep.Right + Theme.S(10), by, Theme.S(150), Theme.S(36));
        close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        keep.Anchor = open.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        keep.Click += delegate { KeepSelected(); };
        open.Click += delegate { OpenSelected(); };
        Controls.AddRange(new Control[] { hint, list, keep, open, close });
        CancelButton = close;
        Buttons();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = Theme.Dark ? 1 : 0;
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
        int cap = Theme.ColorRef(Theme.Surface), text = Theme.ColorRef(Theme.Text);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_CAPTION_COLOR, ref cap, 4);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TEXT_COLOR, ref text, 4);
        Native.SetWindowTheme(list.Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
    }

    void Buttons()
    {
        keep.Enabled = list.SelectedItems.Count > 0;
        open.Enabled = list.SelectedItems.Count == 1;
    }

    void KeepSelected()
    {
        List<string> never = Folders.NeverTouch();
        int added = 0;
        foreach (ListViewItem i in list.SelectedItems)
        {
            string p = ((DeepFind)i.Tag).Path;
            if (never.Exists(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) continue;
            never.Add(p);
            added++;
        }
        if (added == 0) return;
        Folders.SetNeverTouch(never);
        KeptAny = true;
        foreach (ListViewItem i in list.SelectedItems.Cast<ListViewItem>().ToList()) list.Items.Remove(i);
        Buttons();
    }

    void OpenSelected()
    {
        if (list.SelectedItems.Count != 1) return;
        string p = ((DeepFind)list.SelectedItems[0].Tag).Path;
        Menus.Reveal(p);
    }
}

// A right-click menu in the palette, disposed once it closes.
static class Menus
{
    public static ContextMenuStrip New() { return new ContextMenuStrip { Renderer = new ThemedRenderer(), Font = Theme.Ui, ShowImageMargin = false }; }

    public static void Add(ContextMenuStrip menu, string text, bool enabled, Action act)
    {
        ToolStripItem i = menu.Items.Add(text, null, delegate { act(); });
        i.Enabled = enabled;
    }

    public static void Show(ContextMenuStrip menu, Control owner, Point at)
    {
        menu.Closed += delegate
        {
            try { if (!owner.IsDisposed && owner.IsHandleCreated) owner.BeginInvoke((Action)(() => menu.Dispose())); }
            catch (InvalidOperationException) { }
        };
        menu.Show(owner, at);
    }

    // Explorer with the file selected; only for a file that exists and a path without quotes.
    public static bool Reveal(string path)
    {
        if (string.IsNullOrEmpty(path) || path.IndexOf('"') >= 0 || !(File.Exists(path) || Directory.Exists(path))) return false;
        try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\""); return true; }
        catch { return false; }
    }

    public static void Copy(string text)
    {
        try { Clipboard.SetText(text ?? ""); } catch (System.Runtime.InteropServices.ExternalException) { }
    }
}
