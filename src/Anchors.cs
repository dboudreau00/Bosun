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
    public static readonly Cleaner[] All = { new AnchorDrop() };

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
    bool busy;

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
        Controls.Add(top);
    }

    public override void FocusFirst() { drop.Focus(); }

    public override void ApplyTheme()
    {
        base.ApplyTheme();
        top.BackColor = Theme.Bg;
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
        top.Height = drop.Bottom + Theme.S(16);
    }

    void Drop()
    {
        if (busy) return;
        busy = true;
        drop.Enabled = false;
        result.Text = "Making a restore point...";
        var t = new Thread(() =>
        {
            bool made;
            string line = Anchors.Drop(false, out made);
            BeginInvoke((Action)(() =>
            {
                busy = false;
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

    protected virtual void AfterDrop() { }
}
