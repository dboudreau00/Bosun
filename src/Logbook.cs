// Logbook: an optional record of what Bosun did, one line per action. Off by default.
// Counts and sizes only: never file names, window titles or registry values.

using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

static class Logbook
{
    public static bool On { get { return Settings.Get("Logbook", "0") == "1"; } }

    public static string FilePath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bosun", "logbook.txt"); }
    }

    static readonly object gate = new object();

    // id: the action's stable id ("hygiene.temp-files"); text: counts and outcome only.
    public static void Write(string id, string text)
    {
        if (!On) return;
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.AppendAllText(FilePath, DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + " " + id + " " + text.Replace("\r", " ").Replace("\n", " ") + Environment.NewLine);
            }
        }
        catch { }
    }

    public static string Read()
    {
        try { return File.Exists(FilePath) ? File.ReadAllText(FilePath) : ""; }
        catch (Exception ex) { return "The logbook could not be read: " + ex.Message; }
    }

    public static void Clear()
    {
        lock (gate) { try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { } }
    }

    public static string Result(CleanResult r)
    {
        if (r.Error != null) return "failed";
        string s = (r.NeedsAdmin ? "skipped (admin)" : "ok") + " " + r.Items + " items";
        if (r.Bytes > 0) s += " " + Format.Bytes(r.Bytes);
        if (r.Skipped > 0) s += " in-use " + r.Skipped;
        return s;
    }
}

class LogbookDeck : IDeck
{
    public string Id { get { return "logbook"; } }
    public string Title { get { return "Logbook"; } }
    public string Glyph { get { return Theme.GlyphLog; } }
    public DeckPage CreatePage(MainForm host) { return new LogbookPage(host); }
    public string Status(out bool warm) { warm = false; return Logbook.On ? "On" : "Off"; }
}

class LogbookPage : DeckPage
{
    readonly Panel top = new Panel();
    readonly CheckLine keep = new CheckLine("Keep a logbook");
    readonly Label where = new Label();
    readonly FlatButton clear = new FlatButton();
    readonly TextBox text = new TextBox();

    public LogbookPage(MainForm host) : base(host)
    {
        top.Dock = DockStyle.Top;
        top.Height = Theme.S(96);
        keep.Checked = Logbook.On;
        keep.Changed += delegate { Settings.Set("Logbook", keep.Checked ? "1" : "0"); Reload(); };
        where.Text = "One line per action, with counts only: no file names, window titles or registry values. Kept in %LOCALAPPDATA%\\Bosun\\logbook.txt.";
        where.AutoSize = false;
        clear.Outline = true;
        clear.Text = "Clear";
        clear.Height = Theme.S(34);
        clear.Width = Theme.S(90);
        clear.Click += delegate { Logbook.Clear(); Reload(); };
        top.Controls.Add(keep);
        top.Controls.Add(where);
        top.Controls.Add(clear);
        top.Resize += delegate { LayoutTop(); };
        text.Multiline = true;
        text.ReadOnly = true;
        text.ScrollBars = ScrollBars.Vertical;
        text.BorderStyle = BorderStyle.None;
        text.Font = new Font("Consolas", 9f);
        text.Dock = DockStyle.Fill;
        var box = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.S(20), Theme.S(4), Theme.S(20), Theme.S(16)) };
        box.Controls.Add(text);
        Controls.Add(box);
        Controls.Add(top);
        box.BringToFront();
        text.HandleCreated += delegate { ApplyChrome(); };
    }

    void LayoutTop()
    {
        int pad = Theme.S(20), w = top.ClientSize.Width - pad * 2;
        keep.SetBounds(pad - Theme.S(2), Theme.S(14), Theme.S(240), Theme.S(26));
        clear.Location = new Point(top.ClientSize.Width - pad - clear.Width, Theme.S(10));
        where.SetBounds(pad, keep.Bottom + Theme.S(6), w, Theme.S(40));
    }

    public override void FocusFirst() { keep.Focus(); }

    public override void Reload()
    {
        string s = Logbook.Read();
        text.Text = s.Length > 0 ? s : (Logbook.On ? "Nothing logged yet." : "The logbook is off.");
        text.SelectionStart = text.TextLength;
        text.ScrollToCaret();
        clear.Enabled = s.Length > 0;
    }

    public override void ApplyTheme()
    {
        base.ApplyTheme();
        top.BackColor = Theme.Bg;
        where.ForeColor = Theme.Muted;
        text.BackColor = Theme.Surface;
        text.ForeColor = Theme.Text;
        if (text.Parent != null) text.Parent.BackColor = Theme.Bg;
        keep.Invalidate();
    }

    public override void ApplyChrome()
    {
        if (text.IsHandleCreated) Native.SetWindowTheme(text.Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
    }
}
