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
