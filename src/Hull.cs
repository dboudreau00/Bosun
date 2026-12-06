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
    public string Note;
    public bool NoteBad;
    public readonly bool Ssd;
    readonly string kind;

    public DriveBar(DriveInfo d)
    {
        Drive = d;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = Theme.S(76);
        string type = d.DriveType == DriveType.Removable ? "removable" : d.DriveType == DriveType.Network ? "network" : null;
        if (d.DriveType == DriveType.Fixed) { Ssd = Disk.IsSsd(d.Name.Substring(0, 1)); type = Ssd ? "SSD" : "hard disk"; }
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
        if (Note != null) sizes = Note;
        TextRenderer.DrawText(g, sizes, Theme.Small, new Rectangle(x, (int)card.Y + Theme.S(31), Math.Max(10, right - x), Theme.S(18)), Note != null ? (NoteBad ? Theme.Error : Theme.OkText) : Theme.Muted, flags);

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

// Folder sizes under a root, computed once per scan. Links are never followed (same rule as cleaning).
class FolderScan
{
    public readonly string Root;
    public readonly Dictionary<string, long> Sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, long> Files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    public long FileCount, Denied;
    public volatile bool Cancel;
    public Action<string> Progress;
    const int KeepDepth = 6;

    public FolderScan(string root) { Root = root.TrimEnd('\\') + (root.EndsWith(":\\") || root.EndsWith(":") ? "\\" : ""); }

    public long Run() { return Size(Root, 0); }

    long Size(string dir, int depth)
    {
        if (Cancel) throw new OperationCanceledException();
        long total = 0, files = 0;
        FileSystemInfo[] entries;
        try { entries = new DirectoryInfo(dir).GetFileSystemInfos(); }
        catch { Denied++; return 0; }
        foreach (FileSystemInfo e in entries)
        {
            FileAttributes a;
            try { a = e.Attributes; } catch { continue; }
            if ((a & FileAttributes.ReparsePoint) != 0) continue;
            if ((a & FileAttributes.Directory) != 0) { total += Size(e.FullName, depth + 1); continue; }
            try { total += ((FileInfo)e).Length; } catch { }
            files++;
            if (++FileCount % 5000 == 0 && Progress != null) Progress(FileCount.ToString("N0") + " files");
        }
        if (depth <= KeepDepth) { Sizes[dir] = total; Files[dir] = files; }
        return total;
    }

    // The largest folders directly inside dir, if this scan reached that deep.
    public List<KeyValuePair<string, long>> Children(string dir)
    {
        var list = new List<KeyValuePair<string, long>>();
        string prefix = dir.TrimEnd('\\') + "\\";
        foreach (KeyValuePair<string, long> kv in Sizes)
        {
            if (!kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (kv.Key.Substring(prefix.Length).IndexOf('\\') >= 0) continue;
            list.Add(kv);
        }
        list.Sort((a, b) => b.Value.CompareTo(a.Value));
        return list;
    }

    public bool Has(string dir) { return Sizes.ContainsKey(dir.TrimEnd('\\')) || Sizes.ContainsKey(dir); }
}

// One folder in the big-folders list: click to look inside it; Open shows it in Explorer.
class FolderRow : Control
{
    public readonly string Path;
    readonly long size, total;
    public readonly FlatButton Open = new FlatButton();
    bool hover;

    public FolderRow(string path, long size, long total)
    {
        Path = path; this.size = size; this.total = total;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = Theme.S(54);
        Cursor = Cursors.Hand;
        Open.Outline = true;
        Open.Text = "Open";
        Open.Font = Theme.Small;
        Open.Size = new Size(Theme.S(64), Theme.S(26));
        Controls.Add(Open);
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = System.IO.Path.GetFileName(path) + ", " + Format.Bytes(size);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Open.Location = new Point(Width - Theme.S(30) - Open.Width, (Height - Open.Height) / 2); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new RectangleF(Theme.S(14) + 0.5f, Theme.S(2) + 0.5f, Width - Theme.S(28) - 1, Height - Theme.S(4) - 1);
        Theme.FillRound(g, Theme.Surface, card, Theme.S(8));
        Theme.DrawRound(g, hover ? Theme.BorderStrong : Theme.Border, card, Theme.S(8), 1f);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        int x = (int)card.X + Theme.S(16), right = Open.Left - Theme.S(14);
        int sizeW = Theme.S(90);
        TextRenderer.DrawText(g, Format.Bytes(size), Theme.UiSemibold, new Rectangle(right - sizeW, (int)card.Y + Theme.S(8), sizeW, Theme.S(22)), Theme.Text, flags | TextFormatFlags.Right);
        TextRenderer.DrawText(g, System.IO.Path.GetFileName(Path), Theme.UiSemibold, new Rectangle(x, (int)card.Y + Theme.S(8), right - sizeW - x - Theme.S(10), Theme.S(22)), Theme.Text, flags);
        var bar = new RectangleF(x, card.Y + Theme.S(36), right - x, Theme.S(5));
        Theme.FillRound(g, Theme.ChipBg, bar, bar.Height / 2);
        if (total > 0) Theme.FillRound(g, Theme.Accent, new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, bar.Width * size / total), bar.Height), bar.Height / 2);
    }
}

// Optimizes a drive with Windows' own defrag: retrim (/L) on an SSD, defragment (/O picks the right
// kind) on a hard disk. Needs admin. The drive comes as a value that must be a fixed NTFS drive letter.
class DriveOptimize : Cleaner
{
    public override string Id { get { return "hull.retrim"; } }
    public override string Name { get { return "Optimize drive"; } }
    public override string Group { get { return "Hull"; } }
    public override string Touches { get { return "Retrims an SSD or defragments a hard disk"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }

    public override bool Accept(string key, string value)
    {
        if (key != "Drive" || value == null || value.Length != 1 || !char.IsLetter(value[0])) return false;
        foreach (DriveInfo d in ShredCleaner.Drives()) if (d.Name.StartsWith(value, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (ctx.Survey) return;
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        string l;
        if (!ctx.Values.TryGetValue("Drive", out l) || !Accept("Drive", l)) { r.Error = "That drive cannot be optimized."; return; }
        bool ssd = Disk.IsSsd(l);
        ctx.Report((ssd ? "Retrimming " : "Optimizing ") + l + ":");
        string o;
        int code = Tool.Run("defrag.exe", l + ": " + (ssd ? "/L" : "/O"), 6 * 3600000, out o);
        if (code == 0) { r.Items = 1; r.Note(ssd ? "Retrimmed." : "Optimized."); }
        else r.Error = "defrag stopped with code " + code + ".";
    }
}

// Windows' own big files at the drive roots, measured without opening them.
static class SystemFiles
{
    public static List<GlanceLine> Read()
    {
        var list = new List<GlanceLine>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try { if (!d.IsReady || d.DriveType != DriveType.Fixed) continue; } catch { continue; }
            Add(list, d, "pagefile.sys", "Virtual memory. Windows sizes it; changing it is in System Properties, Advanced.");
            Add(list, d, "hiberfil.sys", "Hibernation. Turning hibernation off in Rigging removes it.");
            Add(list, d, "swapfile.sys", "Used by Store apps. Windows manages it.");
        }
        return list;
    }

    static void Add(List<GlanceLine> list, DriveInfo d, string name, string what)
    {
        try
        {
            var f = new FileInfo(Path.Combine(d.RootDirectory.FullName, name));
            if (!f.Exists) return;
            list.Add(new GlanceLine { Title = name + "  (" + d.Name.TrimEnd('\\') + ")", Detail = what, State = Format.Bytes(f.Length) });
        }
        catch { }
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
    readonly Label bigHeading = new Label();
    readonly FlatButton scan = new FlatButton();
    readonly FlatButton up = new FlatButton();
    readonly Label where = new Label();
    readonly List<FolderRow> folderRows = new List<FolderRow>();
    FolderScan current;
    readonly Label sysHeading = new Label();
    readonly FlatButton toRigging = new FlatButton();
    readonly List<GlanceRow> sysRows = new List<GlanceRow>();
    string shown;
    Thread scanner;
    protected bool busy;
    string changing;

    public override string BusyWith { get { return changing; } }
    public override void Leaving() { if (scanner != null && current != null) current.Cancel = true; }

    public HullPage(MainForm host) : base(host)
    {
        scroll.Dock = DockStyle.Fill;
        scroll.AutoScroll = true;
        scroll.Resize += delegate { LayoutAll(); };
        drivesHeading.Text = "Drives";
        Heading(drivesHeading);
        var optimizable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DriveInfo d in ShredCleaner.Drives()) optimizable.Add(d.Name);
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try { if (!d.IsReady || d.DriveType == DriveType.CDRom) continue; } catch { continue; }
            var bar = new DriveBar(d);
            if (optimizable.Contains(d.Name))
            {
                bar.Button.Text = "Optimize";
                bar.Button.Font = Theme.Small;
                bar.Button.Width = Theme.S(84);
                bar.Button.Visible = true;
                DriveBar target = bar;
                bar.Button.Click += delegate { Optimize(target); };
                host.Tips.SetToolTip(bar.Button, bar.Ssd ? "Retrim this SSD with Windows' defrag /L (needs admin)" : "Optimize this hard disk with Windows' defrag /O (needs admin)");
            }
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
        bigHeading.Text = "Big folders";
        Heading(bigHeading);
        scan.Outline = true;
        scan.Text = "Scan...";
        scan.Font = Theme.Small;
        scan.Height = Theme.S(28);
        scan.Width = Theme.S(84);
        scan.Click += delegate { if (scanner != null) current.Cancel = true; else ScanMenu(); };
        up.Outline = true;
        up.Text = "Up";
        up.Font = Theme.Small;
        up.Size = new Size(Theme.S(52), Theme.S(28));
        up.Visible = false;
        up.Click += delegate { if (shown != null) Show(System.IO.Path.GetDirectoryName(shown.TrimEnd('\\')) ?? current.Root); };
        where.AutoSize = false;
        where.AutoEllipsis = true;
        where.Font = Theme.Small;
        where.TextAlign = ContentAlignment.MiddleLeft;
        where.Text = "Find what takes space: pick a drive or your profile.";
        scroll.Controls.Add(scan);
        scroll.Controls.Add(up);
        scroll.Controls.Add(where);
        sysHeading.Text = "System files";
        Heading(sysHeading);
        toRigging.Outline = true;
        toRigging.Text = "Hibernation settings";
        toRigging.Font = Theme.Small;
        toRigging.Height = Theme.S(28);
        toRigging.Width = TextRenderer.MeasureText(toRigging.Text, toRigging.Font).Width + Theme.S(26);
        toRigging.Click += delegate { IDeck r = Decks.Find("rigging"); if (r != null) Host.Open(r); };
        scroll.Controls.Add(toRigging);
        foreach (GlanceLine l in SystemFiles.Read()) { var row = new GlanceRow(l); sysRows.Add(row); scroll.Controls.Add(row); }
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
            Post((Action)(() =>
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

    void Optimize(DriveBar bar)
    {
        if (busy) return;
        busy = true; changing = "A drive is being optimized."; Changed();
        bar.Button.Enabled = false;
        string letter = bar.Drive.Name.Substring(0, 1);
        bar.Note = (bar.Ssd ? "Retrimming " : "Optimizing ") + letter + ":...";
        bar.NoteBad = false;
        bar.Invalidate();
        var t = new Thread(() =>
        {
            var ctx = new CleanContext { Survey = false };
            ctx.Values["Drive"] = letter;
            var res = new CleanResult { Id = "hull.retrim" };
            try { Runner.RunOne(new DriveOptimize(), ctx, res); }
            catch (Exception ex) { res.Error = ex.Message; }
            Post((Action)(() =>
            {
                busy = false; changing = null; Changed();
                bar.Button.Enabled = true;
                if (res.NeedsAdmin) { bar.Note = Helper.Declined ? "Admin was declined, so nothing ran." : "Optimizing needs admin."; bar.NoteBad = true; }
                else if (res.Error != null) { bar.Note = res.Error; bar.NoteBad = true; }
                else { bar.Note = (bar.Ssd ? "Retrimmed " : "Optimized ") + DateTime.Now.ToString("HH:mm") + "."; bar.NoteBad = false; }
                Logbook.Write("hull.retrim", res.Error != null ? "failed" : res.NeedsAdmin ? "skipped (admin)" : "ok " + (bar.Ssd ? "retrim" : "optimize"));
                bar.Invalidate();
            }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    void ScanMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new ThemedRenderer(), Font = Theme.Ui, ShowImageMargin = false };
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        menu.Items.Add("Your profile", null, delegate { StartScan(profile); });
        foreach (DriveBar d in bars)
        {
            string root = d.Drive.Name;
            if (d.Drive.DriveType == DriveType.Fixed || d.Drive.DriveType == DriveType.Removable)
                menu.Items.Add("Drive " + root.TrimEnd('\\'), null, delegate { StartScan(root); });
        }
        menu.Closed += delegate { Post((Action)(() => menu.Dispose())); };
        menu.Show(scan, new Point(0, scan.Height));
    }

    void StartScan(string root)
    {
        if (scanner != null) return;
        var s = new FolderScan(root);
        current = s;
        scan.Text = "Stop";
        where.Text = "Scanning " + root + "...";
        s.Progress = text => Post((Action)(() => { where.Text = "Scanning " + root + ": " + text; }));
        scanner = new Thread(() =>
        {
            long total = 0;
            bool stopped = false;
            try { total = s.Run(); }
            catch (OperationCanceledException) { stopped = true; }
            Post((Action)(() =>
            {
                scanner = null;
                scan.Text = "Scan...";
                if (stopped) { where.Text = "Scan stopped."; current = null; ClearRows(); return; }
                Logbook.Write("hull.big-folders", "scanned " + s.FileCount + " files");
                Show(s.Root);
            }));
        }, 16 * 1024 * 1024);   // deep folder trees recurse; give the walk room
        scanner.IsBackground = true;
        scanner.Start();
    }

    void ClearRows()
    {
        foreach (FolderRow r in folderRows) { scroll.Controls.Remove(r); r.Dispose(); }
        folderRows.Clear();
    }

    // Lists the largest folders inside dir (rescanning it if the first scan did not go that deep).
    void Show(string dir)
    {
        if (current == null) return;
        string key = current.Sizes.ContainsKey(dir) ? dir : dir.TrimEnd('\\');
        if (!current.Sizes.ContainsKey(key)) { current = null; StartScan(dir); return; }
        shown = key;
        ClearRows();
        long total = current.Sizes[key];
        foreach (KeyValuePair<string, long> kv in current.Children(key))
        {
            if (folderRows.Count >= 20) break;
            var row = new FolderRow(kv.Key, kv.Value, total);
            string path = kv.Key;
            row.Click += delegate { Show(path); };
            row.Open.Click += delegate
            {
                try { System.Diagnostics.Process.Start(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + path + "\""); }
                catch { }
            };
            folderRows.Add(row);
            scroll.Controls.Add(row);
        }
        long files;
        current.Files.TryGetValue(key, out files);
        bool isRoot = string.Equals(key.TrimEnd('\\'), current.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        up.Visible = !isRoot;
        where.Text = key + ": " + Format.Bytes(total) + (folderRows.Count == 0 ? ", no folders inside" : "") +
            (current.Denied > 0 && isRoot ? "  (" + current.Denied.ToString("N0") + " folders could not be read)" : "");
        LayoutAll();
        ApplyTheme();
    }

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
            Post((Action)(() =>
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
        y += Theme.S(8);
        sysHeading.SetBounds(Theme.S(16), y, w - Theme.S(48) - toRigging.Width, Theme.S(30));
        toRigging.Location = new Point(w - Theme.S(30) - toRigging.Width, y + Theme.S(4));
        y += Theme.S(34);
        foreach (GlanceRow r in sysRows) { r.SetBounds(0, y, w, r.Height); y += r.Height; }
        y += Theme.S(8);
        bigHeading.SetBounds(Theme.S(16), y, w - Theme.S(48) - scan.Width, Theme.S(30));
        scan.Location = new Point(w - Theme.S(30) - scan.Width, y + Theme.S(4));
        y += Theme.S(34);
        up.Location = new Point(Theme.S(16), y);
        where.SetBounds(up.Visible ? up.Right + Theme.S(10) : Theme.S(16), y, w - Theme.S(60) - (up.Visible ? up.Width : 0), Theme.S(28));
        y += Theme.S(34);
        foreach (FolderRow r in folderRows) { r.SetBounds(0, y, w, r.Height); y += r.Height; }
        LayoutMore(y, w);
    }
}
