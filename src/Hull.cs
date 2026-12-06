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

// Physical disks and their health, from Windows' Storage WMI provider (no admin needed).
static class DiskHealth
{
    static string Media(object m) { int v = Convert.ToInt32(m); return v == 4 ? "SSD" : v == 3 ? "hard disk" : v == 5 ? "storage-class memory" : "disk"; }

    static string Bus(object b)
    {
        switch (Convert.ToInt32(b))
        {
            case 17: return "NVMe";
            case 11: return "SATA";
            case 7: return "USB";
            case 10: return "SAS";
            case 8: return "RAID";
            case 1: return "SCSI";
            case 3: return "ATA";
            case 15: return "virtual";
            default: return null;
        }
    }

    static string Health(object h) { int v = Convert.ToInt32(h); return v == 0 ? "Healthy" : v == 1 ? "Warning" : v == 2 ? "Unhealthy" : "Unknown"; }

    // counters: DeviceId -> a short line from the reliability counters, when they were read.
    public static List<GlanceLine> Read(Dictionary<string, string> counters)
    {
        var list = new List<GlanceLine>();
        using (var s = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
            "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk"))
            foreach (System.Management.ManagementObject o in s.Get())
                using (o)
                {
                    string id = Convert.ToString(o["DeviceId"]);
                    string bus = Bus(o["BusType"]);
                    string detail = (bus != null ? bus + " " : "") + Media(o["MediaType"]) + "  \u00B7  " + Format.Bytes(Convert.ToInt64(o["Size"]));
                    string extra;
                    if (counters != null && counters.TryGetValue(id, out extra)) detail += "  \u00B7  " + extra;
                    string health = Health(o["HealthStatus"]);
                    list.Add(new GlanceLine { Title = Convert.ToString(o["FriendlyName"]), Detail = detail, State = health, Warm = health != "Healthy" });
                }
        return list;
    }
}

// Wear, temperature and hours from each disk's reliability counters. Read only; needs admin.
// Each disk comes back as a note "DeviceId|wear %|temperature C|power-on hours|uncorrected read errors".
class DiskCounters : Cleaner
{
    public override string Id { get { return "hull.health"; } }
    public override string Name { get { return "Disk wear and temperature"; } }
    public override string Group { get { return "Hull"; } }
    public override string Touches { get { return "Reads each disk's reliability counters"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }

    static string Num(object v) { return v == null ? "" : Convert.ToString(v); }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        using (var s = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
            "SELECT DeviceId, Wear, Temperature, PowerOnHours, ReadErrorsUncorrected FROM MSFT_StorageReliabilityCounter"))
            foreach (System.Management.ManagementObject o in s.Get())
                using (o)
                    r.Notes.Add(Num(o["DeviceId"]) + "|" + Num(o["Wear"]) + "|" + Num(o["Temperature"]) + "|" + Num(o["PowerOnHours"]) + "|" + Num(o["ReadErrorsUncorrected"]));
        r.Items = r.Notes.Count;
    }

    // Turns the notes into "5% worn, 38 C, 1,234 hours" per DeviceId.
    public static Dictionary<string, string> Lines(CleanResult r)
    {
        var d = new Dictionary<string, string>();
        foreach (string n in r.Notes)
        {
            string[] p = n.Split('|');
            if (p.Length < 5) continue;
            var parts = new List<string>();
            if (p[1].Length > 0) parts.Add(p[1] + "% worn");
            if (p[2].Length > 0 && p[2] != "0") parts.Add(p[2] + " \u00B0C");
            long h;
            if (long.TryParse(p[3], out h) && h > 0) parts.Add(h.ToString("N0") + " hours on");
            if (p[4].Length > 0 && p[4] != "0") parts.Add(p[4] + " unrecoverable read errors");
            d[p[0]] = parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "no counters reported";
        }
        return d;
    }
}

class HullPage : DeckPage
{
    protected readonly Panel scroll = new Panel();
    readonly Label drivesHeading = new Label();
    protected readonly List<DriveBar> bars = new List<DriveBar>();
    readonly Label healthHeading = new Label();
    readonly FlatButton counters = new FlatButton();
    readonly List<GlanceRow> healthRows = new List<GlanceRow>();
    Dictionary<string, string> counterLines;
    protected bool busy;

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
        healthHeading.Text = "Disk health";
        Heading(healthHeading);
        counters.Outline = true;
        counters.Text = "Show wear and temperature";
        counters.Font = Theme.Small;
        counters.Height = Theme.S(28);
        counters.Width = TextRenderer.MeasureText(counters.Text, counters.Font).Width + Theme.S(26);
        counters.Click += delegate { ReadCounters(); };
        host.Tips.SetToolTip(counters, "Each disk's reliability counters (needs admin)");
        scroll.Controls.Add(counters);
        Controls.Add(scroll);
        LoadHealth();
    }

    // Health is read off the UI thread (WMI can take a moment); rows are made back on it.
    void LoadHealth()
    {
        Dictionary<string, string> extra = counterLines;
        var t = new Thread(() =>
        {
            List<GlanceLine> lines;
            string error = null;
            try { lines = DiskHealth.Read(extra); }
            catch (Exception ex) { lines = new List<GlanceLine>(); error = ex.Message; }
            if (IsHandleCreated) BeginInvoke((Action)(() =>
            {
                foreach (GlanceRow r in healthRows) { scroll.Controls.Remove(r); r.Dispose(); }
                healthRows.Clear();
                foreach (GlanceLine l in lines) { var r = new GlanceRow(l); healthRows.Add(r); scroll.Controls.Add(r); }
                healthHeading.Text = error != null ? "Disk health: could not read (" + error + ")" : "Disk health";
                LayoutAll();
            }));
        });
        t.IsBackground = true;
        t.Start();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); LoadHealth(); }

    void ReadCounters()
    {
        if (busy) return;
        busy = true;
        counters.Enabled = false;
        var t = new Thread(() =>
        {
            var ctx = new CleanContext { Survey = true };
            var res = new CleanResult { Id = "hull.health" };
            try { Runner.RunOne(new DiskCounters(), ctx, res); }
            catch (Exception ex) { res.Error = ex.Message; }
            BeginInvoke((Action)(() =>
            {
                busy = false;
                counters.Enabled = true;
                if (res.NeedsAdmin) { counters.Text = Helper.Declined ? "Admin was declined" : "Needs admin"; return; }
                if (res.Error != null) { counters.Text = "Could not read"; return; }
                counterLines = DiskCounters.Lines(res);
                counters.Text = res.Notes.Count == 0 ? "No counters reported" : "Refresh";
                LoadHealth();
            }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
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
        y += Theme.S(8);
        healthHeading.SetBounds(Theme.S(16), y, w - Theme.S(48) - counters.Width, Theme.S(30));
        counters.Location = new Point(w - Theme.S(30) - counters.Width, y + Theme.S(4));
        y += Theme.S(34);
        foreach (GlanceRow r in healthRows) { r.SetBounds(0, y, w, r.Height); y += r.Height; }
        LayoutMore(y, w);
    }
}
