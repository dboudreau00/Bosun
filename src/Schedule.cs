// Schedules: a named chain of steps (clean, restore point, bring windows back, wait, optimize, power)
// that Windows runs once, daily, weekly or at sign-in.
//
// Each schedule becomes a task in Task Scheduler's \Bosun folder, run with the account's highest
// rights. The admin helper writes the task itself from checked fields: the command is always this
// Bosun.exe, and the steps travel only inside the task's arguments ("--scheduled <steps>"), which only
// an administrator can change. schedules.json in %LOCALAPPDATA%\Bosun is just the editor's copy.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Runtime.InteropServices;

class ScheduleStep
{
    public string Kind { get; set; }   // clean, anchor, gather, wait, optimize, shutdown, restart, sleep, signout
    public string Arg { get; set; }    // clean: "id,id|Key=1,Key=0"; wait: minutes; optimize: drive letter
}

class Schedule
{
    public string Name { get; set; }
    public string When { get; set; }   // once, daily, weekly, logon
    public string Time { get; set; }   // HH:mm
    public string Date { get; set; }   // yyyy-MM-dd (once)
    public string Days { get; set; }   // "Mon,Wed,Fri" (weekly)
    public bool Enabled { get; set; }
    public List<ScheduleStep> Steps { get; set; }
}

static class Schedules
{
    public const int MaxSteps = 50;
    static readonly string[] Kinds = { "clean", "anchor", "gather", "wait", "optimize", "shutdown", "restart", "sleep", "signout" };
    static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
    static readonly string[] DayXml = { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };

    public static string FilePath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bosun", "schedules.json"); }
    }

    public static List<Schedule> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<Schedule>();
            return new JavaScriptSerializer().Deserialize<List<Schedule>>(File.ReadAllText(FilePath)) ?? new List<Schedule>();
        }
        catch { return new List<Schedule>(); }
    }

    public static void Store(List<Schedule> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
        if (all.Count == 0) { try { File.Delete(FilePath); } catch { } return; }
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(all));
        if (File.Exists(FilePath)) File.Delete(FilePath);
        File.Move(tmp, FilePath);
    }

    // ---- checking ---------------------------------------------------------------------------

    public static bool ValidName(string n)
    {
        if (string.IsNullOrEmpty(n) || n.Length > 40 || n.Trim() != n) return false;
        foreach (char c in n) if (!(char.IsLetterOrDigit(c) && c < 128) && c != ' ' && c != '-' && c != '_') return false;
        return true;
    }

    static bool ValidTime(string t)
    {
        DateTime d;
        return t != null && t.Length == 5 && DateTime.TryParseExact(t, "HH:mm", null, System.Globalization.DateTimeStyles.None, out d);
    }

    static bool ValidDate(string t)
    {
        DateTime d;
        return t != null && t.Length == 10 && DateTime.TryParseExact(t, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out d);
    }

    // Returns null when the step is one Bosun knows, with an argument it accepts; otherwise why not.
    public static string CheckStep(ScheduleStep s)
    {
        if (s == null || Array.IndexOf(Kinds, s.Kind) < 0) return "unknown step";
        switch (s.Kind)
        {
            case "clean":
            {
                Dictionary<string, bool> opts;
                List<Cleaner> list = CleanItems(s.Arg, out opts);
                return list == null || list.Count == 0 ? "no Hygiene items" : null;
            }
            case "wait":
            {
                int m;
                return int.TryParse(s.Arg, out m) && m >= 1 && m <= 240 && m.ToString() == s.Arg ? null : "wait must be 1 to 240 minutes";
            }
            case "optimize":
                return new DriveOptimize().Accept("Drive", s.Arg) ? null : "unknown drive";
            default:
                return string.IsNullOrEmpty(s.Arg) ? null : "this step takes no setting";
        }
    }

    // "id,id|Key=1,Key=0" -> the cleaners (all must exist) and their declared on/off options.
    public static List<Cleaner> CleanItems(string arg, out Dictionary<string, bool> options)
    {
        options = new Dictionary<string, bool>();
        if (string.IsNullOrEmpty(arg)) return null;
        string[] halves = arg.Split('|');
        var list = new List<Cleaner>();
        foreach (string id in halves[0].Split(','))
        {
            Cleaner c = Cleaners.Find(id.Trim());
            if (c == null) return null;
            if (!list.Contains(c)) list.Add(c);
        }
        if (halves.Length > 1)
            foreach (string kv in halves[1].Split(','))
            {
                int eq = kv.IndexOf('=');
                if (eq <= 0) continue;
                string key = kv.Substring(0, eq), val = kv.Substring(eq + 1);
                if (val != "0" && val != "1") return null;
                bool known = false;
                foreach (Cleaner c in list) foreach (CleanOption o in c.Options) if (o.Key == key) known = true;
                if (!known) return null;
                options[key] = val == "1";
            }
        return list;
    }

    public static string Check(Schedule s)
    {
        if (s == null) return "no schedule";
        if (!ValidName(s.Name)) return "The name can use letters, digits, spaces, - and _ (up to 40).";
        if (s.When != "once" && s.When != "daily" && s.When != "weekly" && s.When != "logon") return "Pick when it runs.";
        if (s.When != "logon" && !ValidTime(s.Time)) return "The time must look like 03:00.";
        if (s.When == "once" && !ValidDate(s.Date)) return "The date must look like 2026-12-24.";
        if (s.When == "weekly")
        {
            if (string.IsNullOrEmpty(s.Days)) return "Pick at least one day.";
            foreach (string d in s.Days.Split(',')) if (Array.IndexOf(DayNames, d) < 0) return "Unknown day.";
        }
        if (s.Steps == null || s.Steps.Count == 0) return "Add at least one step.";
        if (s.Steps.Count > MaxSteps) return "Up to " + MaxSteps + " steps.";
        for (int i = 0; i < s.Steps.Count; i++)
        {
            string why = CheckStep(s.Steps[i]);
            if (why != null) return "Step " + (i + 1) + ": " + why + ".";
        }
        return null;
    }

    // ---- words -------------------------------------------------------------------------------

    public static string WhenText(Schedule s)
    {
        switch (s.When)
        {
            case "once": return "Once, " + s.Date + " " + s.Time;
            case "daily": return "Every day at " + s.Time;
            case "weekly": return "Every " + (s.Days ?? "").Replace(",", ", ") + " at " + s.Time;
            default: return "At sign-in";
        }
    }

    public static string StepText(ScheduleStep st)
    {
        switch (st.Kind)
        {
            case "clean":
            {
                Dictionary<string, bool> o;
                List<Cleaner> l = CleanItems(st.Arg, out o);
                return "Clean " + Format.Count(l != null ? l.Count : 0, "Hygiene item", "Hygiene items");
            }
            case "anchor": return "Make a restore point";
            case "gather": return "Bring all windows to the main display";
            case "wait": return "Wait " + st.Arg + " min";
            case "optimize": return "Optimize drive " + st.Arg + ":";
            case "shutdown": return "Shut down";
            case "restart": return "Restart";
            case "sleep": return "Sleep";
            case "signout": return "Sign out";
            default: return st.Kind;
        }
    }

    public static string StepsText(Schedule s)
    {
        var parts = new List<string>();
        foreach (ScheduleStep st in s.Steps ?? new List<ScheduleStep>()) parts.Add(StepText(st));
        return string.Join(", then ", parts.ToArray());
    }

    // ---- Task Scheduler ----------------------------------------------------------------------

    public static string TaskName(string name) { return "\\Bosun\\" + name; }

    static string Url(byte[] data) { return Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('='); }

    static byte[] FromUrl(string s)
    {
        string b = s.Replace('-', '+').Replace('_', '/');
        while (b.Length % 4 != 0) b += "=";
        return Convert.FromBase64String(b);
    }

    public static string Encode(List<ScheduleStep> steps) { return Url(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(steps))); }

    public static List<ScheduleStep> Decode(string s)
    {
        try { return new JavaScriptSerializer().Deserialize<List<ScheduleStep>>(Encoding.UTF8.GetString(FromUrl(s))); }
        catch { return null; }
    }

    public static string DecodeName(string s)
    {
        try { string n = Encoding.UTF8.GetString(FromUrl(s)); return ValidName(n) ? n : null; }
        catch { return null; }
    }

    static string X(string s) { return System.Security.SecurityElement.Escape(s); }

    // The task, built here from checked fields only.
    // A schedule that ends the session must only run at its time: run late (after the PC was off at that
    // time) it would clean and shut down just after the next start.
    public static bool EndsSession(Schedule s)
    {
        if (s.Steps == null) return false;
        return s.Steps.Exists(x => x.Kind == "shutdown" || x.Kind == "restart" || x.Kind == "sleep" || x.Kind == "signout");
    }

    public static string TaskXml(Schedule s, string exe)
    {
        string start;
        if (s.When == "once") start = s.Date + "T" + s.Time + ":00";
        else start = DateTime.Now.ToString("yyyy-MM-dd") + "T" + (s.Time ?? "00:00") + ":00";
        var trig = new StringBuilder();
        if (s.When == "once") trig.Append("<TimeTrigger><StartBoundary>" + start + "</StartBoundary><Enabled>true</Enabled></TimeTrigger>");
        else if (s.When == "daily") trig.Append("<CalendarTrigger><StartBoundary>" + start + "</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>");
        else if (s.When == "weekly")
        {
            trig.Append("<CalendarTrigger><StartBoundary>" + start + "</StartBoundary><Enabled>true</Enabled><ScheduleByWeek><DaysOfWeek>");
            foreach (string d in s.Days.Split(',')) trig.Append("<" + DayXml[Array.IndexOf(DayNames, d)] + " />");
            trig.Append("</DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek></CalendarTrigger>");
        }
        else trig.Append("<LogonTrigger><Enabled>true</Enabled><UserId>" + X(WindowsIdentity.GetCurrent().Name) + "</UserId></LogonTrigger>");
        string sid = WindowsIdentity.GetCurrent().User.Value;
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
            "<RegistrationInfo><Description>Bosun schedule: " + X(StepsText(s)) + "</Description></RegistrationInfo>" +
            "<Triggers>" + trig + "</Triggers>" +
            "<Principals><Principal id=\"Author\"><UserId>" + X(sid) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
            "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
            "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>" + (EndsSession(s) ? "false" : "true") + "</StartWhenAvailable><ExecutionTimeLimit>PT12H</ExecutionTimeLimit>" +
            "<Enabled>" + (s.Enabled ? "true" : "false") + "</Enabled></Settings>" +
            "<Actions Context=\"Author\"><Exec><Command>" + X(exe) + "</Command><Arguments>--scheduled " + Url(Encoding.UTF8.GetBytes(s.Name)) + " " + Encode(s.Steps) + "</Arguments></Exec></Actions>" +
            "</Task>";
    }

    // ---- the scheduled run ------------------------------------------------------------------

    [DllImport("powrprof.dll", SetLastError = true)]
    static extern bool SetSuspendState(bool hibernate, bool force, bool wakeupEventsDisabled);

    // Bosun.exe --scheduled <name> <steps>: runs each step in order. Steps come only from the task.
    public static int RunScheduled(string encodedName, string encoded)
    {
        List<ScheduleStep> steps = Decode(encoded);
        string label = DecodeName(encodedName) ?? "schedule";
        if (steps == null || steps.Count == 0 || steps.Count > MaxSteps) { Record(label, "not run: the schedule could not be read"); return 2; }
        var done = new List<string>();
        foreach (ScheduleStep st in steps)
        {
            string why = CheckStep(st);
            if (why != null) { done.Add(st.Kind + " skipped (" + why + ")"); continue; }
            try { done.Add(RunStep(label, st)); }
            catch (Exception ex) { done.Add(st.Kind + " failed (" + ex.Message + ")"); }
            Record(label, string.Join("; ", done.ToArray()));
        }
        Record(label, string.Join("; ", done.ToArray()));
        return 0;
    }

    static string RunStep(string label, ScheduleStep st)
    {
        string o;
        switch (st.Kind)
        {
            case "clean":
            {
                Dictionary<string, bool> opts;
                List<Cleaner> list = CleanItems(st.Arg, out opts);
                long items = 0, bytes = 0;
                foreach (Cleaner c in list)
                {
                    var ctx = new CleanContext { Survey = false, User = true, Admin = Elevation.IsAdmin };
                    ctx.LoadKeep(Folders.NeverTouch());
                    foreach (KeyValuePair<string, bool> kv in opts) ctx.Options[kv.Key] = kv.Value;
                    var r = new CleanResult { Id = c.Id };
                    try { if (c.Admin != AdminNeed.All || ctx.Admin) c.Run(ctx, r); }
                    catch (Exception ex) { r.Error = ex.Message; }
                    items += r.Items; bytes += r.Bytes;
                    Logbook.Write(c.Id, Logbook.Result(r) + " (schedule)");
                }
                Settings.Set("HygieneLastClean", DateTime.UtcNow.ToString("o"));
                return "cleaned " + items + " items" + (bytes > 0 ? ", " + Format.Bytes(bytes) : "");
            }
            case "anchor":
            {
                var ctx = new CleanContext { Survey = false, Admin = Elevation.IsAdmin };
                ctx.Options[AnchorDrop.BeforeClean.Key] = false;
                var r = new CleanResult();
                new AnchorDrop().Run(ctx, r);
                Logbook.Write("anchors.drop", r.Items > 0 ? "made (schedule)" : "none (schedule)");
                return r.Items > 0 ? "restore point made" : "no restore point (" + (r.Error ?? (r.Notes.Count > 0 ? r.Notes[0] : "skipped")) + ")";
            }
            case "gather":
            {
                Screen main = Screen.PrimaryScreen;
                int moved = 0;
                foreach (WinItem it in WindowOps.List(Monitors.Ordered()))
                    if (it.OffMain && WindowOps.MoveTo(it.Handle, main.WorkingArea, true) == null) moved++;
                Logbook.Write("display.gather", "moved " + moved + " (schedule)");
                return "brought back " + moved + " windows";
            }
            case "wait":
                Thread.Sleep(int.Parse(st.Arg) * 60000);
                return "waited " + st.Arg + " min";
            case "optimize":
            {
                var ctx = new CleanContext { Survey = false, Admin = Elevation.IsAdmin };
                ctx.Values["Drive"] = st.Arg;
                var r = new CleanResult();
                new DriveOptimize().Run(ctx, r);
                return r.Error == null && r.Items > 0 ? "optimized " + st.Arg + ":" : "optimize " + st.Arg + ": failed";
            }
            case "shutdown":
            case "restart":
            {
                string verb = st.Kind == "shutdown" ? "/s" : "/r";
                Record(label, "shutting down");
                Tool.Run("shutdown.exe", verb + " /t 60 /c \"Bosun schedule " + label + ": " + (st.Kind == "shutdown" ? "shutting down" : "restarting") +
                    " in 60 seconds. Run shutdown /a to cancel.\"", 30000, out o);
                return st.Kind == "shutdown" ? "shut down in 60 s" : "restart in 60 s";
            }
            case "sleep":
                SetSuspendState(false, false, false);
                return "slept";
            case "signout":
                Tool.Run("shutdown.exe", "/l", 30000, out o);
                return "signed out";
        }
        return st.Kind;
    }

    // The last run of each schedule, kept in HKCU so the page can show it.
    static void Record(string name, string text)
    {
        Settings.Set("Ran." + name, DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  " + text);
    }

    public static string LastRun(string name) { return Settings.Get("Ran." + name, null); }

    // Next run time from Task Scheduler, or null.
    public static string NextRun(string name)
    {
        try
        {
            Type t = Type.GetTypeFromProgID("Schedule.Service");
            dynamic svc = Activator.CreateInstance(t);
            svc.Connect();
            dynamic task = svc.GetFolder("\\Bosun").GetTask(name);
            if (!(bool)task.Enabled) return "Off";
            DateTime next = task.NextRunTime;
            return next.Year > 1900 ? next.ToString("yyyy-MM-dd HH:mm") : null;
        }
        catch { return null; }
    }
}

// Writes, deletes, runs or turns a schedule's task on and off. Needs admin (highest-rights tasks).
// Values: Op (save/delete/run/on/off), Name, and for save the fields of the schedule.
class ScheduleTask : Cleaner
{
    public override string Id { get { return "rigging.schedule"; } }
    public override string Name { get { return "Schedule"; } }
    public override string Group { get { return "Schedules"; } }
    public override string Touches { get { return "Creates or changes a Bosun task in Task Scheduler"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }

    public override bool Accept(string key, string value)
    {
        switch (key)
        {
            case "Op": return value == "save" || value == "delete" || value == "run" || value == "on" || value == "off";
            case "Name": return Schedules.ValidName(FromSafe(value));
            case "When": return value == "once" || value == "daily" || value == "weekly" || value == "logon";
            case "Time": case "Date": case "Days": case "Steps": return value.Length > 0 && value.Length < 8000;
            default: return false;
        }
    }

    // Spaces cannot travel in a job value, so names go with "_" for " " (names cannot contain "_" twice over).
    public static string ToSafe(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
    public static string FromSafe(string s) { try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); } catch { return ""; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (ctx.Survey) return;
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        string op, name;
        if (!ctx.Values.TryGetValue("Op", out op) || !ctx.Values.TryGetValue("Name", out name)) { r.Error = "Incomplete job."; return; }
        name = FromSafe(name);
        if (!Schedules.ValidName(name)) { r.Error = "Bad name."; return; }
        string task = Schedules.TaskName(name), o;
        int code;
        switch (op)
        {
            case "save":
            {
                string v;
                var s = new Schedule { Name = name, Enabled = true };
                s.When = ctx.Values.TryGetValue("When", out v) ? v : null;
                s.Time = ctx.Values.TryGetValue("Time", out v) ? FromSafe(v) : null;
                s.Date = ctx.Values.TryGetValue("Date", out v) ? FromSafe(v) : null;
                s.Days = ctx.Values.TryGetValue("Days", out v) ? FromSafe(v) : null;
                s.Steps = ctx.Values.TryGetValue("Steps", out v) ? Schedules.Decode(v) : null;
                string why = Schedules.Check(s);
                if (why != null) { r.Error = why; return; }
                string xml = Path.Combine(Path.GetTempPath(), "bosun-task-" + Guid.NewGuid().ToString("N") + ".xml");
                try
                {
                    File.WriteAllText(xml, Schedules.TaskXml(s, Application.ExecutablePath), Encoding.Unicode);
                    code = Tool.Run("schtasks.exe", "/Create /TN \"" + task + "\" /XML \"" + xml + "\" /F", 60000, out o);
                }
                finally { try { File.Delete(xml); } catch { } }
                break;
            }
            case "delete": code = Tool.Run("schtasks.exe", "/Delete /TN \"" + task + "\" /F", 60000, out o); break;
            case "run": code = Tool.Run("schtasks.exe", "/Run /TN \"" + task + "\"", 60000, out o); break;
            case "on": code = Tool.Run("schtasks.exe", "/Change /TN \"" + task + "\" /ENABLE", 60000, out o); break;
            default: code = Tool.Run("schtasks.exe", "/Change /TN \"" + task + "\" /DISABLE", 60000, out o); break;
        }
        if (code == 0) r.Items = 1;
        else r.Error = "Task Scheduler said: " + FirstLine(o);
    }

    static string FirstLine(string s)
    {
        foreach (string l in (s ?? "").Split('\n')) if (l.Trim().Length > 0) return l.Trim();
        return "no reason given";
    }

    // Runs one operation through the admin helper; returns null or the reason it failed.
    public static string Do(string op, Schedule s)
    {
        var ctx = new CleanContext { Survey = false };
        ctx.Values["Op"] = op;
        ctx.Values["Name"] = ToSafe(s.Name);
        if (op == "save")
        {
            ctx.Values["When"] = s.When;
            if (!string.IsNullOrEmpty(s.Time)) ctx.Values["Time"] = ToSafe(s.Time);
            if (!string.IsNullOrEmpty(s.Date)) ctx.Values["Date"] = ToSafe(s.Date);
            if (!string.IsNullOrEmpty(s.Days)) ctx.Values["Days"] = ToSafe(s.Days);
            ctx.Values["Steps"] = Schedules.Encode(s.Steps);
        }
        var r = new CleanResult { Id = "rigging.schedule" };
        try { Runner.RunOne(new ScheduleTask(), ctx, r); }
        catch (Exception ex) { r.Error = ex.Message; }
        if (r.NeedsAdmin) return Helper.Declined ? "Admin was declined, so nothing changed." : "This needs admin.";
        return r.Error;
    }
}

// The schedule editor: name, when, and the steps in order.
class ScheduleEditor : Form
{
    readonly TextBox name = new TextBox();
    readonly ComboBox when = new ComboBox();
    readonly TextBox date = new TextBox();
    readonly TextBox time = new TextBox();
    readonly CheckLine[] days = new CheckLine[7];
    readonly Panel stepsPanel = new Panel();
    readonly Label error = new Label();
    readonly List<ScheduleStep> steps = new List<ScheduleStep>();
    readonly Label dateLabel = new Label(), timeLabel = new Label(), daysLabel = new Label();
    readonly FlatButton save = new FlatButton(), cancel = new FlatButton(), add = new FlatButton();
    public Schedule Result;
    readonly bool editing;

    static readonly string[] WhenKeys = { "once", "daily", "weekly", "logon" };
    static readonly string[] WhenText = { "Once", "Every day", "Every week, on chosen days", "At sign-in" };
    static readonly string[] StepKeys = { "clean", "anchor", "gather", "wait", "optimize", "shutdown", "restart", "sleep", "signout" };
    static readonly string[] StepNames = { "Clean the items ticked in Hygiene", "Make a restore point", "Bring all windows to the main display", "Wait", "Optimize a drive", "Shut down", "Restart", "Sleep", "Sign out" };

    public ScheduleEditor(Schedule s)
    {
        editing = s != null;
        Text = editing ? "Edit schedule" : "New schedule";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Ui;
        int w = Theme.S(560), pad = Theme.S(22), y = pad, labelW = Theme.S(90);

        Add(new Label { Text = "Name", AutoSize = false, ForeColor = Theme.Muted }, pad, y + Theme.S(4), labelW, Theme.S(22));
        Field(name); name.MaxLength = 40; Add(name, pad + labelW, y, Theme.S(260), Theme.S(26));
        y += Theme.S(38);
        Add(new Label { Text = "When", AutoSize = false, ForeColor = Theme.Muted }, pad, y + Theme.S(4), labelW, Theme.S(22));
        when.DropDownStyle = ComboBoxStyle.DropDownList;
        when.FlatStyle = FlatStyle.Flat;
        when.BackColor = Theme.Field; when.ForeColor = Theme.Text;
        when.Items.AddRange(WhenText);
        Add(when, pad + labelW, y, Theme.S(260), Theme.S(26));
        y += Theme.S(38);
        dateLabel.Text = "Date"; timeLabel.Text = "Time"; daysLabel.Text = "Days";
        foreach (Label l in new[] { dateLabel, timeLabel, daysLabel }) { l.AutoSize = false; l.ForeColor = Theme.Muted; }
        Add(dateLabel, pad, y + Theme.S(4), labelW, Theme.S(22));
        Field(date); Add(date, pad + labelW, y, Theme.S(110), Theme.S(26));
        Add(timeLabel, pad + labelW + Theme.S(130), y + Theme.S(4), Theme.S(44), Theme.S(22));
        Field(time); Add(time, pad + labelW + Theme.S(176), y, Theme.S(70), Theme.S(26));
        y += Theme.S(38);
        Add(daysLabel, pad, y + Theme.S(4), labelW, Theme.S(22));
        string[] dn = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        for (int i = 0; i < 7; i++) { days[i] = new CheckLine(dn[i]); Add(days[i], pad + labelW + i * Theme.S(62), y, Theme.S(60), Theme.S(26)); }
        y += Theme.S(42);
        Add(new Label { Text = "Steps, in order", Font = Theme.SmallSemibold, ForeColor = Theme.Muted, AutoSize = false }, pad, y, Theme.S(200), Theme.S(20));
        add.Outline = true; add.Text = "Add a step"; add.Font = Theme.Small; add.Height = Theme.S(28); add.Width = Theme.S(100);
        add.Click += delegate { AddStepMenu(); };
        Add(add, w - pad - add.Width, y - Theme.S(4), add.Width, add.Height);
        y += Theme.S(28);
        stepsPanel.AutoScroll = true;
        stepsPanel.BackColor = Theme.Bg;
        Add(stepsPanel, pad, y, w - pad * 2, Theme.S(250));
        y += Theme.S(258);
        error.AutoSize = false; error.ForeColor = Theme.Error;
        Add(error, pad, y, w - pad * 2, Theme.S(36));
        y += Theme.S(40);
        save.Primary = true; save.Text = "Save"; save.Height = Theme.S(38); save.Width = Theme.S(100);
        cancel.Outline = true; cancel.Text = "Cancel"; cancel.Height = Theme.S(38); cancel.Width = Theme.S(100); cancel.DialogResult = DialogResult.Cancel;
        Add(save, w - pad - save.Width, y, save.Width, save.Height);
        Add(cancel, w - pad - save.Width - Theme.S(10) - cancel.Width, y, cancel.Width, cancel.Height);
        save.Click += delegate { TrySave(); };
        CancelButton = cancel;
        ClientSize = new Size(w, y + save.Height + pad);

        when.SelectedIndexChanged += delegate { Visibility(); };
        if (s != null)
        {
            name.Text = s.Name; name.ReadOnly = true;
            when.SelectedIndex = Math.Max(0, Array.IndexOf(WhenKeys, s.When));
            date.Text = s.Date ?? ""; time.Text = s.Time ?? "";
            for (int i = 0; i < 7; i++) days[i].Checked = (s.Days ?? "").Contains(dn[i]);
            if (s.Steps != null) steps.AddRange(s.Steps);
        }
        else
        {
            when.SelectedIndex = 1;
            date.Text = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");
            time.Text = "03:00";
        }
        Visibility();
        FillSteps();
    }

    void Add(Control c, int x, int y, int w, int h) { c.SetBounds(x, y, w, h); Controls.Add(c); }
    static void Field(TextBox t) { t.BorderStyle = BorderStyle.FixedSingle; t.BackColor = Theme.Field; t.ForeColor = Theme.Text; }

    void Visibility()
    {
        string k = WhenKeys[Math.Max(0, when.SelectedIndex)];
        dateLabel.Visible = date.Visible = k == "once";
        timeLabel.Visible = time.Visible = k != "logon";
        daysLabel.Visible = k == "weekly";
        foreach (CheckLine d in days) d.Visible = k == "weekly";
        // Time sits in the first column unless a date is shown before it.
        int pad = Theme.S(22), labelW = Theme.S(90);
        if (k == "once") { timeLabel.Left = pad + labelW + Theme.S(130); time.Left = pad + labelW + Theme.S(176); timeLabel.Width = Theme.S(44); }
        else { timeLabel.Left = pad; time.Left = pad + labelW; timeLabel.Width = labelW; }
    }

    void AddStepMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new ThemedRenderer(), Font = Theme.Ui, ShowImageMargin = false };
        for (int i = 0; i < StepKeys.Length; i++)
        {
            string key = StepKeys[i];
            menu.Items.Add(StepNames[i] + (key == "wait" ? "..." : key == "optimize" ? "..." : ""), null, delegate { AddStep(key); });
        }
        List<Plan> plans = Plans.All();
        if (plans.Count > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
            foreach (Plan p in plans)
            {
                Plan plan = p;
                menu.Items.Add("Clean with " + p.Title, null, delegate { AddPlan(plan); });
            }
        }
        menu.Closed += delegate { BeginInvoke((Action)(() => menu.Dispose())); };
        menu.Show(add, new Point(0, add.Height));
    }

    // A plan's items as they are now (the schedule keeps this copy), after a restore point if the plan makes one.
    void AddPlan(Plan p)
    {
        foreach (ScheduleStep st in Plans.Steps(p))
        {
            string why = Schedules.CheckStep(st);
            if (why != null) { error.Text = "That step was not added: " + why + "."; return; }
        }
        error.Text = "";
        steps.AddRange(Plans.Steps(p));
        FillSteps();
    }

    void AddStep(string key)
    {
        var st = new ScheduleStep { Kind = key };
        if (key == "clean")
        {
            // The Hygiene items ticked now, with their options, are what the step will clean.
            st.Arg = Plans.Ticked();
            if (st.Arg == null) { error.Text = "Nothing is ticked in Hygiene. Tick the items to clean there first."; return; }
        }
        else if (key == "wait")
        {
            string m = AskText.Ask(this, "Wait", "How many minutes (1 to 240)?", "5");
            if (m == null) return;
            st.Arg = m.Trim();
        }
        else if (key == "optimize")
        {
            string l = AskText.Ask(this, "Optimize a drive", "Which drive letter?", "C");
            if (l == null) return;
            st.Arg = l.Trim().TrimEnd(':').ToUpperInvariant();
        }
        string why = Schedules.CheckStep(st);
        if (why != null) { error.Text = "That step was not added: " + why + "."; return; }
        error.Text = "";
        steps.Add(st);
        FillSteps();
    }

    void FillSteps()
    {
        stepsPanel.SuspendLayout();
        foreach (Control c in stepsPanel.Controls) c.Dispose();
        stepsPanel.Controls.Clear();
        int y = Theme.S(4), w = stepsPanel.ClientSize.Width;
        bool afterPower = false;
        for (int i = 0; i < steps.Count; i++)
        {
            int index = i;
            ScheduleStep st = steps[i];
            string text = (i + 1) + ".  " + Schedules.StepText(st);
            if (afterPower) text += "  (never runs: an earlier step turns the PC off)";
            if (st.Kind == "shutdown" || st.Kind == "restart" || st.Kind == "signout") afterPower = true;
            var l = new Label { Text = text, AutoSize = false, AutoEllipsis = true, ForeColor = afterPower && !(st.Kind == "shutdown" || st.Kind == "restart" || st.Kind == "signout") ? Theme.WarmText : Theme.Text, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            l.SetBounds(Theme.S(8), y, w - Theme.S(150), Theme.S(28));
            stepsPanel.Controls.Add(l);
            var upB = new FlatButton { Glyph = Theme.GlyphUp, Size = new Size(Theme.S(30), Theme.S(28)), AccessibleName = "Move step up", Enabled = i > 0 };
            var dnB = new FlatButton { Glyph = Theme.GlyphDown, Size = new Size(Theme.S(30), Theme.S(28)), AccessibleName = "Move step down", Enabled = i < steps.Count - 1 };
            var rmB = new FlatButton { Text = "Remove", Font = Theme.Small, Outline = true, Size = new Size(Theme.S(70), Theme.S(26)) };
            upB.Click += delegate { Swap(index, index - 1); };
            dnB.Click += delegate { Swap(index, index + 1); };
            rmB.Click += delegate { steps.RemoveAt(index); FillSteps(); };
            upB.Location = new Point(w - Theme.S(146), y); dnB.Location = new Point(w - Theme.S(114), y); rmB.Location = new Point(w - Theme.S(80), y + Theme.S(1));
            stepsPanel.Controls.Add(upB); stepsPanel.Controls.Add(dnB); stepsPanel.Controls.Add(rmB);
            y += Theme.S(32);
        }
        if (steps.Count == 0)
        {
            var l = new Label { Text = "No steps yet. Add a step: for example, clean, then shut down.", ForeColor = Theme.Muted, AutoSize = false };
            l.SetBounds(Theme.S(8), y, w - Theme.S(16), Theme.S(28));
            stepsPanel.Controls.Add(l);
        }
        stepsPanel.ResumeLayout();
    }

    void Swap(int a, int b)
    {
        if (b < 0 || b >= steps.Count) return;
        ScheduleStep t = steps[a]; steps[a] = steps[b]; steps[b] = t;
        FillSteps();
    }

    void TrySave()
    {
        var dn = new List<string>();
        string[] names = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        for (int i = 0; i < 7; i++) if (days[i].Checked) dn.Add(names[i]);
        string k = WhenKeys[Math.Max(0, when.SelectedIndex)];
        var s = new Schedule
        {
            Name = name.Text.Trim(), When = k, Enabled = true,
            Time = k == "logon" ? null : time.Text.Trim(),
            Date = k == "once" ? date.Text.Trim() : null,
            Days = k == "weekly" ? string.Join(",", dn.ToArray()) : null,
            Steps = new List<ScheduleStep>(steps),
        };
        string why = Schedules.Check(s);
        if (why != null) { error.Text = why; return; }
        if (!editing)
            foreach (Schedule other in Schedules.Load())
                if (string.Equals(other.Name, s.Name, StringComparison.OrdinalIgnoreCase)) { error.Text = "There is already a schedule with that name."; return; }
        Result = s;
        DialogResult = DialogResult.OK;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = Theme.Dark ? 1 : 0;
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
        int cap = Theme.ColorRef(Theme.Surface), text = Theme.ColorRef(Theme.Text);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_CAPTION_COLOR, ref cap, 4);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TEXT_COLOR, ref text, 4);
        if (Theme.Dark) Native.SetWindowTheme(when.Handle, "DarkMode_CFD", null);
    }
}

// One schedule on the Rigging page: name, when, steps, next and last run, and its buttons.
class ScheduleRow : Control
{
    public readonly Schedule S;
    public readonly FlatButton Edit = new FlatButton(), RunNow = new FlatButton(), Remove = new FlatButton();
    public string Message;
    public bool MessageBad;
    string next, last;

    public ScheduleRow(Schedule s)
    {
        S = s;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = Theme.S(92);
        foreach (FlatButton b in new[] { Edit, RunNow, Remove }) { b.Outline = true; b.Font = Theme.Small; b.Height = Theme.S(26); Controls.Add(b); }
        Edit.Text = "Edit"; Edit.Width = Theme.S(56);
        RunNow.Text = "Run now"; RunNow.Width = Theme.S(76);
        Remove.Text = "Delete"; Remove.Width = Theme.S(64);
        Refresh2();
        MouseUp += (sender, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            ContextMenuStrip menu = Menus.New();
            Menus.Add(menu, "Edit...", Edit.Enabled, () => Edit.PerformClick());
            Menus.Add(menu, "Run now", RunNow.Enabled, () => RunNow.PerformClick());
            Menus.Add(menu, "Copy steps", true, () => Menus.Copy(S.Name + ": " + Schedules.WhenText(S) + ". " + Schedules.StepsText(S)));
            menu.Items.Add(new ToolStripSeparator());
            Menus.Add(menu, "Delete", Remove.Enabled, () => Remove.PerformClick());
            Menus.Show(menu, this, e.Location);
        };
    }

    public void Refresh2()
    {
        next = Schedules.NextRun(S.Name);
        last = Schedules.LastRun(S.Name);
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int x = Width - Theme.S(30);
        foreach (FlatButton b in new[] { Remove, RunNow, Edit }) { x -= b.Width; b.Location = new Point(x, Theme.S(12)); x -= Theme.S(6); }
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
        int x = (int)card.X + Theme.S(16), right = Edit.Left - Theme.S(12), full = (int)card.Right - Theme.S(16) - x;
        TextRenderer.DrawText(g, S.Name, Theme.UiSemibold, new Rectangle(x, (int)card.Y + Theme.S(10), right - x, Theme.S(22)), Theme.Text, flags | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, Schedules.WhenText(S) + (next != null ? "  \u00B7  next " + next : "  \u00B7  not registered"), Theme.Small,
            new Rectangle(x, (int)card.Y + Theme.S(34), full, Theme.S(18)), next != null ? Theme.Muted : Theme.WarmText, flags);
        TextRenderer.DrawText(g, Schedules.StepsText(S), Theme.Small, new Rectangle(x, (int)card.Y + Theme.S(52), full, Theme.S(18)), Theme.Text, flags);
        string bottom = Message ?? (last != null ? "Last run " + last : "Not run yet");
        TextRenderer.DrawText(g, bottom, Theme.Small, new Rectangle(x, (int)card.Y + Theme.S(68), full, Theme.S(18)),
            Message != null ? (MessageBad ? Theme.Error : Theme.OkText) : Theme.Muted, flags);
    }
}
