// Rigging glances: read-only lists of what runs in the background. Nothing here changes anything.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Management;
using System.Windows.Forms;

class GlanceLine
{
    public string Title, Detail, State;
    public bool Warm;
}

static class Glances
{
    // The program a command line starts: the quoted path, or everything up to the first ".exe".
    public static string ExeOf(string cmd)
    {
        if (string.IsNullOrEmpty(cmd)) return null;
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith("\"")) { int end = cmd.IndexOf('"', 1); return end > 1 ? cmd.Substring(1, end - 1) : null; }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? cmd.Substring(0, exe + 4) : cmd.Split(' ')[0];
    }

    public static string Company(string exe)
    {
        try
        {
            if (exe == null || !File.Exists(exe)) return null;
            string c = FileVersionInfo.GetVersionInfo(exe).CompanyName;
            return string.IsNullOrWhiteSpace(c) ? null : c.Trim();
        }
        catch { return null; }
    }

    public static bool IsMicrosoft(string company) { return company != null && company.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0; }

    // Scheduled tasks that are not Microsoft's, with their next run (Task Scheduler's COM interface).
    // Only the tasks this account may see; some are visible to administrators only.
    public static List<GlanceLine> Tasks()
    {
        var list = new List<GlanceLine>();
        Type t = Type.GetTypeFromProgID("Schedule.Service");
        if (t == null) return list;
        dynamic svc = Activator.CreateInstance(t);
        try
        {
            svc.Connect();
            Walk(svc.GetFolder("\\"), list);
        }
        finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(svc); }
        list.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    static void Walk(dynamic folder, List<GlanceLine> list)
    {
        string path = folder.Path;
        if (path.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            foreach (dynamic task in folder.GetTasks(1))
            {
                string exe = null;
                try
                {
                    foreach (dynamic a in task.Definition.Actions)
                        if ((int)a.Type == 0) { exe = Environment.ExpandEnvironmentVariables((string)a.Path).Trim('"'); break; }
                }
                catch { }
                string company = Company(exe);
                if (IsMicrosoft(company)) continue;
                bool enabled = task.Enabled;
                DateTime next = task.NextRunTime;
                string folderName = path == "\\" ? "" : path.TrimStart('\\') + "  \u00B7  ";
                list.Add(new GlanceLine
                {
                    Title = (string)task.Name,
                    Detail = folderName + (company ?? "Unknown publisher") + (exe != null ? "  \u00B7  " + Path.GetFileName(exe) : ""),
                    State = !enabled ? "Disabled" : next.Year > 1900 ? "Next " + next.ToString("yyyy-MM-dd HH:mm") : "No next run",
                    Warm = enabled && company == null,
                });
            }
        }
        catch { }
        try { foreach (dynamic sub in folder.GetFolders(0)) Walk(sub, list); }
        catch { }
    }

    // Services set to start automatically that are not Microsoft's (Win32_Service, no admin needed).
    public static List<GlanceLine> Services()
    {
        var list = new List<GlanceLine>();
        using (var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name, DisplayName, StartMode, State, PathName FROM Win32_Service WHERE StartMode = 'Auto'"))
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    string exe = ExeOf(Convert.ToString(o["PathName"]));
                    string company = Company(exe);
                    if (IsMicrosoft(company)) continue;
                    if (company == null && exe != null && exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) continue;
                    string state = Convert.ToString(o["State"]);
                    list.Add(new GlanceLine
                    {
                        Title = Convert.ToString(o["DisplayName"]),
                        Detail = (company ?? "Unknown publisher") + "  \u00B7  " + (exe != null ? Path.GetFileName(exe) : Convert.ToString(o["Name"])),
                        State = state == "Running" ? "Running" : state,
                        Warm = company == null,
                    });
                }
        list.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return list;
    }
}

// A read-only line in a glance: title, a state chip, and one detail line.
class GlanceRow : Control
{
    readonly GlanceLine line;

    public GlanceRow(GlanceLine l)
    {
        line = l;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = Theme.S(58);
        AccessibleName = l.Title + ", " + l.State + ", " + l.Detail;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new RectangleF(Theme.S(14) + 0.5f, Theme.S(2) + 0.5f, Width - Theme.S(28) - 1, Height - Theme.S(4) - 1);
        Theme.FillRound(g, Theme.Surface, card, Theme.S(8));
        Theme.DrawRound(g, Theme.Border, card, Theme.S(8), 1f);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        var measure = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        int x = (int)card.X + Theme.S(16);
        int chipW = 0;
        if (!string.IsNullOrEmpty(line.State))
        {
            Size ss = TextRenderer.MeasureText(g, line.State, Theme.SmallSemibold, Size.Empty, measure);
            chipW = ss.Width + Theme.S(16);
            var chip = new Rectangle((int)card.Right - Theme.S(16) - chipW, (int)card.Y + Theme.S(9), chipW, Theme.S(20));
            Theme.FillRound(g, line.Warm ? Theme.WarmSoft : Theme.ChipBg, chip, chip.Height / 2f);
            TextRenderer.DrawText(g, line.State, Theme.SmallSemibold, chip, line.Warm ? Theme.WarmText : Theme.Muted, flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        int right = (int)card.Right - Theme.S(26) - chipW;
        TextRenderer.DrawText(g, line.Title, Theme.UiSemibold, new Rectangle(x, (int)card.Y + Theme.S(8), right - x, Theme.S(22)), Theme.Text, flags | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, line.Detail, Theme.Small, new Rectangle(x, (int)card.Y + Theme.S(31), (int)card.Right - x - Theme.S(16), Theme.S(18)), Theme.Muted, flags);
    }
}

// A heading with a Show button; the rows appear under it when asked for.
class GlanceSection
{
    public readonly Label Heading = new Label();
    public readonly FlatButton Show = new FlatButton();
    public readonly List<GlanceRow> Rows = new List<GlanceRow>();
    readonly string title;
    readonly Func<List<GlanceLine>> load;
    public string Empty;

    public GlanceSection(string title, string empty, Func<List<GlanceLine>> load, ToolTip tips, string tip)
    {
        this.title = title;
        this.load = load;
        Empty = empty;
        Heading.Text = title;
        Heading.Font = Theme.SmallSemibold;
        Heading.TextAlign = ContentAlignment.BottomLeft;
        Show.Outline = true;
        Show.Text = "Show";
        Show.Font = Theme.Small;
        Show.Height = Theme.S(28);
        Show.Width = Theme.S(84);
        tips.SetToolTip(Show, tip);
    }

    // Reads the lines (call off the UI thread); the page makes the rows.
    public List<GlanceLine> Read() { return load(); }

    public void SetCount(int n, string error)
    {
        Heading.Text = error != null ? title + ": could not read (" + error + ")" : n == 0 ? title + ": " + Empty : title + " (" + n + ")";
        Show.Text = "Refresh";
    }
}
