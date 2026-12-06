// Rigging deck: the settings and background parts that keep Windows recording or running.
// "Stop recording" switches: each reads its state as the signed-in user, changes it through the admin
// helper, and keeps the values from before the change in HKCU\Software\Bosun\Undo so "Turn back on"
// restores exactly what was there.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// A Windows setting that records usage. Runs as a Cleaner so the admin helper can carry it:
// survey = read the state; clean with TurnOn = 0/1 = change it.
abstract class Switch : Cleaner
{
    public override string Group { get { return "Stop recording"; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }
    public override bool DefaultOn { get { return false; } }

    public static readonly CleanOption TurnOn = new CleanOption("TurnOn", "Turn on", false);
    public override CleanOption[] Options { get { return new[] { TurnOn }; } }

    // True while Windows records. Must work without admin.
    public abstract bool IsOn();
    // A short line about the current state, or null.
    public virtual string StateNote() { return null; }
    // Values saved before turning off (name -> value, "-" = not set). Read without admin.
    public virtual Dictionary<string, string> Snapshot() { return new Dictionary<string, string>(); }
    protected abstract void TurnOff(CleanContext ctx, CleanResult r);
    // saved: the snapshot from before, already checked by Accept; empty means use Windows defaults.
    protected abstract void TurnBackOn(Dictionary<string, string> saved, CleanContext ctx, CleanResult r);

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (ctx.Survey) { r.Items = IsOn() ? 1 : 0; return; }
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        var saved = new Dictionary<string, string>();
        foreach (KeyValuePair<string, string> v in ctx.Values) if (Accept(v.Key, v.Value)) saved[v.Key] = v.Value;
        if (ctx.Option(TurnOn.Key, false)) TurnBackOn(saved, ctx, r);
        else TurnOff(ctx, r);
        r.Items = IsOn() ? 1 : 0;
    }

    protected static int? Dword(string key, string name)
    {
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(key))
            {
                object v = k != null ? k.GetValue(name) : null;
                return v is int ? (int?)(int)v : null;
            }
        }
        catch { return null; }
    }

    protected static void SetDword(string key, string name, int value)
    {
        using (RegistryKey k = Registry.LocalMachine.CreateSubKey(key)) k.SetValue(name, value, RegistryValueKind.DWord);
    }

    protected static void Restore(string key, string name, string saved, int fallback)
    {
        int v;
        if (saved == "-") { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(key, true)) if (k != null) k.DeleteValue(name, false); }
        else if (saved != null && int.TryParse(saved, out v)) SetDword(key, name, v);
        else SetDword(key, name, fallback);
    }

    protected static string Saved(int? v) { return v.HasValue ? v.Value.ToString() : "-"; }

    // A saved value is only taken back if it is one this switch could have saved.
    protected static bool InRange(string value, int lo, int hi)
    {
        if (value == "-") return true;
        int v;
        return int.TryParse(value, out v) && v >= lo && v <= hi && v.ToString() == value;
    }
}

static class Switches
{
    public static readonly Switch[] All =
    {
        new PrefetchSwitch(),
        new FastStartupSwitch(),
        new HibernationSwitch(),
    };

    public static Switch Find(string id)
    {
        foreach (Switch s in All) if (s.Id == id) return s;
        return null;
    }
}

class PrefetchSwitch : Switch
{
    const string Key = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters";
    const string SysMain = @"SYSTEM\CurrentControlSet\Services\SysMain";

    public override string Id { get { return "rigging.disable-prefetch"; } }
    public override string Name { get { return "Prefetch and SysMain"; } }
    public override string Touches { get { return "Windows records which programs start and when, to load them faster"; } }
    public override string Warning { get { return "With it off, programs may take a little longer to start."; } }
    public override Risk Risk { get { return Risk.Medium; } }
    public override string[] Details
    {
        get { return new[] { @"HKLM\" + Key + ": EnablePrefetcher, EnableSuperfetch", "SysMain service: start type" }; }
    }

    public override bool IsOn()
    {
        int? p = Dword(Key, "EnablePrefetcher");
        return !p.HasValue || p.Value != 0;
    }

    public override string StateNote()
    {
        int? start = Dword(SysMain, "Start");
        return start == 4 ? "SysMain service: disabled" : "SysMain service: " + (start == 3 ? "manual" : "automatic");
    }

    public override Dictionary<string, string> Snapshot()
    {
        return new Dictionary<string, string>
        {
            { "EnablePrefetcher", Saved(Dword(Key, "EnablePrefetcher")) },
            { "EnableSuperfetch", Saved(Dword(Key, "EnableSuperfetch")) },
            { "SysMainStart", Saved(Dword(SysMain, "Start")) },
        };
    }

    public override bool Accept(string key, string value)
    {
        if (key == "EnablePrefetcher" || key == "EnableSuperfetch") return InRange(value, 0, 3);
        if (key == "SysMainStart") return InRange(value, 2, 4);
        return false;
    }

    protected override void TurnOff(CleanContext ctx, CleanResult r)
    {
        SetDword(Key, "EnablePrefetcher", 0);
        SetDword(Key, "EnableSuperfetch", 0);
        string o;
        Tool.Run("sc.exe", "stop SysMain", 30000, out o);
        if (Tool.Run("sc.exe", "config SysMain start= disabled", 30000, out o) != 0) r.Note("The SysMain service could not be disabled.");
    }

    protected override void TurnBackOn(Dictionary<string, string> saved, CleanContext ctx, CleanResult r)
    {
        string v;
        Restore(Key, "EnablePrefetcher", saved.TryGetValue("EnablePrefetcher", out v) ? v : null, 3);
        if (saved.TryGetValue("EnableSuperfetch", out v)) Restore(Key, "EnableSuperfetch", v, 3);
        else { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(Key, true)) if (k != null) k.DeleteValue("EnableSuperfetch", false); }
        string start = saved.TryGetValue("SysMainStart", out v) && v != "-" ? v : "2";
        string mode = start == "4" ? "disabled" : start == "3" ? "demand" : "auto";
        string o;
        if (Tool.Run("sc.exe", "config SysMain start= " + mode, 30000, out o) != 0) r.Note("The SysMain service could not be set back.");
        if (mode == "auto") Tool.Run("sc.exe", "start SysMain", 30000, out o);
    }
}

class FastStartupSwitch : Switch
{
    const string Key = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";

    public override string Id { get { return "rigging.disable-fast-startup"; } }
    public override string Name { get { return "Fast Startup"; } }
    public override string Touches { get { return "Shutting down saves the running Windows session to disk, to start faster next time"; } }
    public override string Warning { get { return "With it off, every start is a clean cold boot and takes a little longer."; } }
    public override Risk Risk { get { return Risk.Medium; } }
    public override string[] Details { get { return new[] { @"HKLM\" + Key + ": HiberbootEnabled" }; } }

    public override bool IsOn()
    {
        int? v = Dword(Key, "HiberbootEnabled");
        return v.HasValue && v.Value != 0 && HibernationOn();
    }

    public override string StateNote()
    {
        return HibernationOn() ? null : "Off while hibernation is off.";
    }

    public override Dictionary<string, string> Snapshot()
    {
        return new Dictionary<string, string> { { "HiberbootEnabled", Saved(Dword(Key, "HiberbootEnabled")) } };
    }

    public override bool Accept(string key, string value) { return key == "HiberbootEnabled" && InRange(value, 0, 1); }

    // Fast Startup is a kind of hibernation; with hibernation off it does nothing.
    static bool HibernationOn()
    {
        int? v = Dword(@"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
        return !v.HasValue || v.Value != 0;
    }

    protected override void TurnOff(CleanContext ctx, CleanResult r) { SetDword(Key, "HiberbootEnabled", 0); }

    protected override void TurnBackOn(Dictionary<string, string> saved, CleanContext ctx, CleanResult r)
    {
        string v;
        Restore(Key, "HiberbootEnabled", saved.TryGetValue("HiberbootEnabled", out v) ? v : null, 1);
        if (!HibernationOn()) r.Note("Fast Startup also needs hibernation, which is off.");
    }
}

class HibernationSwitch : Switch
{
    const string Key = @"SYSTEM\CurrentControlSet\Control\Power";

    public override string Id { get { return "rigging.disable-hibernation"; } }
    public override string Name { get { return "Hibernation"; } }
    public override string Touches { get { return "Windows keeps hiberfil.sys, a copy of memory, on the system drive"; } }
    public override string Warning { get { return "Turning it off also turns off Fast Startup and frees the space hiberfil.sys used."; } }
    public override Risk Risk { get { return Risk.Medium; } }
    public override string[] Details { get { return new[] { "powercfg /hibernate off, and on to turn it back on", @"HKLM\" + Key + ": HibernateEnabled" }; } }

    public static bool Enabled()
    {
        int? v = Dword(Key, "HibernateEnabled");
        return !v.HasValue || v.Value != 0;
    }

    public override bool IsOn() { return Enabled(); }

    public override string StateNote()
    {
        if (!Enabled()) return null;
        try
        {
            var f = new FileInfo(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory), "hiberfil.sys"));
            if (f.Exists) return "hiberfil.sys uses " + Format.Bytes(f.Length) + ".";
        }
        catch { }
        return null;
    }

    // powercfg's own first line, e.g. "Hibernation failed with the following error: The request is not supported."
    static string Reason(string output, string fallback)
    {
        foreach (string line in (output ?? "").Split('\n'))
            if (line.Trim().Length > 0) return line.Trim();
        return fallback;
    }

    protected override void TurnOff(CleanContext ctx, CleanResult r)
    {
        string o;
        if (Tool.Run("powercfg.exe", "/hibernate off", 60000, out o) != 0) r.Error = Reason(o, "powercfg could not turn hibernation off.");
    }

    protected override void TurnBackOn(Dictionary<string, string> saved, CleanContext ctx, CleanResult r)
    {
        string o;
        if (Tool.Run("powercfg.exe", "/hibernate on", 60000, out o) != 0) r.Error = Reason(o, "powercfg could not turn hibernation on.");
    }
}

class RiggingDeck : IDeck
{
    public string Id { get { return "rigging"; } }
    public string Title { get { return "Rigging"; } }
    public string Glyph { get { return Theme.GlyphRigging; } }
    public DeckPage CreatePage(MainForm host) { return new RiggingPage(host); }

    public string Status(out bool warm)
    {
        warm = false;
        int on = 0;
        foreach (Switch s in Switches.All) if (s.IsOn()) on++;
        return on == 0 ? "Nothing is recording" : on + " of " + Switches.All.Length + " still recording";
    }
}

// One switch: name, what it records, its state, and a button that flips it.
class SwitchRow : Control
{
    public readonly Switch S;
    public readonly FlatButton Button = new FlatButton();
    public bool On;
    public string Busy, Message;
    bool messageBad;

    public SwitchRow(Switch s)
    {
        S = s;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Button.Outline = true;
        Button.Height = Theme.S(34);
        Controls.Add(Button);
        Height = Theme.S(108);
        Read();
    }

    public void Read()
    {
        On = S.IsOn();
        Button.Text = On ? "Stop recording" : "Turn back on";
        Button.Width = TextRenderer.MeasureText(Button.Text, Button.Font).Width + Theme.S(32);
        Button.AccessibleName = Button.Text + ": " + S.Name;
        LayoutButton();
        Invalidate();
    }

    public void SetMessage(string text, bool bad) { Message = text; messageBad = bad; Busy = null; Invalidate(); }

    void LayoutButton() { Button.Location = new Point(Width - Theme.S(30) - Button.Width, Theme.S(16)); }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutButton(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new RectangleF(Theme.S(14) + 0.5f, Theme.S(3) + 0.5f, Width - Theme.S(28) - 1, Height - Theme.S(6) - 1);
        Theme.FillRound(g, Theme.Surface, card, Theme.S(8));
        Theme.DrawRound(g, Theme.Border, card, Theme.S(8), 1f);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        var measure = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        int x = (int)card.X + Theme.S(16), right = Button.Left - Theme.S(14);

        Size ns = TextRenderer.MeasureText(g, S.Name, Theme.UiSemibold, Size.Empty, measure);
        TextRenderer.DrawText(g, S.Name, Theme.UiSemibold, new Rectangle(x, (int)card.Y + Theme.S(12), ns.Width + Theme.S(2), Theme.S(22)), Theme.Text, flags | TextFormatFlags.VerticalCenter);
        string state = Busy ?? (On ? "Recording" : "Stopped");
        Size ss = TextRenderer.MeasureText(g, state, Theme.SmallSemibold, Size.Empty, measure);
        var chip = new Rectangle(x + ns.Width + Theme.S(10), (int)card.Y + Theme.S(13), ss.Width + Theme.S(16), Theme.S(20));
        Theme.FillRound(g, Busy != null ? Theme.ChipBg : On ? Theme.WarmSoft : Theme.OkSoft, chip, chip.Height / 2f);
        TextRenderer.DrawText(g, state, Theme.SmallSemibold, chip, Busy != null ? Theme.Muted : On ? Theme.WarmText : Theme.OkText,
            flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, Theme.GlyphShield, Theme.Icons, new Rectangle(chip.Right + Theme.S(6), chip.Top, Theme.S(20), chip.Height), Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        int y = (int)card.Y + Theme.S(38);
        TextRenderer.DrawText(g, S.Touches, Theme.Small, new Rectangle(x, y, right - x, Theme.S(18)), Theme.Muted, flags);
        y += Theme.S(20);
        string extra = Message ?? S.StateNote() ?? S.Warning;
        Color ec = Message != null ? (messageBad ? Theme.Error : Theme.OkText) : S.StateNote() != null ? Theme.Muted : Theme.WarmText;
        if (extra != null) TextRenderer.DrawText(g, extra, Theme.Small, new Rectangle(x, y, (int)card.Right - x - Theme.S(16), Theme.S(18)), ec, flags);
        y += Theme.S(20);
        if (Message == null && S.StateNote() != null && S.Warning != null)
            TextRenderer.DrawText(g, S.Warning, Theme.Small, new Rectangle(x, y, (int)card.Right - x - Theme.S(16), Theme.S(18)), Theme.WarmText, flags);
    }
}

class RiggingPage : DeckPage
{
    readonly Panel scroll = new Panel();
    readonly Label heading = new Label();
    readonly List<SwitchRow> rows = new List<SwitchRow>();
    readonly Label startHeading = new Label();
    readonly FlatButton delays = new FlatButton();
    Dictionary<string, string> delayText;
    readonly List<GlanceSection> glances = new List<GlanceSection>();
    readonly Label schedHeading = new Label();
    readonly FlatButton newSched = new FlatButton();
    readonly List<ScheduleRow> schedRows = new List<ScheduleRow>();
    readonly List<StartupRow> startRows = new List<StartupRow>();
    string startKeys = "";
    bool busy;
    string changing;

    public override string BusyWith { get { return changing; } }

    public RiggingPage(MainForm host) : base(host)
    {
        scroll.Dock = DockStyle.Fill;
        scroll.AutoScroll = true;
        scroll.Resize += delegate { LayoutRows(); };
        heading.Text = "Stop recording";
        heading.Font = Theme.SmallSemibold;
        heading.TextAlign = ContentAlignment.BottomLeft;
        schedHeading.Text = "Schedules";
        schedHeading.Font = Theme.SmallSemibold;
        schedHeading.TextAlign = ContentAlignment.BottomLeft;
        scroll.Controls.Add(schedHeading);
        newSched.Outline = true;
        newSched.Text = "New schedule";
        newSched.Font = Theme.Small;
        newSched.Height = Theme.S(28);
        newSched.Width = TextRenderer.MeasureText(newSched.Text, newSched.Font).Width + Theme.S(26);
        newSched.Click += delegate { EditSchedule(null); };
        host.Tips.SetToolTip(newSched, "Run steps such as clean, restore point and shut down, once or on a repeat");
        scroll.Controls.Add(newSched);
        BuildSchedules();
        scroll.Controls.Add(heading);
        foreach (Switch s in Switches.All)
        {
            var row = new SwitchRow(s);
            SwitchRow r = row;
            row.Button.Click += delegate { Flip(r); };
            rows.Add(row);
            scroll.Controls.Add(row);
        }
        startHeading.Text = "Starts with Windows";
        startHeading.Font = Theme.SmallSemibold;
        startHeading.TextAlign = ContentAlignment.BottomLeft;
        scroll.Controls.Add(startHeading);
        delays.Outline = true;
        delays.Text = "Show startup delays";
        delays.Font = Theme.Small;
        delays.Height = Theme.S(28);
        delays.Width = TextRenderer.MeasureText(delays.Text, delays.Font).Width + Theme.S(26);
        delays.Click += delegate { ReadDelays(); };
        host.Tips.SetToolTip(delays, "How much each program slowed the last starts, from Windows' own records (needs admin)");
        scroll.Controls.Add(delays);
        AddGlance(new GlanceSection("Services that start automatically", "none besides Windows' own", Glances.Services, host.Tips,
            "Services set to start automatically that are not Microsoft's. Read only."));
        AddGlance(new GlanceSection("Scheduled tasks", "none besides Windows' own", Glances.Tasks, host.Tips,
            "Scheduled tasks that are not Microsoft's, with their next run. Read only."));
        BuildStartup();
        Controls.Add(scroll);
    }

    // Rebuilds the startup rows when the set of entries changed (e.g. a program was installed).
    void BuildStartup()
    {
        List<StartupItem> items = StartupItems.List();
        var keys = new StringBuilder();
        foreach (StartupItem it in items) keys.Append(it.Key).Append(it.Enabled ? "+" : "-").Append('\n');
        if (keys.ToString() == startKeys) return;
        startKeys = keys.ToString();
        foreach (StartupRow r in startRows) { scroll.Controls.Remove(r); r.Dispose(); }
        startRows.Clear();
        foreach (StartupItem it in items)
        {
            var row = new StartupRow(it);
            StartupRow r = row;
            string d;
            if (delayText != null && delayText.TryGetValue(it.Program ?? "", out d)) row.Delay = d;
            row.Button.Click += delegate { FlipStartup(r); };
            startRows.Add(row);
            scroll.Controls.Add(row);
        }
        LayoutRows();
    }

    void BuildSchedules()
    {
        foreach (ScheduleRow r in schedRows) { scroll.Controls.Remove(r); r.Dispose(); }
        schedRows.Clear();
        foreach (Schedule s in Schedules.Load())
        {
            var row = new ScheduleRow(s);
            ScheduleRow r = row;
            row.Edit.Click += delegate { EditSchedule(r.S); };
            row.RunNow.Click += delegate { ScheduleOp(r, "run"); };
            row.Remove.Click += delegate
            {
                if (ConfirmDialog.Ask(Host, "Delete " + r.S.Name + "?", new[] { "The schedule and its task in Task Scheduler are removed." }, "Delete")) ScheduleOp(r, "delete");
            };
            schedRows.Add(row);
            scroll.Controls.Add(row);
        }
        schedHeading.Text = schedRows.Count == 0 ? "Schedules: none yet" : "Schedules (" + schedRows.Count + ")";
        LayoutRows();
    }

    void EditSchedule(Schedule existing)
    {
        if (busy) return;
        Schedule s;
        using (var ed = new ScheduleEditor(existing))
        {
            if (ed.ShowDialog(Host) != DialogResult.OK) return;
            s = ed.Result;
        }
        busy = true; changing = "A schedule is being saved."; Changed();
        newSched.Enabled = false;
        newSched.Text = "Saving...";
        var t = new Thread(() =>
        {
            string why = ScheduleTask.Do("save", s);
            Post((Action)(() =>
            {
                busy = false; changing = null; Changed();
                newSched.Enabled = true;
                newSched.Text = "New schedule";
                if (why != null) { ConfirmDialog.Ask(Host, "The schedule was not saved", new[] { why }, "OK"); return; }
                List<Schedule> all = Schedules.Load();
                all.RemoveAll(x => string.Equals(x.Name, s.Name, StringComparison.OrdinalIgnoreCase));
                all.Add(s);
                try { Schedules.Store(all); } catch { }
                Logbook.Write("rigging.schedule", "saved, " + s.Steps.Count + " steps");
                BuildSchedules();
            }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    void ScheduleOp(ScheduleRow row, string op)
    {
        if (busy) return;
        busy = true; changing = "A schedule is being changed."; Changed();
        row.Message = op == "run" ? "Starting..." : "Deleting...";
        row.MessageBad = false;
        row.Invalidate();
        Schedule s = row.S;
        var t = new Thread(() =>
        {
            string why = ScheduleTask.Do(op, s);
            Post((Action)(() =>
            {
                busy = false; changing = null; Changed();
                if (op == "delete" && (why == null || why.Contains("cannot find")))
                {
                    List<Schedule> all = Schedules.Load();
                    all.RemoveAll(x => string.Equals(x.Name, s.Name, StringComparison.OrdinalIgnoreCase));
                    try { Schedules.Store(all); } catch { }
                    Logbook.Write("rigging.schedule", "deleted");
                    BuildSchedules();
                    return;
                }
                row.Message = why ?? (op == "run" ? "Started. It runs in the background; the result shows here." : "Done.");
                row.MessageBad = why != null;
                row.Refresh2();
            }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    void AddGlance(GlanceSection g)
    {
        glances.Add(g);
        scroll.Controls.Add(g.Heading);
        scroll.Controls.Add(g.Show);
        GlanceSection sec = g;
        g.Show.Click += delegate { LoadGlance(sec); };
    }

    void LoadGlance(GlanceSection g)
    {
        if (busy) return;
        busy = true;
        g.Show.Enabled = false;
        g.Show.Text = "Reading...";
        var t = new Thread(() =>
        {
            // Lines are read here, off the UI thread; rows are controls, so they are made on it.
            var data = new List<GlanceLine>();
            string error = null;
            try { data = g.Read(); } catch (Exception ex) { error = ex.Message; }
            Post((Action)(() =>
            {
                busy = false;
                g.Show.Enabled = true;
                foreach (GlanceRow r in g.Rows) { scroll.Controls.Remove(r); r.Dispose(); }
                g.Rows.Clear();
                foreach (GlanceLine l in data) { var r = new GlanceRow(l); g.Rows.Add(r); scroll.Controls.Add(r); }
                g.SetCount(data.Count, error);
                LayoutRows();
            }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    // Fills each row's delay from the Diagnostics-Performance log, read through the admin helper.
    void ReadDelays()
    {
        if (busy) return;
        busy = true;
        delays.Enabled = false;
        var t = new Thread(() =>
        {
            var ctx = new CleanContext { Survey = true };
            var res = new CleanResult { Id = "rigging.startup-impact" };
            try { Runner.RunOne(new StartupDelays(), ctx, res); }
            catch (Exception ex) { res.Error = ex.Message; }
            Post((Action)(() =>
            {
                busy = false;
                delays.Enabled = true;
                if (res.Error != null || res.NeedsAdmin)
                {
                    delays.Text = res.NeedsAdmin ? "Needs admin" : "Could not read";
                    return;
                }
                delayText = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string n in res.Notes)
                {
                    string[] p = n.Split('|');
                    long total, slow;
                    if (p.Length < 4 || !long.TryParse(p[1], out total) || !long.TryParse(p[2], out slow)) continue;
                    delayText[p[0]] = "slowed a start by " + (slow / 1000.0).ToString("0.0") + " s (" + p[3] + ")";
                }
                int matched = 0;
                foreach (StartupRow r in startRows)
                {
                    string d;
                    r.Delay = delayText.TryGetValue(r.Item.Program ?? "", out d) ? d : null;
                    if (r.Delay != null) matched++;
                    r.Invalidate();
                }
                delays.Text = matched == 0 ? "No delays recorded" : matched + " slowed the boot";
            }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    void FlipStartup(StartupRow row)
    {
        if (busy) return;
        StartupItem it = row.Item;
        bool on = !it.Enabled;
        if (!it.Machine)
        {
            try
            {
                StartupItems.SetEnabled(Registry.CurrentUser, it.Source, it.Name, on);
                it.Enabled = on;
                row.Message = on ? "Turned on: starts with Windows next time." : "Turned off: it will not start with Windows.";
                row.MessageBad = false;
            }
            catch (Exception ex) { row.Message = "Failed: " + ex.Message; row.MessageBad = true; }
            Logbook.Write("rigging.startup", (on ? "on" : "off") + " 1 item");
            row.Sync();
            startKeys = "";
            return;
        }
        busy = true; changing = "A startup entry is being changed."; Changed();
        row.Button.Enabled = false;
        var t = new Thread(() =>
        {
            var ctx = new CleanContext { Survey = false };
            ctx.Options[StartupMachineSwitch.On.Key] = on;
            ctx.Values["Entry"] = StartupMachineSwitch.Encode(it);
            var res = new CleanResult { Id = "rigging.startup-machine" };
            try { Runner.RunOne(new StartupMachineSwitch(), ctx, res); }
            catch (Exception ex) { res.Error = ex.Message; }
            Post((Action)(() =>
            {
                busy = false; changing = null; Changed();
                row.Button.Enabled = true;
                if (res.Error != null) { row.Message = "Failed: " + res.Error; row.MessageBad = true; }
                else if (res.NeedsAdmin) { row.Message = Helper.Declined ? "Admin was declined, so nothing changed." : "This needs admin; nothing changed."; row.MessageBad = true; }
                else { it.Enabled = on; row.Message = on ? "Turned on for all users." : "Turned off for all users."; row.MessageBad = false; }
                Logbook.Write("rigging.startup", res.Error != null ? "failed" : res.NeedsAdmin ? "skipped (admin)" : (on ? "on" : "off") + " 1 item (all users)");
                row.Sync();
                startKeys = "";
            }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    public override void FocusFirst() { if (rows.Count > 0) rows[0].Button.Focus(); }

    public override void Reload()
    {
        if (busy) return;
        foreach (SwitchRow r in rows) r.Read();
        foreach (ScheduleRow r in schedRows) r.Refresh2();
        BuildStartup();
    }

    public override void ApplyTheme()
    {
        base.ApplyTheme();
        scroll.BackColor = Theme.Bg;
        heading.ForeColor = Theme.Muted;
        startHeading.ForeColor = Theme.Muted;
        schedHeading.ForeColor = Theme.Muted;
        foreach (GlanceSection g in glances) g.Heading.ForeColor = Theme.Muted;
    }

    public override void ApplyChrome()
    {
        if (scroll.IsHandleCreated) Native.SetWindowTheme(scroll.Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
    }

    void LayoutRows()
    {
        int y = scroll.AutoScrollPosition.Y + Theme.S(6), w = scroll.ClientSize.Width;
        schedHeading.SetBounds(Theme.S(16), y, w - Theme.S(48) - newSched.Width, Theme.S(30));
        newSched.Location = new Point(w - Theme.S(30) - newSched.Width, y + Theme.S(4));
        y += Theme.S(34);
        foreach (ScheduleRow r in schedRows) { r.SetBounds(0, y, w, r.Height); y += r.Height; }
        y += Theme.S(8);
        heading.SetBounds(Theme.S(16), y, w - Theme.S(32), Theme.S(30));
        y += Theme.S(34);
        foreach (SwitchRow r in rows) { r.SetBounds(0, y, w, r.Height); y += r.Height; }
        y += Theme.S(8);
        startHeading.SetBounds(Theme.S(16), y, w - Theme.S(48) - delays.Width, Theme.S(30));
        delays.Location = new Point(w - Theme.S(30) - delays.Width, y + Theme.S(4));
        startHeading.Text = "Starts with Windows" + (startRows.Count > 0 ? " (" + startRows.Count + ")" : ": nothing");
        y += Theme.S(34);
        foreach (StartupRow r in startRows) { r.SetBounds(0, y, w, r.Height); y += r.Height; }
        foreach (GlanceSection g in glances)
        {
            y += Theme.S(8);
            g.Heading.SetBounds(Theme.S(16), y, w - Theme.S(48) - g.Show.Width, Theme.S(30));
            g.Show.Location = new Point(w - Theme.S(30) - g.Show.Width, y + Theme.S(4));
            y += Theme.S(34);
            foreach (GlanceRow r in g.Rows) { r.SetBounds(0, y, w, r.Height); y += r.Height; }
        }
    }

    void Flip(SwitchRow row)
    {
        if (busy) return;
        Switch s = row.S;
        bool turnOn = !row.On;
        if (!turnOn)
        {
            var lines = new List<string> { s.Touches + "." };
            if (s.Warning != null) lines.Add(s.Warning);
            lines.Add("Bosun keeps the current settings, so Turn back on restores them.");
            if (!ConfirmDialog.Ask(Host, "Stop " + s.Name + "?", lines.ToArray(), "Stop recording")) return;
        }

        // Values from before, saved here in the owner's own hive, never in the admin copy's.
        var values = new Dictionary<string, string>();
        string undoKey = Settings.Key + @"\Undo\" + s.Id;
        if (turnOn)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(undoKey))
                if (k != null) foreach (string n in k.GetValueNames()) { string v = k.GetValue(n) as string; if (v != null) values[n] = v; }
        }
        else
        {
            try
            {
                Dictionary<string, string> snap = s.Snapshot();
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(undoKey))
                    foreach (KeyValuePair<string, string> v in snap) k.SetValue(v.Key, v.Value, RegistryValueKind.String);
            }
            catch { }
        }

        busy = true; changing = "A setting is being changed."; Changed();
        row.Busy = turnOn ? "Turning on..." : "Stopping...";
        row.Button.Enabled = false;
        row.Invalidate();
        var t = new Thread(() =>
        {
            var ctx = new CleanContext { Survey = false };
            ctx.Options[Switch.TurnOn.Key] = turnOn;
            foreach (KeyValuePair<string, string> v in values) ctx.Values[v.Key] = v.Value;
            var res = new CleanResult { Id = s.Id };
            try { Runner.RunOne(s, ctx, res); }
            catch (Exception ex) { res.Error = ex.Message; }
            Post((Action)(() =>
            {
                busy = false; changing = null; Changed();
                row.Button.Enabled = true;
                row.Read();
                Logbook.Write(s.Id, res.Error != null ? "failed" : res.NeedsAdmin ? "skipped (admin)" : row.On ? "on" : "stopped");
                if (res.Error != null) row.SetMessage("Failed: " + res.Error, true);
                else if (res.NeedsAdmin) row.SetMessage(Helper.Declined ? "Admin was declined, so nothing changed." : "This needs admin; nothing changed.", true);
                else row.SetMessage(res.Notes.Count > 0 ? string.Join(" ", res.Notes.ToArray()) : (row.On ? "Turned back on." : "Stopped. Turn back on restores the earlier settings."), res.Notes.Count > 0);
            }));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }
}
