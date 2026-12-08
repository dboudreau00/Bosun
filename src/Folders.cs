// Folder lists the owner sets for Hygiene: "Never touch" (nothing inside is counted or deleted, by any
// cleaner). Kept in HKCU\Software\Bosun, separated by "|", which cannot appear in a Windows path.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

static class Folders
{
    public static List<string> NeverTouch() { return Split(Settings.Get("NeverTouch", "")); }
    public static void SetNeverTouch(List<string> list) { Settings.Set("NeverTouch", string.Join("|", list.ToArray())); }

    // Where Deep scan looks: your profile until the list is changed.
    public static List<string> DeepScanIn()
    {
        string s = Settings.Get("DeepScanIn", null);
        if (s == null) return new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\') };
        return Split(s);
    }
    public static void SetDeepScanIn(List<string> list) { Settings.Set("DeepScanIn", string.Join("|", list.ToArray())); }

    public static List<string> Split(string s)
    {
        var list = new List<string>();
        foreach (string p in (s ?? "").Split(new[] { '|', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string t = p.Trim();
            if (t.Length > 0 && !list.Exists(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase))) list.Add(t);
        }
        return list;
    }

    // "C:\Users\Me\Projects" -> "%USERPROFILE%\Projects" for display, so screenshots never show a user name.
    public static string Show(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        if (path.Equals(home, StringComparison.OrdinalIgnoreCase)) return "%USERPROFILE%";
        if (path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase)) return "%USERPROFILE%" + path.Substring(home.Length);
        return path;
    }
}

// One editable list of folders: the folders, and Add and Remove.
class FolderList : Panel
{
    readonly ListBox box = new ListBox();
    readonly FlatButton add = new FlatButton(), remove = new FlatButton();
    readonly List<string> items;

    public FolderList(string title, string hint, List<string> start)
    {
        items = new List<string>(start);
        var head = new Label { Text = title, Font = Theme.SmallSemibold, ForeColor = Theme.Text, AutoSize = false, Dock = DockStyle.Top, Height = Theme.S(20) };
        var sub = new Label { Text = hint, Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = false, Dock = DockStyle.Top, Height = Theme.S(34) };
        box.BorderStyle = BorderStyle.FixedSingle;
        box.BackColor = Theme.Field;
        box.ForeColor = Theme.Text;
        box.IntegralHeight = false;
        box.HorizontalScrollbar = true;
        box.Dock = DockStyle.Fill;
        box.SelectedIndexChanged += delegate { remove.Enabled = box.SelectedIndex >= 0; };
        var buttons = new Panel { Dock = DockStyle.Right, Width = Theme.S(96), BackColor = Theme.Surface };
        foreach (FlatButton b in new[] { add, remove }) { b.Outline = true; b.Font = Theme.Small; b.Size = new Size(Theme.S(86), Theme.S(28)); buttons.Controls.Add(b); }
        add.Text = "Add...";
        remove.Text = "Remove";
        add.Location = new Point(Theme.S(10), 0);
        remove.Location = new Point(Theme.S(10), Theme.S(34));
        remove.Enabled = false;
        add.Click += delegate { AddFolder(); };
        remove.Click += delegate { if (box.SelectedIndex >= 0) { items.RemoveAt(box.SelectedIndex); Fill(); } };
        Controls.Add(box);
        Controls.Add(buttons);
        Controls.Add(sub);
        Controls.Add(head);
        BackColor = Theme.Surface;
        Fill();
    }

    public List<string> Items { get { return new List<string>(items); } }

    void Fill()
    {
        box.Items.Clear();
        foreach (string p in items) box.Items.Add(Folders.Show(p));
        remove.Enabled = false;
    }

    void AddFolder()
    {
        using (var d = new FolderBrowserDialog { ShowNewFolderButton = false, Description = "Pick a folder" })
        {
            if (d.ShowDialog(FindForm()) != DialogResult.OK || string.IsNullOrEmpty(d.SelectedPath)) return;
            string p = d.SelectedPath.Length > 3 ? d.SelectedPath.TrimEnd('\\') : d.SelectedPath;
            if (!items.Exists(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) items.Add(p);
            Fill();
        }
    }
}

// Hygiene's folder settings.
class FoldersDialog : Form
{
    readonly FolderList look, keep;

    public FoldersDialog()
    {
        Text = "Hygiene folders";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Surface;
        Font = Theme.Ui;
        int w = Theme.S(560), pad = Theme.S(22), y = pad;
        look = new FolderList("Deep scan looks in",
            "Deep scan searches these folders and everything under them, except AppData, dot-folders in a profile and system folders.",
            Folders.DeepScanIn());
        look.SetBounds(pad, y, w - pad * 2, Theme.S(170));
        Controls.Add(look);
        y += Theme.S(186);
        keep = new FolderList("Never touch",
            "Nothing inside these folders is counted or deleted by any Hygiene item, the deep scan included.",
            Folders.NeverTouch());
        keep.SetBounds(pad, y, w - pad * 2, Theme.S(170));
        Controls.Add(keep);
        y += Theme.S(186);
        var ok = new FlatButton { Primary = true, Text = "Save", Height = Theme.S(36), Width = Theme.S(96), DialogResult = DialogResult.OK };
        var no = new FlatButton { Outline = true, Text = "Cancel", Height = Theme.S(36), Width = Theme.S(96), DialogResult = DialogResult.Cancel };
        ok.Location = new Point(w - pad - ok.Width, y);
        no.Location = new Point(ok.Left - Theme.S(10) - no.Width, y);
        Controls.Add(ok); Controls.Add(no);
        AcceptButton = ok;
        CancelButton = no;
        ClientSize = new Size(w, y + ok.Height + pad);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = Theme.Dark ? 1 : 0;
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
        int cap = Theme.ColorRef(Theme.Surface), text = Theme.ColorRef(Theme.Text);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_CAPTION_COLOR, ref cap, 4);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TEXT_COLOR, ref text, 4);
    }

    public void Save() { Folders.SetDeepScanIn(look.Items); Folders.SetNeverTouch(keep.Items); }
}
