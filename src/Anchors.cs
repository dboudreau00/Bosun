// Anchors deck: System Restore points, dropped before changes so they can be undone.
// Bosun creates and lists them; it never deletes one and never changes System Protection.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using System.Threading;
using System.Windows.Forms;

static class Anchors
{
    public static readonly Cleaner[] All = { new AnchorDrop(), new AnchorList() };

    public static Cleaner Find(string id)
    {
        foreach (Cleaner c in All) if (c.Id == id) return c;
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder name, int size);

    // Whether System Protection is on for the system drive. Windows lists protected volumes under
    // SPP\Clients; readable without admin.
    public static bool ProtectionOn()
    {
        try
        {
            var sb = new StringBuilder(64);
            string root = System.IO.Path.GetPathRoot(Environment.SystemDirectory);
            if (!GetVolumeNameForVolumeMountPoint(root, sb, sb.Capacity)) return true;   // unknown: let Windows answer
            string guid = sb.ToString();
            int a = guid.IndexOf('{'), b = guid.IndexOf('}');
            if (a < 0 || b < a) return true;
            guid = guid.Substring(a, b - a + 1);
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SPP\Clients"))
            {
                var list = k != null ? k.GetValue("{09F7EDC5-294E-4180-AF6A-FB0E6A0E9513}") as string[] : null;
                if (list == null) return false;
                foreach (string v in list) if (v.IndexOf(guid, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                return false;
            }
        }
        catch { return true; }
    }

    // The newest restore point's sequence number, or -1. Needs admin.
    public static long Latest()
    {
        long max = -1;
        using (var s = new ManagementObjectSearcher(@"\\.\root\default", "SELECT SequenceNumber FROM SystemRestore"))
            foreach (ManagementObject o in s.Get())
                using (o) max = Math.Max(max, Convert.ToInt64(o["SequenceNumber"]));
        return max;
    }

    // Runs the anchor drop through the admin helper (or here when already admin). Returns a short line for the page.
    public static string Drop(bool beforeClean, out bool made)
    {
        var ctx = new CleanContext { Survey = false };
        ctx.Options[AnchorDrop.BeforeClean.Key] = beforeClean;
        var r = new CleanResult { Id = "anchors.drop" };
        try { Runner.RunOne(Find("anchors.drop"), ctx, r); }
        catch (Exception ex) { r.Error = ex.Message; }
        made = r.Error == null && !r.NeedsAdmin && r.Items > 0;
        Logbook.Write("anchors.drop", made ? "made" : r.Error != null ? "failed" : r.NeedsAdmin ? "skipped (admin)" : "none (daily limit)");
        if (made) Settings.Set("LastAnchor", DateTime.UtcNow.ToString("o"));
        if (r.Error != null) return "No restore point: " + r.Error;
        if (r.NeedsAdmin) return Helper.Declined ? "No restore point: admin was declined." : "No restore point: it needs admin.";
        if (!made) return r.Notes.Count > 0 ? r.Notes[0] : "Windows made no new restore point.";
        return "Restore point made.";
    }
}

class AnchorDrop : Cleaner
{
    public static readonly CleanOption BeforeClean = new CleanOption("BeforeClean", "Before cleaning", false);
    public override string Id { get { return "anchors.drop"; } }
    public override string Name { get { return "Restore point"; } }
    public override string Group { get { return "Anchors"; } }
    public override string Touches { get { return "Creates a System Restore point"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }
    public override CleanOption[] Options { get { return new[] { BeforeClean }; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (ctx.Survey) return;
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        if (!Anchors.ProtectionOn())
        {
            r.Error = "System Protection is off for the system drive. Turn it on in System Properties, System Protection; Bosun does not change it.";
            return;
        }
        ctx.Report("Creating a restore point");
        long before = Anchors.Latest();
        uint rv;
        try
        {
            using (var mc = new ManagementClass(@"\\.\root\default", "SystemRestore", null))
            {
                ManagementBaseObject args = mc.GetMethodParameters("CreateRestorePoint");
                args["Description"] = ctx.Option(BeforeClean.Key, false) ? "Bosun, before cleaning" : "Bosun";
                args["RestorePointType"] = 12u;   // MODIFY_SETTINGS
                args["EventType"] = 100u;         // BEGIN_SYSTEM_CHANGE
                ManagementBaseObject result = mc.InvokeMethod("CreateRestorePoint", args, null);
                rv = Convert.ToUInt32(result["ReturnValue"]);
            }
        }
        catch (ManagementException ex)
        {
            r.Error = "Windows could not make a restore point (" + ex.ErrorCode + ").";
            return;
        }
        if (rv == 1058) { r.Error = "System Protection is off for the system drive. Bosun does not turn it on."; return; }
        if (rv != 0) { r.Error = "Windows returned error " + rv + "."; return; }
        // The new point shows up in the list a moment after the call returns.
        for (int i = 0; i < 20 && Anchors.Latest() <= before; i++) Thread.Sleep(500);
        if (Anchors.Latest() > before) r.Items = 1;
        else r.Note("Windows made no new restore point: it makes at most one a day unless that limit is changed.");
    }
}

// Lists restore points and the space System Restore uses. Read only; needs admin to read.
// Each point comes back as a note "seq|when|type|description"; the space as "space|used|max".
class AnchorList : Cleaner
{
    public override string Id { get { return "anchors.list"; } }
    public override string Name { get { return "Restore points"; } }
    public override string Group { get { return "Anchors"; } }
    public override string Touches { get { return "Lists System Restore points"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }

    static string Clean(object o) { return (Convert.ToString(o) ?? "").Replace("|", "/").Replace("\n", " ").Replace("\r", " ").Trim(); }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        var lines = new List<string>();
        using (var s = new ManagementObjectSearcher(@"\\.\root\default", "SELECT SequenceNumber, CreationTime, RestorePointType, Description FROM SystemRestore"))
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    string when = Clean(o["CreationTime"]);
                    try { when = ManagementDateTimeConverter.ToDateTime(when).ToString("yyyy-MM-dd HH:mm"); } catch { }
                    lines.Add(Convert.ToInt64(o["SequenceNumber"]).ToString("D8") + "|" + when + "|" + Clean(o["RestorePointType"]) + "|" + Clean(o["Description"]));
                }
        lines.Sort();
        lines.Reverse();
        foreach (string l in lines) r.Notes.Add(l);
        r.Items = lines.Count;
        long used = 0, max = 0;
        try
        {
            using (var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT UsedSpace, MaxSpace FROM Win32_ShadowStorage"))
                foreach (ManagementObject o in s.Get())
                    using (o) { used += Convert.ToInt64(o["UsedSpace"]); max += Convert.ToInt64(o["MaxSpace"]); }
        }
        catch { }
        r.Notes.Add("space|" + used + "|" + max);
        r.Bytes = used;
    }
}

class AnchorsDeck : IDeck
{
    public string Id { get { return "anchors"; } }
    public string Title { get { return "Anchors"; } }
    public string Glyph { get { return Theme.GlyphAnchors; } }
    public DeckPage CreatePage(MainForm host) { return new AnchorsPage(host); }

    public string Status(out bool warm)
    {
        warm = false;
        DateTime t;
        string last = Settings.Get("LastAnchor", null);
        if (last != null && DateTime.TryParse(last, null, System.Globalization.DateTimeStyles.RoundtripKind, out t))
            return "Last restore point by Bosun " + Format.Ago(t.ToUniversalTime());
        return "No restore point made with Bosun yet";
    }
}

class AnchorsPage : DeckPage
{
    readonly Panel top = new Panel();
    readonly Label intro = new Label();
    readonly Label result = new Label();
    readonly FlatButton drop = new FlatButton();
    readonly FlatButton show = new FlatButton();
    readonly FlatButton restore = new FlatButton();
    readonly Panel list = new Panel();
    bool busy;
    string changing;

    public override string BusyWith { get { return changing; } }

    public AnchorsPage(MainForm host) : base(host)
    {
        top.Dock = DockStyle.Top;
        top.Height = Theme.S(150);
        intro.Text = "A restore point lets Windows put system files, settings and drivers back the way they were. Your documents are not affected. Bosun makes them and never deletes one.";
        intro.AutoSize = false;
        drop.Primary = true;
        drop.Text = "Make a restore point";
        drop.Height = Theme.S(40);
        drop.Width = TextRenderer.MeasureText(drop.Text, drop.Font).Width + Theme.S(40);
        drop.Click += delegate { Drop(); };
        result.AutoSize = false;
        result.AutoEllipsis = true;
        top.Controls.Add(intro);
        top.Controls.Add(drop);
        top.Controls.Add(result);
        top.Resize += delegate { LayoutTop(); };
        show.Outline = true;
        show.Text = "Show restore points";
        show.Height = Theme.S(34);
        show.Width = TextRenderer.MeasureText(show.Text, show.Font).Width + Theme.S(32);
        show.Click += delegate { List(); };
        host.Tips.SetToolTip(show, "Reading the list needs admin");
        restore.Outline = true;
        restore.Text = "Open System Restore";
        restore.Height = Theme.S(34);
        restore.Width = TextRenderer.MeasureText(restore.Text, restore.Font).Width + Theme.S(32);
        restore.Click += delegate
        {
            try { System.Diagnostics.Process.Start(System.IO.Path.Combine(Environment.SystemDirectory, "rstrui.exe")); }
            catch (Exception ex) { result.Text = "System Restore did not open: " + ex.Message; }
        };
        top.Controls.Add(show);
        top.Controls.Add(restore);
        list.Dock = DockStyle.Fill;
        list.AutoScroll = true;
        Controls.Add(list);
        Controls.Add(top);
        list.BringToFront();
    }

    public override void FocusFirst() { drop.Focus(); }

    public override void ApplyTheme()
    {
        base.ApplyTheme();
        top.BackColor = Theme.Bg;
        list.BackColor = Theme.Bg;
        foreach (Control c in list.Controls) c.ForeColor = c.Tag as string == "muted" ? Theme.Muted : Theme.Text;
        intro.ForeColor = Theme.Muted;
        result.ForeColor = Theme.Text;
    }

    protected virtual void LayoutTop()
    {
        int pad = Theme.S(20), w = top.ClientSize.Width - pad * 2;
        Size s = TextRenderer.MeasureText(intro.Text, intro.Font, new Size(w, 0), TextFormatFlags.WordBreak);
        intro.SetBounds(pad, Theme.S(18), w, s.Height + Theme.S(4));
        drop.Location = new Point(pad, intro.Bottom + Theme.S(14));
        result.SetBounds(drop.Right + Theme.S(16), drop.Top, Math.Max(10, top.ClientSize.Width - drop.Right - Theme.S(36)), drop.Height);
        result.TextAlign = ContentAlignment.MiddleLeft;
        show.Location = new Point(pad, drop.Bottom + Theme.S(18));
        restore.Location = new Point(show.Right + Theme.S(10), show.Top);
        top.Height = show.Bottom + Theme.S(12);
    }

    void Drop()
    {
        if (busy) return;
        busy = true; changing = "A restore point is being made."; Changed();
        drop.Enabled = false;
        result.Text = "Making a restore point...";
        var t = new Thread(() =>
        {
            bool made;
            string line = Anchors.Drop(false, out made);
            Post((Action)(() =>
            {
                busy = false; changing = null; Changed();
                drop.Enabled = true;
                result.Text = line;
                result.ForeColor = made ? Theme.OkText : Theme.Text;
                AfterDrop();
            }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    void AfterDrop() { if (list.Controls.Count > 0) List(); }

    void List()
    {
        if (busy) return;
        busy = true;
        show.Enabled = false;
        var t = new Thread(() =>
        {
            var ctx = new CleanContext { Survey = true };
            var r = new CleanResult { Id = "anchors.list" };
            try { Runner.RunOne(Anchors.Find("anchors.list"), ctx, r); }
            catch (Exception ex) { r.Error = ex.Message; }
            Post((Action)(() => { busy = false; show.Enabled = true; Fill(r); }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    void Fill(CleanResult r)
    {
        list.SuspendLayout();
        foreach (Control c in list.Controls) c.Dispose();
        list.Controls.Clear();
        var lines = new List<string[]>();
        string space = null;
        if (r.Error != null) lines.Add(new[] { "Could not read restore points: " + r.Error });
        else if (r.NeedsAdmin) lines.Add(new[] { Helper.Declined ? "Admin was declined, so the list could not be read." : "Reading the list needs admin." });
        else
        {
            foreach (string n in r.Notes)
            {
                string[] p = n.Split('|');
                if (p.Length == 3 && p[0] == "space")
                {
                    long used, max;
                    if (long.TryParse(p[1], out used) && long.TryParse(p[2], out max) && max > 0)
                        space = "System Restore uses " + Format.Bytes(used) + " of up to " + Format.Bytes(max) + ".";
                }
                else if (p.Length == 4) lines.Add(new[] { p[1], Kind(p[2]), p[3] });
            }
            if (lines.Count == 0) lines.Add(new[] { "There are no restore points." });
        }
        int y = Theme.S(4), pad = Theme.S(20);
        if (space != null) { Add(space, pad, y, true); y += Theme.S(26); }
        foreach (string[] l in lines)
        {
            if (l.Length == 1) { Add(l[0], pad, y, true); y += Theme.S(26); continue; }
            Add(l[0], pad, y, true);
            Add(l[2], pad + Theme.S(130), y, false);
            Add(l[1], pad + Theme.S(130), y + Theme.S(18), true);
            y += Theme.S(44);
        }
        list.ResumeLayout();
        ApplyTheme();
    }

    void Add(string text, int x, int y, bool muted)
    {
        var l = new Label { Text = text, AutoSize = true, Location = new Point(x, y), Font = muted ? Theme.Small : Theme.Ui, Tag = muted ? "muted" : null, UseMnemonic = false };
        list.Controls.Add(l);
    }

    static string Kind(string type)
    {
        switch (type)
        {
            case "0": return "Program installed";
            case "1": return "Program removed";
            case "10": return "Driver installed";
            case "12": return "Settings changed";
            case "13": return "Cancelled change";
            default: return "Restore point";
        }
    }
}
