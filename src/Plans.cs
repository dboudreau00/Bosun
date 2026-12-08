// Plans: saved Hygiene selections, numbered 1 to 9. A plan is the ticked items with their options (the
// same "id,id|Key=1,Key=0" a schedule's clean step holds, so only Bosun's own items can be in one) and
// whether to make a restore point first.
//
//   Bosun.exe --execute1             cleans with Plan 1, without opening the window
//   Bosun.exe --execute1 --dry-run   counts only
//   Bosun.exe --plans                lists the saved plans

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

class Plan
{
    public int Number;
    public string Name, Arg;
    public bool Anchor;

    public string Title { get { return "Plan " + Number + (string.IsNullOrEmpty(Name) || Name == "Plan " + Number ? "" : ": " + Name); } }

    public List<Cleaner> Items(out Dictionary<string, bool> options) { return Schedules.CleanItems(Arg, out options); }

    public int Count { get { Dictionary<string, bool> o; List<Cleaner> l = Items(out o); return l == null ? 0 : l.Count; } }
}

static class Plans
{
    public const int Max = 9;

    public static Plan Load(int n)
    {
        if (n < 1 || n > Max) return null;
        string v = Settings.Get("Plan." + n, null);
        if (string.IsNullOrEmpty(v)) return null;
        string[] p = v.Split('\t');
        if (p.Length != 3) return null;
        var plan = new Plan { Number = n, Name = p[0], Anchor = p[1] == "1", Arg = p[2] };
        Dictionary<string, bool> o;
        return plan.Items(out o) != null ? plan : null;     // a plan naming anything unknown is not a plan
    }

    public static List<Plan> All()
    {
        var list = new List<Plan>();
        for (int n = 1; n <= Max; n++) { Plan p = Load(n); if (p != null) list.Add(p); }
        return list;
    }

    public static void Save(Plan p)
    {
        string name = Regex.Replace(p.Name ?? "", @"[\t\r\n|]", " ").Trim();
        if (name.Length > 40) name = name.Substring(0, 40).Trim();
        Settings.Set("Plan." + p.Number, name + "\t" + (p.Anchor ? "1" : "0") + "\t" + p.Arg);
    }

    public static void Delete(int n) { if (n >= 1 && n <= Max) Settings.Set("Plan." + n, ""); }

    // The Hygiene items ticked now, with their options, as a clean step's argument; null if none.
    public static string Ticked()
    {
        var ids = new List<string>();
        var opts = new List<string>();
        foreach (Cleaner c in Cleaners.All)
        {
            if (Settings.Get("Sel." + c.Id, c.DefaultOn ? "1" : "0") != "1") continue;
            ids.Add(c.Id);
            foreach (CleanOption o in c.Options) opts.Add(o.Key + "=" + (o.Value ? "1" : "0"));
        }
        if (ids.Count == 0) return null;
        return string.Join(",", ids.ToArray()) + (opts.Count > 0 ? "|" + string.Join(",", opts.ToArray()) : "");
    }

    public static string CommandLine(int n) { return "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --execute" + n; }

    // --execute1 [--dry-run] or --execute 1 [--dry-run]
    public static bool ParseExecute(string[] args, out int n, out bool dry)
    {
        n = 0; dry = false;
        if (args.Length == 0) return false;
        Match m = Regex.Match(args[0], @"^--execute([1-9])$");
        int rest = 1;
        if (m.Success) n = m.Groups[1].Value[0] - '0';
        else if (args[0] == "--execute" && args.Length > 1 && Regex.IsMatch(args[1], @"^[1-9]$")) { n = args[1][0] - '0'; rest = 2; }
        else return false;
        for (int i = rest; i < args.Length; i++)
        {
            if (args[i] == "--dry-run") dry = true;
            else { n = 0; return true; }                       // anything else: refuse (n = 0 prints usage)
        }
        return true;
    }

    public static int Execute(int n, bool dry)
    {
        Plan p = Load(n);
        if (p == null)
        {
            Console.WriteLine(n == 0 ? "Usage: Bosun.exe --execute1 [--dry-run]   (plans 1 to 9)"
                : "Plan " + n + " is not saved. In Bosun, open Hygiene, tick what to clean, then Plans, Save the ticked items as, Plan " + n + ".");
            return 2;
        }
        Dictionary<string, bool> opts;
        List<Cleaner> list = p.Items(out opts);
        Console.WriteLine((dry ? "Surveying with " : "Cleaning with ") + p.Title + " (" + Format.Count(list.Count, "item", "items") + ")" + (dry ? ". Nothing is changed." : ""));
        if (!dry && p.Anchor)
        {
            bool made;
            Console.WriteLine("  " + Anchors.Drop(true, out made));
        }
        long items = 0, bytes = 0;
        int failed = 0;
        foreach (Cleaner c in list)
        {
            var ctx = new CleanContext { Survey = dry, User = true };
            ctx.LoadKeep(Folders.NeverTouch());
            foreach (KeyValuePair<string, bool> kv in opts) ctx.Options[kv.Key] = kv.Value;
            var r = new CleanResult { Id = c.Id };
            try { Runner.RunOne(c, ctx, r); }
            catch (Exception ex) { r.Error = ex.Message; }
            Console.WriteLine("  " + c.Name + ": " + Logbook.Result(r));
            if (!dry) Logbook.Write(c.Id, Logbook.Result(r) + " (plan " + n + ")");
            items += r.Items; bytes += r.Bytes;
            if (r.Error != null) failed++;
        }
        Helper.Stop();
        if (!dry) Settings.Set("HygieneLastClean", DateTime.UtcNow.ToString("o"));
        Console.WriteLine((dry ? "Would clean " : "Cleaned ") + Format.Count(items, "item", "items") + (bytes > 0 ? ", " + Format.Bytes(bytes) : "") + "." +
            (failed > 0 ? " " + failed + " failed." : ""));
        return failed == 0 ? 0 : 1;
    }

    // The steps a plan becomes in a schedule.
    public static List<ScheduleStep> Steps(Plan p)
    {
        var steps = new List<ScheduleStep>();
        if (p.Anchor) steps.Add(new ScheduleStep { Kind = "anchor", Arg = "" });
        steps.Add(new ScheduleStep { Kind = "clean", Arg = p.Arg });
        return steps;
    }

    const string ScheduleUsage =
        "Usage: Bosun.exe --schedule1 23:00 [--daily | --weekly Mon,Fri | --once [2026-12-24]] [--shutdown | --restart | --sleep] [--name \"Nightly\"]\n" +
        "       Bosun.exe --unschedule \"Plan 1 shutdown 2300\"\n" +
        "       Bosun.exe --schedules";

    // --scheduleN, --unschedule, --schedules; never --scheduled (a schedule's own run).
    public static bool IsScheduleCommand(string[] args)
    {
        if (args.Length == 0) return false;
        return Regex.IsMatch(args[0], @"^--schedule[1-9]$") || args[0] == "--schedules" || args[0] == "--unschedule";
    }

    // --scheduleN, --unschedule <name>, --schedules
    public static int ScheduleCli(string[] args)
    {
        if (args.Length == 1 && args[0] == "--schedules")
        {
            List<Schedule> all = Schedules.Load();
            if (all.Count == 0) Console.WriteLine("No schedules.");
            foreach (Schedule x in all)
                Console.WriteLine(x.Name + ": " + Schedules.WhenText(x) + ". " + Schedules.StepsText(x) + (x.Enabled ? "" : " (off)"));
            return 0;
        }
        if (args[0] == "--unschedule")
        {
            if (args.Length != 2 || !Schedules.ValidName(args[1])) { Console.WriteLine(ScheduleUsage); return 2; }
            Schedule found = Schedules.Load().Find(x => string.Equals(x.Name, args[1], StringComparison.OrdinalIgnoreCase));
            if (found == null) { Console.WriteLine("No schedule is called \"" + args[1] + "\". Bosun.exe --schedules lists them."); return 2; }
            string err = ScheduleTask.Do("delete", found);
            Helper.Stop();
            if (err != null && !err.Contains("cannot find")) { Console.WriteLine("Not deleted: " + err); return 1; }
            List<Schedule> rest = Schedules.Load();
            rest.RemoveAll(x => string.Equals(x.Name, found.Name, StringComparison.OrdinalIgnoreCase));
            Schedules.Store(rest);
            Logbook.Write("rigging.schedule", "deleted (command line)");
            Console.WriteLine("Deleted \"" + found.Name + "\".");
            return 0;
        }

        Match m = Regex.Match(args[0], @"^--schedule([1-9])$");
        if (!m.Success) { Console.WriteLine(ScheduleUsage); return 2; }
        int n = m.Groups[1].Value[0] - '0';
        Plan p = Load(n);
        if (p == null) { Console.WriteLine("Plan " + n + " is not saved. In Bosun, open Hygiene, tick what to clean, then Plans."); return 2; }

        string time = null, when = "daily", date = null, days = null, power = null, name = null;
        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            Match t = Regex.Match(a, @"^([01]?\d|2[0-3]):([0-5]\d)$");
            if (t.Success) time = int.Parse(t.Groups[1].Value).ToString("00") + ":" + t.Groups[2].Value;
            else if (a == "--daily") when = "daily";
            else if (a == "--once")
            {
                when = "once";
                if (i + 1 < args.Length && Regex.IsMatch(args[i + 1], @"^\d{4}-\d{2}-\d{2}$")) date = args[++i];
            }
            else if (a == "--weekly" && i + 1 < args.Length) { when = "weekly"; days = args[++i]; }
            else if (a == "--shutdown" || a == "--restart" || a == "--sleep") power = a.Substring(2);
            else if (a == "--name" && i + 1 < args.Length) name = args[++i];
            else { Console.WriteLine(ScheduleUsage); return 2; }
        }
        if (time == null) { Console.WriteLine(ScheduleUsage); return 2; }
        if (when == "once" && date == null)
        {
            DateTime at = DateTime.Today.Add(TimeSpan.Parse(time));
            date = (at > DateTime.Now ? at : at.AddDays(1)).ToString("yyyy-MM-dd");
        }
        if (name == null) name = "Plan " + n + " " + (power ?? "clean") + " " + time.Replace(":", "");

        var steps = Steps(p);
        if (power != null) steps.Add(new ScheduleStep { Kind = power, Arg = "" });
        var s = new Schedule { Name = name, When = when, Time = time, Date = date, Days = days, Enabled = true, Steps = steps };
        string why = Schedules.Check(s);
        if (why != null) { Console.WriteLine("Not scheduled: " + why); return 2; }
        if (Schedules.Load().Exists(x => string.Equals(x.Name, s.Name, StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine("Replacing the schedule called \"" + s.Name + "\".");
        string failed = ScheduleTask.Do("save", s);
        Helper.Stop();
        if (failed != null) { Console.WriteLine("Not scheduled: " + failed); return 1; }
        List<Schedule> list = Schedules.Load();
        list.RemoveAll(x => string.Equals(x.Name, s.Name, StringComparison.OrdinalIgnoreCase));
        list.Add(s);
        Schedules.Store(list);
        Logbook.Write("rigging.schedule", "saved, " + s.Steps.Count + " steps (command line)");
        Console.WriteLine("Scheduled \"" + s.Name + "\": " + Schedules.WhenText(s) + ". " + Schedules.StepsText(s));
        if (Schedules.EndsSession(s))
            Console.WriteLine("It runs only if the PC is on at that time." + (power == "shutdown" || power == "restart"
                ? " Windows gives 60 seconds' notice before it " + (power == "shutdown" ? "shuts down" : "restarts") + "; shutdown /a cancels it." : ""));
        return 0;
    }

    public static int List()
    {
        List<Plan> all = All();
        if (all.Count == 0) Console.WriteLine("No plans saved. In Bosun, open Hygiene, tick what to clean, then Plans.");
        foreach (Plan p in all)
        {
            Dictionary<string, bool> o;
            var names = new List<string>();
            foreach (Cleaner c in p.Items(out o)) names.Add(c.Name);
            Console.WriteLine("--execute" + p.Number + "   " + p.Title + (p.Anchor ? " (restore point first)" : "") + ": " + string.Join(", ", names.ToArray()));
        }
        return 0;
    }
}

// Command-line output goes to the console Bosun was started from (it is a windowed program), unless it is
// already going to a file or a pipe.
static class Cli
{
    [DllImport("kernel32.dll")]
    static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")]
    static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll")]
    static extern int GetFileType(IntPtr h);

    public static void Attach()
    {
        IntPtr h = GetStdHandle(-11);
        if (h != IntPtr.Zero && h != new IntPtr(-1) && GetFileType(h) != 0) return;
        if (!AttachConsole(-1)) return;
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        Console.WriteLine();
    }
}
