// Claude Code's own leftovers in %USERPROFILE%\.claude: shell snapshots, caches, backups, telemetry that
// failed to send, per-session scratch, and on request old file checkpoints and old conversations.
//
// Settings, CLAUDE.md, memory folders, skills, agents, plugins and anything not named here are never
// touched. Nothing a running session may use is touched either: anything newer than the cutoff (24 hours,
// or when the oldest running Claude started if that is earlier) stays, and a session is kept or removed
// as a whole, its conversation, its folder and its checkpoints together.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

class ClaudeCodeCleaner : Cleaner
{
    public override string Id { get { return "hygiene.claude-code"; } }
    public override string Name { get { return "Claude Code data"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Shell snapshots, caches and leftovers of past sessions in %USERPROFILE%\\.claude"; } }
    public override Risk Risk { get { return Risk.Medium; } }

    public static readonly CleanOption Keep = new CleanOption("ClaudeKeep24h", "Keep anything from the last 24 hours", true);
    public static readonly CleanOption Checkpoints = new CleanOption("ClaudeCheckpoints", "Old file checkpoints (rewind can no longer restore those edits)", false);
    public static readonly CleanOption Conversations = new CleanOption("ClaudeConversations", "Old conversations (claude --resume can no longer reopen them)", false);
    public override CleanOption[] Options { get { return new[] { Keep, Checkpoints, Conversations }; } }

    public override string[] Details
    {
        get
        {
            return new[]
            {
                "%USERPROFILE%\\.claude\\ shell-snapshots, cache, backups, telemetry, debug, logs, todos, statsig, paste-cache",
                "%USERPROFILE%\\.claude\\ sessions and session-env, of sessions that are not running",
                "%USERPROFILE%\\.claude\\file-history, with the checkpoints option",
                "%USERPROFILE%\\.claude\\projects\\*\\<session>.jsonl and its folder, with the conversations option",
                "Never settings, CLAUDE.md, memory, skills, agents, plugins or prompt history",
            };
        }
    }

    static readonly string[] Scratch = { "shell-snapshots", "cache", "backups", "telemetry", "debug", "logs", "todos", "statsig", "paste-cache" };
    static readonly Regex SessionId = new Regex(@"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;   // never in the admin helper: this is the owner's own profile
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        if (!Directory.Exists(home)) { r.Note("Claude Code has no data on this account."); return; }
        if (FileClean.IsLink(home, File.GetAttributes(home))) { r.Note("Skipped: .claude is a link."); return; }

        // Anything changed after the cutoff stays.
        DateTime? cutoff = null;
        if (ctx.Option(Keep.Key, Keep.Default)) cutoff = DateTime.UtcNow.AddHours(-24);
        DateTime? started = OldestRunning(Path.Combine(home, "sessions"));
        if (started.HasValue && (!cutoff.HasValue || started.Value < cutoff.Value))
        {
            cutoff = started.Value;
            r.Note(started.Value == DateTime.MinValue ? "Claude is running and its start could not be read, so nothing was touched."
                : "Claude is running, so anything from after it started was kept.");
            if (started.Value == DateTime.MinValue) return;
        }

        // Sessions with a conversation changed after the cutoff: everything of theirs stays.
        var fresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string projects = Path.Combine(home, "projects");
        foreach (string proj in Dirs(projects))
            foreach (FileInfo f in Files(proj, "*.jsonl"))
                if (cutoff.HasValue && Newer(f, cutoff.Value)) fresh.Add(Path.GetFileNameWithoutExtension(f.Name));

        foreach (string name in Scratch)
        {
            ctx.Check();
            string p = Path.Combine(home, name);
            if (!Directory.Exists(p)) continue;
            ctx.Report("Claude Code data: " + name);
            FileClean.ClearContents(p, ctx, r, cutoff);
        }

        ctx.Report("Claude Code data: sessions");
        foreach (FileInfo f in Files(Path.Combine(home, "sessions"), "*"))
        {
            ctx.Check();
            int dot = f.Name.IndexOf('.'), pid;
            if (dot > 0 && int.TryParse(f.Name.Substring(0, dot), out pid) && Alive(pid)) continue;
            if (cutoff.HasValue && Newer(f, cutoff.Value)) continue;
            FileClean.DeleteOne(f.FullName, ctx, r);
        }

        PerSession(Path.Combine(home, "session-env"), fresh, cutoff, ctx, r);
        if (ctx.Option(Checkpoints.Key, Checkpoints.Default))
        {
            ctx.Report("Claude Code data: file-history");
            PerSession(Path.Combine(home, "file-history"), fresh, cutoff, ctx, r);
        }

        if (ctx.Option(Conversations.Key, Conversations.Default))
        {
            foreach (string proj in Dirs(projects))
            {
                ctx.Report("Claude Code data: " + Path.GetFileName(proj));
                foreach (FileInfo f in Files(proj, "*.jsonl"))
                {
                    ctx.Check();
                    string id = Path.GetFileNameWithoutExtension(f.Name);
                    if (!SessionId.IsMatch(id) || fresh.Contains(id)) continue;
                    string folder = Path.Combine(proj, id);
                    bool hasFolder = Directory.Exists(folder);
                    if (hasFolder && cutoff.HasValue && Newest(folder) > cutoff.Value) continue;
                    FileClean.DeleteOne(f.FullName, ctx, r);
                    // Its folder goes with it (in a clean, only once the conversation itself is gone).
                    if (hasFolder && (ctx.Survey || !File.Exists(f.FullName))) FileClean.RemoveFolder(folder, ctx, r);
                }
            }
        }
        if (r.Skipped > 0) r.Note(Format.Count(r.Skipped, "file is", "files are") + " in use and will be left.");
    }

    // A session folder (named by the session's id) goes whole, unless the session is fresh or anything in
    // the folder changed after the cutoff.
    static void PerSession(string dir, HashSet<string> fresh, DateTime? cutoff, CleanContext ctx, CleanResult r)
    {
        foreach (string d in Dirs(dir))
        {
            ctx.Check();
            string id = Path.GetFileName(d);
            if (!SessionId.IsMatch(id) || fresh.Contains(id)) continue;
            if (cutoff.HasValue && Newest(d) > cutoff.Value) continue;
            FileClean.RemoveFolder(d, ctx, r);
        }
    }

    // When the oldest running Claude started: processes named claude, and the processes that own files in
    // .claude\sessions (a command-line Claude may run under node). DateTime.MinValue when a running one
    // cannot be read, so nothing is touched.
    static DateTime? OldestRunning(string sessions)
    {
        var pids = new HashSet<int>();
        try
        {
            foreach (Process p in Process.GetProcessesByName("claude")) { pids.Add(p.Id); p.Dispose(); }
        }
        catch { }
        foreach (FileInfo f in Files(sessions, "*"))
        {
            int dot = f.Name.IndexOf('.'), pid;
            if (dot > 0 && int.TryParse(f.Name.Substring(0, dot), out pid)) pids.Add(pid);
        }
        DateTime? oldest = null;
        foreach (int pid in pids)
        {
            Process p;
            try { p = Process.GetProcessById(pid); }
            catch (ArgumentException) { continue; }          // not running
            catch { return DateTime.MinValue; }
            try
            {
                if (p.HasExited) continue;
                DateTime t = p.StartTime.ToUniversalTime();
                if (!oldest.HasValue || t < oldest.Value) oldest = t;
            }
            catch { return DateTime.MinValue; }
            finally { p.Dispose(); }
        }
        return oldest;
    }

    static bool Alive(int pid)
    {
        try { using (Process p = Process.GetProcessById(pid)) return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch { return true; }
    }

    static bool Newer(FileSystemInfo f, DateTime cutoff)
    {
        try { return f.LastWriteTimeUtc > cutoff || f.CreationTimeUtc > cutoff; }
        catch { return true; }
    }

    // The newest change anywhere in a folder (links are not followed). Unreadable counts as new.
    static DateTime Newest(string dir)
    {
        DateTime newest = DateTime.MinValue;
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            string d = stack.Pop();
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(d).GetFileSystemInfos(); }
            catch { return DateTime.MaxValue; }
            foreach (FileSystemInfo e in entries)
            {
                try
                {
                    if (e.LastWriteTimeUtc > newest) newest = e.LastWriteTimeUtc;
                    if (e.CreationTimeUtc > newest) newest = e.CreationTimeUtc;
                    if ((e.Attributes & FileAttributes.Directory) != 0 && !FileClean.IsLink(e.FullName, e.Attributes)) stack.Push(e.FullName);
                }
                catch { return DateTime.MaxValue; }
            }
        }
        return newest;
    }

    static IEnumerable<string> Dirs(string dir)
    {
        var list = new List<string>();
        try
        {
            if (!Directory.Exists(dir)) return list;
            foreach (DirectoryInfo d in new DirectoryInfo(dir).GetDirectories())
                if (!FileClean.IsLink(d.FullName, d.Attributes)) list.Add(d.FullName);
        }
        catch { }
        return list;
    }

    static IEnumerable<FileInfo> Files(string dir, string pattern)
    {
        try { if (Directory.Exists(dir)) return new DirectoryInfo(dir).GetFiles(pattern); }
        catch { }
        return new FileInfo[0];
    }
}
