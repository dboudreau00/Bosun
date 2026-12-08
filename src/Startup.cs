// Rigging: what starts with Windows. On/off uses Windows' own StartupApproved flags, the same ones
// Task Manager's Startup apps page writes, so nothing is deleted and both tools agree.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

class StartupItem
{
    public string Name;      // the Run value name, or the Startup folder file name
    public string Command;   // the command line, or the shortcut's path
    public string Source;    // "Run", "Run32" or "StartupFolder"
    public bool Machine;     // all users (HKLM / common Startup folder): needs admin to change
    public bool Enabled;
    public string Program;   // file name of what it starts, for display
    public string Publisher; // from the program's version info, when it can be found

    public string Key { get { return (Machine ? "M|" : "U|") + Source + "|" + Name; } }
}

static class StartupItems
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Run32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    static string UserFolder { get { return Environment.GetFolderPath(Environment.SpecialFolder.Startup); } }
    static string CommonFolder { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup); } }

    public static List<StartupItem> List()
    {
        var list = new List<StartupItem>();
        FromKey(list, Registry.CurrentUser, Run, "Run", false);
        FromFolder(list, UserFolder, false);
        FromKey(list, Registry.LocalMachine, Run, "Run", true);
        FromKey(list, Registry.LocalMachine, Run32, "Run32", true);
        FromFolder(list, CommonFolder, true);
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    static void FromKey(List<StartupItem> list, RegistryKey hive, string path, string source, bool machine)
    {
        try
        {
            using (RegistryKey k = hive.OpenSubKey(path))
            {
                if (k == null) return;
                foreach (string n in k.GetValueNames())
                {
                    if (n.Length == 0) continue;
                    string cmd = Convert.ToString(k.GetValue(n));
                    var it = new StartupItem { Name = n, Command = cmd, Source = source, Machine = machine };
                    it.Enabled = IsEnabled(machine ? Registry.LocalMachine : Registry.CurrentUser, source, n);
                    Describe(it, ExeOf(cmd));
                    list.Add(it);
                }
            }
        }
        catch { }
    }

    static void FromFolder(List<StartupItem> list, string dir, bool machine)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (string f in Directory.GetFiles(dir))
            {
                string n = Path.GetFileName(f);
                if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var it = new StartupItem { Name = n, Command = f, Source = "StartupFolder", Machine = machine };
                it.Enabled = IsEnabled(machine ? Registry.LocalMachine : Registry.CurrentUser, "StartupFolder", n);
                it.Program = Path.GetFileNameWithoutExtension(n);
                list.Add(it);
            }
        }
        catch { }
    }

    // The program a command line starts: the quoted path, or everything up to the first ".exe".
    static string ExeOf(string cmd)
    {
        if (string.IsNullOrEmpty(cmd)) return null;
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith("\""))
        {
            int end = cmd.IndexOf('"', 1);
            return end > 1 ? cmd.Substring(1, end - 1) : null;
        }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? cmd.Substring(0, exe + 4) : cmd.Split(' ')[0];
    }

    static void Describe(StartupItem it, string exe)
    {
        it.Program = exe != null ? Path.GetFileName(exe) : it.Name;
        try
        {
            if (exe != null && File.Exists(exe))
            {
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(v.CompanyName)) it.Publisher = v.CompanyName.Trim();
            }
        }
        catch { }
    }

    // StartupApproved: an absent value means on; the first byte is even (02/06) for on, odd (03/07) for off.
    public static bool IsEnabled(RegistryKey hive, string source, string name)
    {
        try
        {
            using (RegistryKey k = hive.OpenSubKey(Approved + source))
            {
                var b = k != null ? k.GetValue(name) as byte[] : null;
                return b == null || b.Length == 0 || (b[0] & 1) == 0;
            }
        }
        catch { return true; }
    }

    // Writes the flag the way Task Manager does: 02 + zeros for on, 03 + the time it was turned off.
    public static void SetEnabled(RegistryKey hive, string source, string name, bool on)
    {
        var v = new byte[12];
        v[0] = (byte)(on ? 2 : 3);
        if (!on) Array.Copy(BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()), 0, v, 4, 8);
        using (RegistryKey k = hive.CreateSubKey(Approved + source)) k.SetValue(name, v, RegistryValueKind.Binary);
    }

    // For the admin helper: an all-users entry, by source and name, that really exists.
    public static bool MachineEntryExists(string source, string name)
    {
        foreach (StartupItem it in List()) if (it.Machine && it.Source == source && it.Name == name) return true;
        return false;
    }
}

// Turns an all-users startup entry on or off (needs admin). The entry is named by a value that must
// match an existing HKLM Run / Run32 value or a file in the common Startup folder.
class StartupMachineSwitch : Cleaner
{
    public static readonly CleanOption On = new CleanOption("On", "On", true);
    public override string Id { get { return "rigging.startup-machine"; } }
    public override string Name { get { return "Starts with Windows (all users)"; } }
    public override string Group { get { return "Starts with Windows"; } }
    public override string Touches { get { return "Turns a startup entry for all users on or off"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }
    public override CleanOption[] Options { get { return new[] { On }; } }

    public static string Encode(StartupItem it) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(it.Source + "|" + it.Name)); }

    static bool Decode(string value, out string source, out string name)
    {
        source = name = null;
        try
        {
            string s = Encoding.UTF8.GetString(Convert.FromBase64String(value));
            int bar = s.IndexOf('|');
            if (bar <= 0) return false;
            source = s.Substring(0, bar);
            name = s.Substring(bar + 1);
            return (source == "Run" || source == "Run32" || source == "StartupFolder") && name.Length > 0;
        }
        catch { return false; }
    }

    public override bool Accept(string key, string value)
    {
        string source, name;
        return key == "Entry" && Decode(value, out source, out name) && StartupItems.MachineEntryExists(source, name);
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (ctx.Survey) return;
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        string entry, source, name;
        if (!ctx.Values.TryGetValue("Entry", out entry) || !Decode(entry, out source, out name) || !StartupItems.MachineEntryExists(source, name))
        { r.Error = "That startup entry was not found."; return; }
        StartupItems.SetEnabled(Registry.LocalMachine, source, name, ctx.Option(On.Key, true));
        r.Items = 1;
    }
}

// Reads how much each startup program slowed the boot, from Windows' own Diagnostics-Performance log
// (event 101: a startup program took longer than usual). Read only; the log needs admin.
// Each program comes back as a note "file|total ms|delay ms|date", newest event per program.
class StartupDelays : Cleaner
{
    public override string Id { get { return "rigging.startup-impact"; } }
    public override string Name { get { return "Startup delays"; } }
    public override string Group { get { return "Starts with Windows"; } }
    public override string Touches { get { return "Reads which startup programs slowed the boot"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }

    static string Field(System.Xml.XmlDocument doc, string name)
    {
        foreach (System.Xml.XmlNode n in doc.GetElementsByTagName("Data"))
            if (n.Attributes != null && n.Attributes["Name"] != null && n.Attributes["Name"].Value == name) return n.InnerText;
        return null;
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("Microsoft-Windows-Diagnostics-Performance/Operational",
            System.Diagnostics.Eventing.Reader.PathType.LogName, "*[System[(EventID=101)]]") { ReverseDirection = true };
        try
        {
            using (var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
            {
                System.Diagnostics.Eventing.Reader.EventRecord e;
                int read = 0;
                while ((e = reader.ReadEvent()) != null && read++ < 2000)
                {
                    using (e)
                    {
                        var doc = new System.Xml.XmlDocument();
                        doc.LoadXml(e.ToXml());
                        string name = Field(doc, "Name");
                        if (string.IsNullOrEmpty(name) || !seen.Add(name)) continue;
                        string when = e.TimeCreated.HasValue ? e.TimeCreated.Value.ToString("yyyy-MM-dd") : "";
                        r.Notes.Add(name.Replace("|", "/") + "|" + (Field(doc, "TotalTime") ?? "0") + "|" + (Field(doc, "DegradationTime") ?? "0") + "|" + when);
                    }
                }
            }
        }
        catch (System.Diagnostics.Eventing.Reader.EventLogNotFoundException) { }
        r.Items = r.Notes.Count;
    }
}

// One startup entry: name, what it starts and who made it, and an on/off button.
class StartupRow : Control
{
    public readonly StartupItem Item;
    public readonly FlatButton Button = new FlatButton();
    public string Message;
    public bool MessageBad;
    public string Delay;     // from the startup delays, when Windows recorded one

    public StartupRow(StartupItem item)
    {
        Item = item;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Button.Outline = true;
        Button.Height = Theme.S(32);
        Controls.Add(Button);
        Height = Theme.S(70);
        Sync();
        MouseUp += (s, e) => { if (e.Button == MouseButtons.Right) RowMenu(e.Location); };
    }

    void RowMenu(Point at)
    {
        ContextMenuStrip menu = Menus.New();
        Menus.Add(menu, Button.Text, Button.Enabled && Button.Visible, () => Button.PerformClick());
        string target = Target();
        Menus.Add(menu, "Open file location", target != null, () => Menus.Reveal(target));
        Menus.Add(menu, "Copy command", !string.IsNullOrEmpty(Item.Command), () => Menus.Copy(Item.Command));
        Menus.Show(menu, this, at);
    }

    // The file the entry starts (or its shortcut), when it can be found.
    string Target()
    {
        string cmd = Environment.ExpandEnvironmentVariables(Item.Command ?? "").Trim();
        string path;
        if (Item.Source == "StartupFolder") path = cmd;
        else if (cmd.StartsWith("\"")) { int q = cmd.IndexOf('"', 1); path = q > 1 ? cmd.Substring(1, q - 1) : null; }
        else { int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); path = exe > 0 ? cmd.Substring(0, exe + 4) : cmd.Split(' ')[0]; }
        return path != null && path.IndexOf('"') < 0 && File.Exists(path) ? path : null;
    }

    public void Sync()
    {
        Button.Text = Item.Enabled ? "Turn off" : "Turn on";
        Button.Width = Theme.S(96);
        Button.AccessibleName = Button.Text + ": " + Item.Name;
        Button.Location = new Point(Width - Theme.S(30) - Button.Width, (Height - Button.Height) / 2);
        Invalidate();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Sync(); }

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

        Size ns = TextRenderer.MeasureText(g, Item.Name, Theme.UiSemibold, Size.Empty, measure);
        int nameW = Math.Min(ns.Width + Theme.S(2), Math.Max(10, right - x - Theme.S(170)));
        TextRenderer.DrawText(g, Item.Name, Theme.UiSemibold, new Rectangle(x, (int)card.Y + Theme.S(10), nameW, Theme.S(22)), Theme.Text, flags | TextFormatFlags.VerticalCenter);
        int cx = x + nameW + Theme.S(10);
        string state = Item.Enabled ? "On" : "Off";
        Size ss = TextRenderer.MeasureText(g, state, Theme.SmallSemibold, Size.Empty, measure);
        var chip = new Rectangle(cx, (int)card.Y + Theme.S(11), ss.Width + Theme.S(16), Theme.S(20));
        Theme.FillRound(g, Item.Enabled ? Theme.ChipBg : Theme.WarmSoft, chip, chip.Height / 2f);
        TextRenderer.DrawText(g, state, Theme.SmallSemibold, chip, Item.Enabled ? Theme.Muted : Theme.WarmText, flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        string scope = Item.Machine ? "All users" : "Your account";
        Size sc = TextRenderer.MeasureText(g, scope, Theme.Small, Size.Empty, measure);
        TextRenderer.DrawText(g, scope, Theme.Small, new Rectangle(chip.Right + Theme.S(8), chip.Top, sc.Width + Theme.S(4), chip.Height), Theme.Muted, flags | TextFormatFlags.VerticalCenter);
        if (Item.Machine)
            TextRenderer.DrawText(g, Theme.GlyphShield, Theme.Icons, new Rectangle(chip.Right + Theme.S(12) + sc.Width, chip.Top, Theme.S(20), chip.Height), Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        string line = Message ?? ((Item.Publisher != null ? Item.Publisher + "  \u00B7  " : "") + Item.Program + (Item.Source == "StartupFolder" ? "  (Startup folder)" : "") + (Delay != null ? "  \u00B7  " + Delay : ""));
        TextRenderer.DrawText(g, line, Theme.Small, new Rectangle(x, (int)card.Y + Theme.S(36), right - x, Theme.S(18)), Message != null ? (MessageBad ? Theme.Error : Theme.OkText) : Theme.Muted, flags);
    }
}
