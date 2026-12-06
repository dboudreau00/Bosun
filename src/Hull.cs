// Hull deck: the PC's disks. How full each drive is, and the parts that take space.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;

class HullDeck : IDeck
{
    public string Id { get { return "hull"; } }
    public string Title { get { return "Hull"; } }
    public string Glyph { get { return Theme.GlyphHull; } }
    public DeckPage CreatePage(MainForm host) { return new HullPage(host); }

    public string Status(out bool warm)
    {
        warm = false;
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            double free = (double)d.AvailableFreeSpace / d.TotalSize;
            warm = free < 0.10;
            return d.Name.TrimEnd('\\') + " " + Format.Bytes(d.AvailableFreeSpace) + " free of " + Format.Bytes(d.TotalSize);
        }
        catch { return null; }
    }
}

// One drive: letter, label, kind, a used/free bar, and room for an action button on the right.
class DriveBar : Control
{
    public readonly DriveInfo Drive;
    public readonly FlatButton Button = new FlatButton();
    readonly string kind;

    public DriveBar(DriveInfo d)
    {
        Drive = d;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = Theme.S(76);
        string type = d.DriveType == DriveType.Removable ? "removable" : d.DriveType == DriveType.Network ? "network" : null;
        if (d.DriveType == DriveType.Fixed) type = Disk.IsSsd(d.Name.Substring(0, 1)) ? "SSD" : "hard disk";
        string fs = "";
        try { fs = d.DriveFormat; } catch { }
        kind = type + (fs.Length > 0 ? ", " + fs : "");
        Button.Outline = true;
        Button.Visible = false;
        Button.Height = Theme.S(30);
        Controls.Add(Button);
        AccessibleName = d.Name + " " + kind;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Button.Location = new Point(Width - Theme.S(30) - Button.Width, Theme.S(12));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new RectangleF(Theme.S(14) + 0.5f, Theme.S(3) + 0.5f, Width - Theme.S(28) - 1, Height - Theme.S(6) - 1);
        Theme.FillRound(g, Theme.Surface, card, Theme.S(8));
        Theme.DrawRound(g, Theme.Border, card, Theme.S(8), 1f);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        int x = (int)card.X + Theme.S(16);
        int right = Button.Visible ? Button.Left - Theme.S(14) : (int)card.Right - Theme.S(16);
        long total = 0, free = 0;
        string label = "";
        try { total = Drive.TotalSize; free = Drive.AvailableFreeSpace; label = Drive.VolumeLabel; } catch { }
        string name = Drive.Name.TrimEnd('\\') + (label.Length > 0 ? "  " + label : "");
        TextRenderer.DrawText(g, name, Theme.UiSemibold, new Rectangle(x, (int)card.Y + Theme.S(9), Math.Max(10, right - x), Theme.S(22)), Theme.Text, flags | TextFormatFlags.VerticalCenter);
        string sizes = total > 0 ? Format.Bytes(free) + " free of " + Format.Bytes(total) + "  \u00B7  " + kind : kind;
        TextRenderer.DrawText(g, sizes, Theme.Small, new Rectangle(x, (int)card.Y + Theme.S(31), Math.Max(10, right - x), Theme.S(18)), Theme.Muted, flags);

        var bar = new RectangleF(x, card.Bottom - Theme.S(16), card.Right - Theme.S(16) - x, Theme.S(6));
        Theme.FillRound(g, Theme.ChipBg, bar, bar.Height / 2);
        if (total > 0)
        {
            float used = (float)(total - free) / total;
            Color fill = (double)free / total < 0.10 ? Theme.WarmText : Theme.Accent;
            Theme.FillRound(g, fill, new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, bar.Width * used), bar.Height), bar.Height / 2);
        }
    }
}

class HullPage : DeckPage
{
    protected readonly Panel scroll = new Panel();
    readonly Label drivesHeading = new Label();
    protected readonly List<DriveBar> bars = new List<DriveBar>();

    public HullPage(MainForm host) : base(host)
    {
        scroll.Dock = DockStyle.Fill;
        scroll.AutoScroll = true;
        scroll.Resize += delegate { LayoutAll(); };
        drivesHeading.Text = "Drives";
        Heading(drivesHeading);
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try { if (!d.IsReady || d.DriveType == DriveType.CDRom) continue; } catch { continue; }
            var bar = new DriveBar(d);
            bars.Add(bar);
            scroll.Controls.Add(bar);
        }
        Controls.Add(scroll);
    }

    protected void Heading(Label l)
    {
        l.Font = Theme.SmallSemibold;
        l.TextAlign = ContentAlignment.BottomLeft;
        scroll.Controls.Add(l);
    }

    public override void Reload() { foreach (DriveBar b in bars) b.Invalidate(); }

    public override void ApplyTheme()
    {
        base.ApplyTheme();
        scroll.BackColor = Theme.Bg;
        foreach (Control c in scroll.Controls) if (c is Label) c.ForeColor = Theme.Muted;
    }

    public override void ApplyChrome()
    {
        if (scroll.IsHandleCreated) Native.SetWindowTheme(scroll.Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
    }

    protected virtual int LayoutMore(int y, int w) { return y; }

    protected void LayoutAll()
    {
        int y = scroll.AutoScrollPosition.Y + Theme.S(6), w = scroll.ClientSize.Width;
        drivesHeading.SetBounds(Theme.S(16), y, w - Theme.S(32), Theme.S(30));
        y += Theme.S(34);
        foreach (DriveBar b in bars) { b.SetBounds(0, y, w, b.Height); y += b.Height; }
        LayoutMore(y, w);
    }
}
