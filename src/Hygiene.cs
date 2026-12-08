// Hygiene deck: survey, then clean, the temporary files and usage traces Windows piles up.
// Nothing is changed until a survey of the same selection has shown what would go.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

enum Risk { Low, Medium, High }

// Which parts of a cleaner need administrator rights.
enum AdminNeed { None, Part, All }

class CleanOption
{
    public string Key, Label;
    public bool Default;
    public CleanOption(string key, string label, bool def) { Key = key; Label = label; Default = def; }
    public bool Value { get { return Settings.Get("Opt." + Key, Default ? "1" : "0") == "1"; } }
}

class CleanContext
{
    public bool Survey;              // count only, change nothing
    public bool User = true;         // run the parts that need no admin (and everything under HKCU)
    public bool Admin;               // run the parts that need admin (only in an elevated process)
    public Dictionary<string, bool> Options = new Dictionary<string, bool>();
    // Non on/off values (for example a setting's earlier value), each checked by the action's Accept.
    public Dictionary<string, string> Values = new Dictionary<string, string>();
    public volatile bool Cancel;
    public Action<string> Progress;
    // Never touch: nothing inside these folders is counted or deleted. Each is kept as given and as its
    // real path (short names, links), and compared case-insensitively.
    public readonly List<string> Keep = new List<string>();

    public void LoadKeep(IEnumerable<string> folders)
    {
        foreach (string f in folders)
        {
            if (string.IsNullOrWhiteSpace(f)) continue;
            string p = f.Trim().TrimEnd('\\');
            if (p.Length == 0) continue;
            if (!Keep.Contains(p)) Keep.Add(p);
            try
            {
                string real = Directory.Exists(p) ? FileClean.RealPath(p.Length == 2 ? p + "\\" : p, true) : null;
                if (real != null) { real = real.TrimEnd('\\'); if (!Keep.Contains(real)) Keep.Add(real); }
            }
            catch { }
        }
    }

    public bool IsKept(string path)
    {
        if (Keep.Count == 0 || string.IsNullOrEmpty(path)) return false;
        foreach (string k in Keep)
            if (path.Equals(k, StringComparison.OrdinalIgnoreCase) || path.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public bool Option(string key, bool fallback)
    {
        bool v;
        return Options.TryGetValue(key, out v) ? v : fallback;
    }

    public void Report(string text) { if (Progress != null) Progress(text); }
    public void Check() { if (Cancel) throw new OperationCanceledException(); }
}

class CleanResult
{
    public string Id;
    public long Items, Bytes, Skipped;
    public bool NeedsAdmin;          // a part that needs admin was not run
    public string Error;
    public readonly List<string> Notes = new List<string>();

    public void Note(string text) { if (!Notes.Contains(text)) Notes.Add(text); }

    public void Add(CleanResult o)
    {
        Items += o.Items; Bytes += o.Bytes; Skipped += o.Skipped;
        NeedsAdmin = NeedsAdmin && o.NeedsAdmin;
        if (o.Error != null) Error = o.Error;
        foreach (string n in o.Notes) Note(n);
    }
}

abstract class Cleaner
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string Group { get; }
    public abstract string Touches { get; }        // one plain line: what it deletes or changes
    public virtual string[] Details { get { return new string[0]; } }   // exact paths and keys
    public abstract Risk Risk { get; }
    public virtual AdminNeed Admin { get { return AdminNeed.None; } }
    public virtual string Warning { get { return null; } }      // shown under the row, e.g. what is lost
    public virtual CleanOption[] Options { get { return new CleanOption[0]; } }
    public virtual bool DefaultOn { get { return Risk == Risk.Low; } }
    // Whether a non on/off value is one this action takes. The admin helper drops everything else.
    public virtual bool Accept(string key, string value) { return false; }
    // Counts (ctx.Survey) or removes. Must honour ctx.User / ctx.Admin and never throw for one bad file.
    public abstract void Run(CleanContext ctx, CleanResult r);
}

static class Cleaners
{
    public static readonly Cleaner[] All =
    {
        new TempFilesCleaner(),
        new PrefetchCleaner(),
        new RecentItemsCleaner(),
        new ClipboardCleaner(),
        new DnsCacheCleaner(),
        new ShellbagsCleaner(),
        new RunHistoryCleaner(),
        new SearchHistoryCleaner(),
        new MuiCacheCleaner(),
        new DeepScanCleaner(),
        new ShredCleaner(),
        new RecycleBinCleaner(),
        new ThumbnailCacheCleaner(),
        new CrashDumpsCleaner(),
        new ErrorReportsCleaner(),
        new ShaderCacheCleaner(),
        new BrowserCacheCleaner(),
        new AppCacheCleaner(),
        new ClaudeCodeCleaner(),
        new DeliveryOptimizationCleaner(),
        new UpdateCacheCleaner(),
        new ComponentStoreCleaner(),
        new UserAssistCleaner(),
        new RecentDocsCleaner(),
        new ActivityHistoryCleaner(),
        new EventLogsCleaner(),
    };

    public static Cleaner Find(string id)
    {
        foreach (Cleaner c in All) if (c.Id == id) return c;
        return null;
    }
}

// File deletion that cannot be steered outside the folder being cleaned:
//  - roots that would be disastrous if an environment variable were wrong are refused;
//  - links (junctions, symlinks) are removed as links and never followed;
//  - each file is opened without following links, its real path is checked against the root's real
//    path, and it is deleted through that same handle, so a folder swapped for a link mid-run
//    cannot redirect the delete.
static class FileClean
{
    const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80;
    const uint SHARE_ALL = 7, OPEN_EXISTING = 3;
    const uint FLAG_OPEN_REPARSE_POINT = 0x00200000, FLAG_BACKUP_SEMANTICS = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFile(string path, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(IntPtr h, StringBuilder sb, uint size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(IntPtr h, int infoClass, ref uint info, uint size);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(IntPtr h, int infoClass, out AttributeTagInfo info, uint size);
    [StructLayout(LayoutKind.Sequential)]
    struct AttributeTagInfo { public uint Attributes; public uint ReparseTag; }

    static readonly IntPtr Invalid = new IntPtr(-1);

    public static string RealPath(string path, bool followLinks)
    {
        IntPtr h = CreateFile(@"\\?\" + path, FILE_READ_ATTRIBUTES, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
            FLAG_BACKUP_SEMANTICS | (followLinks ? 0 : FLAG_OPEN_REPARSE_POINT), IntPtr.Zero);
        if (h == Invalid) return null;
        try { return Final(h); }
        finally { CloseHandle(h); }
    }

    // The reparse tag of a file or folder, or 0 if it cannot be read.
    public static uint ReparseTag(string path)
    {
        IntPtr h = CreateFile(@"\\?\" + path, FILE_READ_ATTRIBUTES, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
            FLAG_OPEN_REPARSE_POINT | FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h == Invalid) return 0;
        try { AttributeTagInfo t; return GetFileInformationByHandleEx(h, 9, out t, 8) ? t.ReparseTag : 0; }
        finally { CloseHandle(h); }
    }

    // A link (junction, symbolic link or any other name surrogate) stands for something elsewhere: it is
    // never followed. A folder synced by OneDrive and the like is a reparse point too, but it is the folder
    // itself. A tag that cannot be read counts as a link.
    public static bool IsLink(string path, FileAttributes a)
    {
        if ((a & FileAttributes.ReparsePoint) == 0) return false;
        uint tag = ReparseTag(path);
        return tag == 0 || (tag & 0x20000000) != 0;
    }

    public static bool IsCloud(uint tag) { return (tag & 0xFFFF0FFF) == 0x9000001A; }

    // Kept only in the cloud (offline, recall on open or on data access): deleting it frees nothing here
    // and removes the only copy, so it is always left alone.
    public static bool CloudOnly(FileAttributes a) { return ((int)a & (0x1000 | 0x40000 | 0x400000)) != 0; }

    static string Final(IntPtr h)
    {
        var sb = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, 0);
        if (n == 0 || n >= sb.Capacity) return null;
        string p = sb.ToString();
        if (p.StartsWith(@"\\?\UNC\")) return @"\\" + p.Substring(8);
        if (p.StartsWith(@"\\?\")) return p.Substring(4);
        return p;
    }

    static readonly string[] Forbidden =
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.SystemDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
    };

    // The real path of a folder that is safe to empty, or null with the reason.
    public static string SafeRoot(string path, out string why)
    {
        why = null;
        if (string.IsNullOrEmpty(path)) { why = "no folder given"; return null; }
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\'); }
        catch { why = path + " is not a valid path"; return null; }
        if (!Directory.Exists(full)) { why = full + " does not exist"; return null; }
        try
        {
            FileAttributes fa = File.GetAttributes(full);
            if (IsLink(full, fa)) { why = full + " is a link, left alone"; return null; }
            if (CloudOnly(fa)) { why = full + " is kept only in the cloud, left alone"; return null; }
        }
        catch { why = full + " could not be read"; return null; }
        string real = RealPath(full, true);
        if (real == null) { why = full + " could not be opened"; return null; }
        real = real.TrimEnd('\\');
        if (real.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Length < 3) { why = real + " is too close to the drive root"; return null; }
        foreach (string f in Forbidden)
        {
            if (string.IsNullOrEmpty(f)) continue;
            string ff = f.TrimEnd('\\');
            string fr = RealPath(ff, true);
            if (string.Equals(real, ff, StringComparison.OrdinalIgnoreCase) || (fr != null && string.Equals(real, fr.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
            { why = real + " is a system folder, left alone"; return null; }
        }
        return real;
    }

    // Deletes one file, link or empty folder by handle, only if it really lies inside root.
    // Returns 1 deleted, 0 failed (locked or denied), -1 refused (outside root).
    public static int Delete(string path, string root)
    {
        IntPtr h = CreateFile(@"\\?\" + path, DELETE | FILE_READ_ATTRIBUTES, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
            FLAG_OPEN_REPARSE_POINT | FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h == Invalid) return 0;
        try
        {
            string real = Final(h);
            if (real == null || !real.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return -1;
            uint ex = 0x1 | 0x2 | 0x10;   // DELETE | POSIX_SEMANTICS | IGNORE_READONLY_ATTRIBUTE (Windows 10 1809+)
            if (SetFileInformationByHandle(h, 21, ref ex, 4)) return 1;
            uint del = 1;                 // FileDispositionInfo, older Windows
            return SetFileInformationByHandle(h, 4, ref del, 1) ? 1 : 0;
        }
        finally { CloseHandle(h); }
    }

    // Empties root (files and sub-folders) and keeps root itself. cutoffUtc: keep anything created or
    // changed after it. In a survey, only counts.
    public static void ClearContents(string path, CleanContext ctx, CleanResult r, DateTime? cutoffUtc)
    {
        ClearContents(path, ctx, r, cutoffUtc, null);
    }

    // keepNames: file names to leave wherever they are (e.g. desktop.ini, which holds a folder's display name).
    public static void ClearContents(string path, CleanContext ctx, CleanResult r, DateTime? cutoffUtc, string[] keepNames)
    {
        string why;
        string root = SafeRoot(path, out why);
        if (root == null) { if (why != null && Directory.Exists(path)) r.Note("Skipped: " + why + "."); return; }
        if (ctx.IsKept(root) || ctx.IsKept(path.TrimEnd('\\'))) { r.Note(KeptNote); return; }

        var dirs = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);
        bool deniedNoted = false;
        while (stack.Count > 0)
        {
            ctx.Check();
            string dir = stack.Pop();
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(dir).GetFileSystemInfos(); }
            catch
            {
                if (!deniedNoted) { r.Note("Some folders could not be read and were left alone."); deniedNoted = true; }
                continue;
            }
            foreach (FileSystemInfo e in entries)
            {
                FileAttributes a;
                try { a = e.Attributes; } catch { continue; }
                bool isDir = (a & FileAttributes.Directory) != 0;
                if (ctx.IsKept(e.FullName)) { r.Note(KeptNote); continue; }
                if (CloudOnly(a)) { r.Note(CloudNote); continue; }
                bool isLink = IsLink(e.FullName, a);
                if (isDir && !isLink) { stack.Push(e.FullName); dirs.Add(e.FullName); continue; }

                if (cutoffUtc.HasValue && Newer(e, cutoffUtc.Value)) continue;
                if (keepNames != null && Array.IndexOf(keepNames, e.Name.ToLowerInvariant()) >= 0) continue;
                long size = 0;
                if (!isDir && !isLink) { try { size = ((FileInfo)e).Length; } catch { } }
                if (ctx.Survey) { r.Items++; r.Bytes += size; continue; }
                int done = Delete(e.FullName, root);
                if (done == 1) { r.Items++; r.Bytes += size; }
                else if (done == 0) r.Skipped++;
                else r.Note("A file that led outside the folder was left alone.");
            }
        }

        if (ctx.Survey) return;
        // Deepest folders first; a folder that still holds kept or locked files simply stays.
        for (int i = dirs.Count - 1; i >= 0; i--)
        {
            if (cutoffUtc.HasValue)
            {
                try { if (Directory.GetCreationTimeUtc(dirs[i]) > cutoffUtc.Value) continue; } catch { continue; }
            }
            try { if (Directory.EnumerateFileSystemEntries(dirs[i]).GetEnumerator().MoveNext()) continue; } catch { continue; }
            Delete(dirs[i], root);
        }
    }

    // Deletes the files directly in dir that match one of the patterns (no sub-folders).
    public static void DeleteTopFiles(string dir, string[] patterns, CleanContext ctx, CleanResult r)
    {
        string why;
        string root = SafeRoot(dir, out why);
        if (root == null) { r.Note("Skipped: " + why + "."); return; }
        if (ctx.IsKept(root) || ctx.IsKept(dir.TrimEnd('\\'))) { r.Note(KeptNote); return; }
        foreach (string pattern in patterns)
        {
            FileInfo[] files;
            try { files = new DirectoryInfo(root).GetFiles(pattern, SearchOption.TopDirectoryOnly); }
            catch { r.Note(root + " could not be read."); return; }
            foreach (FileInfo f in files)
            {
                ctx.Check();
                if (IsLink(f.FullName, f.Attributes)) continue;
                if (CloudOnly(f.Attributes)) { r.Note(CloudNote); continue; }
                if (ctx.IsKept(f.FullName)) { r.Note(KeptNote); continue; }
                long size = 0;
                try { size = f.Length; } catch { }
                if (ctx.Survey) { r.Items++; r.Bytes += size; continue; }
                int done = Delete(f.FullName, root);
                if (done == 1) { r.Items++; r.Bytes += size; } else if (done == 0) r.Skipped++;
            }
        }
    }

    // Deletes one named file. Its folder is resolved to its real path and the file must still be in it.
    public static void DeleteOne(string file, CleanContext ctx, CleanResult r)
    {
        try
        {
            if (!File.Exists(file)) return;
            FileAttributes fa = File.GetAttributes(file);
            if (IsLink(file, fa)) return;
            if (CloudOnly(fa)) { r.Note(CloudNote); return; }
            if (ctx.IsKept(file)) { r.Note(KeptNote); return; }
            string dir = RealPath(Path.GetDirectoryName(file), true);
            if (dir == null) return;
            long size = new FileInfo(file).Length;
            if (ctx.Survey) { r.Items++; r.Bytes += size; return; }
            int done = Delete(file, dir.TrimEnd('\\'));
            if (done == 1) { r.Items++; r.Bytes += size; } else if (done == 0) r.Skipped++;
        }
        catch { r.Skipped++; }
    }

    // Removes a whole folder: its contents, then the folder itself once it is empty.
    public static void RemoveFolder(string path, CleanContext ctx, CleanResult r)
    {
        string why;
        string root = SafeRoot(path, out why);
        if (root == null) { if (why != null) r.Note("Skipped: " + why + "."); return; }
        if (ctx.IsKept(root) || ctx.IsKept(path.TrimEnd('\\'))) { r.Note(KeptNote); return; }
        ClearContents(root, ctx, r, null);
        if (ctx.Survey) return;
        try { if (Directory.EnumerateFileSystemEntries(root).GetEnumerator().MoveNext()) return; } catch { return; }
        string parent = RealPath(Path.GetDirectoryName(root), true);
        if (parent != null) Delete(root, parent.TrimEnd('\\'));
    }

    public const string KeptNote = "Items in Never touch folders were left alone.";
    public const string CloudNote = "Files kept only in the cloud were left alone.";

    static bool Newer(FileSystemInfo e, DateTime cutoff)
    {
        try { return e.LastWriteTimeUtc > cutoff || e.CreationTimeUtc > cutoff; }
        catch { return true; }
    }
}

static class Format
{
    public static string Bytes(long b)
    {
        if (b < 1024) return b + " B";
        string[] u = { "KB", "MB", "GB", "TB" };
        double v = b; int i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < u.Length - 1);
        return (v >= 100 ? v.ToString("0") : v.ToString("0.0")) + " " + u[i];
    }

    public static string Count(long n, string one, string many) { return n.ToString("N0") + " " + (n == 1 ? one : many); }

    public static string Ago(DateTime utc)
    {
        TimeSpan t = DateTime.UtcNow - utc;
        if (t.TotalMinutes < 2) return "just now";
        if (t.TotalHours < 1) return (int)t.TotalMinutes + " minutes ago";
        if (t.TotalDays < 1) return (int)t.TotalHours == 1 ? "1 hour ago" : (int)t.TotalHours + " hours ago";
        if (t.TotalDays < 2) return "yesterday";
        return (int)t.TotalDays + " days ago";
    }
}

// ---------------------------------------------------------------------------------------------
// Cleaners
// ---------------------------------------------------------------------------------------------

class TempFilesCleaner : Cleaner
{
    public override string Id { get { return "hygiene.temp-files"; } }
    public override string Name { get { return "Temporary files"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Temp folders for your account and for Windows"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.Part; } }

    static readonly CleanOption Keep = new CleanOption("TempKeep24h", "Keep files from the last 24 hours", true);
    public override CleanOption[] Options { get { return new[] { Keep }; } }

    public override string[] Details
    {
        get { return new[] { "%TEMP%, your account's temp folder", "%WINDIR%\\Temp, the Windows temp folder (needs admin)" }; }
    }

    static string WinTemp { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"); } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        DateTime? cutoff = null;
        if (ctx.Option(Keep.Key, Keep.Default)) cutoff = DateTime.UtcNow.AddHours(-24);

        if (ctx.User)
        {
            // %TEMP% and %LOCALAPPDATA%\Temp are usually the same folder; clean it once.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string p in new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp") })
            {
                string real = Directory.Exists(p) ? FileClean.RealPath(p.TrimEnd('\\'), true) : null;
                if (real == null || !seen.Add(real.TrimEnd('\\'))) continue;
                ctx.Report("Temporary files: " + real);
                FileClean.ClearContents(p, ctx, r, cutoff);
            }
        }
        if (ctx.Admin)
        {
            ctx.Report("Temporary files: " + WinTemp);
            FileClean.ClearContents(WinTemp, ctx, r, cutoff);
        }
        else r.NeedsAdmin = true;
        if (r.Skipped > 0) r.Note(Format.Count(r.Skipped, "file is", "files are") + " in use and will be left.");
    }
}

class PrefetchCleaner : Cleaner
{
    public override string Id { get { return "hygiene.clear-prefetch"; } }
    public override string Name { get { return "Prefetch data"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Records of which programs ran and when"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }
    static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch"); } }
    public override string[] Details { get { return new[] { Dir + "\\*.pf and *.db", "Windows rebuilds these as programs start." }; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        if (!Directory.Exists(Dir)) { r.Note("There is no Prefetch folder."); return; }
        ctx.Report("Prefetch data");
        FileClean.DeleteTopFiles(Dir, new[] { "*.pf", "*.db" }, ctx, r);
        if (r.Skipped > 0) r.Note(Format.Count(r.Skipped, "file is", "files are") + " in use and will be left.");
    }
}

class RecentItemsCleaner : Cleaner
{
    public override string Id { get { return "hygiene.roaming-traces"; } }
    public override string Name { get { return "Recent items and jump lists"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "Recently opened files and folders, and the jump lists in Start and the taskbar"; } }
    public override string Warning { get { return "Items pinned to jump lists are removed too."; } }
    public override Risk Risk { get { return Risk.Medium; } }

    static string AppData { get { return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); } }
    static string[] Dirs
    {
        get
        {
            return new[]
            {
                Path.Combine(AppData, @"Microsoft\Windows\Recent"),
                Path.Combine(AppData, @"Microsoft\Office\Recent"),
            };
        }
    }

    public override string[] Details
    {
        get
        {
            return new[]
            {
                @"%APPDATA%\Microsoft\Windows\Recent, including AutomaticDestinations and CustomDestinations",
                @"%APPDATA%\Microsoft\Office\Recent",
                "Your settings and saved sign-ins are not touched.",
            };
        }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        foreach (string d in Dirs)
        {
            if (!Directory.Exists(d)) continue;
            ctx.Report("Recent items: " + Path.GetFileName(Path.GetDirectoryName(d)) + "\\" + Path.GetFileName(d));
            FileClean.ClearContents(d, ctx, r, null, new[] { "desktop.ini" });
        }
        if (r.Skipped > 0) r.Note(Format.Count(r.Skipped, "item is", "items are") + " in use and will be left.");
    }
}

class ClipboardCleaner : Cleaner
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern int CountClipboardFormats();

    public override string Id { get { return "hygiene.clipboard"; } }
    public override string Name { get { return "Clipboard"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "What is copied now, and the Win+V clipboard history"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override string[] Details
    {
        get { return new[] { "The current clipboard, through the Windows clipboard API", "Win+V history, when it is turned on. Pinned history items are kept by Windows." }; }
    }

    // The history API is WinRT; it needs Windows 10 1809 or later and an STA thread.
    static bool HistoryOn()
    {
        try { return Windows.ApplicationModel.DataTransfer.Clipboard.IsHistoryEnabled(); }
        catch { return false; }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        bool history = HistoryOn();
        if (ctx.Survey)
        {
            if (CountClipboardFormats() > 0) r.Items++;
            if (history) { r.Items++; r.Note("Win+V history is on and will be cleared, except pinned items."); }
            else r.Note("Win+V history is off.");
            return;
        }

        bool emptied = false;
        for (int i = 0; i < 10 && !emptied; i++)
        {
            // Another program may hold the clipboard for a moment; try again briefly.
            if (OpenClipboard(IntPtr.Zero))
            {
                try { emptied = EmptyClipboard(); }
                finally { CloseClipboard(); }
            }
            if (!emptied) Thread.Sleep(50);
        }
        if (emptied) r.Items++;
        else { r.Skipped++; r.Note("Another program was holding the clipboard."); }

        if (history)
        {
            try
            {
                if (Windows.ApplicationModel.DataTransfer.Clipboard.ClearHistory()) r.Items++;
                else r.Note("Windows did not clear the history.");
            }
            catch (Exception ex) { r.Note("The history could not be cleared (" + ex.GetType().Name + ")."); }
        }
    }
}

// Runs a Windows tool from System32 with no window and returns its exit code and output.
static class Tool
{
    public static int Run(string exe, string args, int timeoutMs, out string output)
    {
        output = "";
        string path = Path.Combine(Environment.SystemDirectory, exe);
        if (!File.Exists(path)) { output = exe + " was not found."; return -1; }
        var psi = new System.Diagnostics.ProcessStartInfo(path, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        try
        {
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                string o = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } output = exe + " did not finish."; return -1; }
                output = o + err.Result;
                return p.ExitCode;
            }
        }
        catch (Exception ex) { output = ex.Message; return -1; }
    }
}

class DnsCacheCleaner : Cleaner
{
    public override string Id { get { return "hygiene.dns"; } }
    public override string Name { get { return "DNS cache"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "The list of web and network names this PC looked up recently"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override string[] Details { get { return new[] { "ipconfig /flushdns. Windows looks names up again as they are needed." }; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        string output;
        if (ctx.Survey)
        {
            // Each cached name is followed by a line of dashes, whatever the display language.
            if (Tool.Run("ipconfig.exe", "/displaydns", 30000, out output) != 0)
            {
                // Some Windows builds only list the cache for administrators; flushing it needs no admin.
                r.Items = 1;
                r.Note("Windows only lists the cache to administrators here, so it is counted as one item.");
                return;
            }
            foreach (string line in output.Split('\n'))
                if (line.Trim().Length >= 20 && line.Trim().TrimStart('-').Length == 0) r.Items++;
            return;
        }
        if (Tool.Run("ipconfig.exe", "/flushdns", 30000, out output) == 0) r.Items++;
        else r.Error = "ipconfig /flushdns failed.";
    }
}

// Registry traces under HKCU. Always the signed-in user's own hive (these never run in the admin helper).
static class RegClean
{
    // Removes a whole key and everything under it. Counts the key and its sub-keys.
    public static void DeleteTree(string path, CleanContext ctx, CleanResult r)
    {
        int n;
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(path))
        {
            if (k == null) return;
            n = 1 + CountSubKeys(k);
        }
        if (ctx.Survey) { r.Items += n; return; }
        try { Registry.CurrentUser.DeleteSubKeyTree(path, false); r.Items += n; }
        catch { r.Skipped++; }
    }

    // Removes every value in a key (and, with subKeys, every key under it), keeping the key itself.
    public static void ClearKey(string path, bool subKeys, CleanContext ctx, CleanResult r)
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(path, !ctx.Survey))
        {
            if (k == null) return;
            foreach (string v in k.GetValueNames())
            {
                if (ctx.Survey) { r.Items++; continue; }
                try { k.DeleteValue(v, false); r.Items++; } catch { r.Skipped++; }
            }
            if (!subKeys) return;
            foreach (string s in k.GetSubKeyNames())
            {
                int n;
                using (RegistryKey sk = k.OpenSubKey(s)) n = sk == null ? 0 : 1 + CountSubKeys(sk);
                if (ctx.Survey) { r.Items += n; continue; }
                try { k.DeleteSubKeyTree(s, false); r.Items += n; } catch { r.Skipped++; }
            }
        }
    }

    static int CountSubKeys(RegistryKey k)
    {
        int n = 0;
        foreach (string s in k.GetSubKeyNames())
        {
            try { using (RegistryKey sk = k.OpenSubKey(s)) if (sk != null) n += 1 + CountSubKeys(sk); }
            catch { n++; }
        }
        return n;
    }
}

class ShellbagsCleaner : Cleaner
{
    static readonly string[] Trees =
    {
        @"Software\Microsoft\Windows\Shell\Bags",
        @"Software\Microsoft\Windows\Shell\BagMRU",
        @"Software\Microsoft\Windows\ShellNoRoam\Bags",
        @"Software\Microsoft\Windows\ShellNoRoam\BagMRU",
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\Bags",
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\BagMRU",
    };

    public override string Id { get { return "hygiene.shellbags"; } }
    public override string Name { get { return "Folder history (ShellBags)"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "Explorer's record of every folder you opened, even on drives that are gone"; } }
    public override string Warning { get { return "Explorer forgets each folder's view settings. Fully applied after you sign out."; } }
    public override Risk Risk { get { return Risk.Medium; } }
    public override string[] Details
    {
        get
        {
            var d = new List<string>();
            foreach (string t in Trees) d.Add(@"HKCU\" + t);
            return d.ToArray();
        }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        ctx.Report("Folder history");
        foreach (string t in Trees) { ctx.Check(); RegClean.DeleteTree(t, ctx, r); }
        if (!ctx.Survey && r.Items > 0) r.Note("Explorer may write some entries back until you sign out.");
    }
}

class RunHistoryCleaner : Cleaner
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU";
    public override string Id { get { return "hygiene.run-history"; } }
    public override string Name { get { return "Run box history"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "Commands typed into Win+R"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override string[] Details { get { return new[] { @"HKCU\" + Key }; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        RegClean.ClearKey(Key, false, ctx, r);
    }
}

class SearchHistoryCleaner : Cleaner
{
    const string WordWheel = @"Software\Microsoft\Windows\CurrentVersion\Explorer\WordWheelQuery";
    const string TypedPaths = @"Software\Microsoft\Windows\CurrentVersion\Explorer\TypedPaths";
    public override string Id { get { return "hygiene.search-history"; } }
    public override string Name { get { return "Explorer search and address history"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "Searches typed into File Explorer, and paths typed into its address bar"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override string[] Details { get { return new[] { @"HKCU\" + WordWheel, @"HKCU\" + TypedPaths }; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        RegClean.ClearKey(WordWheel, true, ctx, r);
        RegClean.ClearKey(TypedPaths, false, ctx, r);
    }
}

class MuiCacheCleaner : Cleaner
{
    const string Modern = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
    const string Legacy = @"Software\Microsoft\Windows\ShellNoRoam\MUICache";
    public override string Id { get { return "hygiene.muicache"; } }
    public override string Name { get { return "Program name cache (MUICache)"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "The paths and names of programs that have run on this account"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override string[] Details { get { return new[] { @"HKCU\" + Modern, @"HKCU\" + Legacy, "Windows fills it again as programs run." }; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        RegClean.ClearKey(Modern, false, ctx, r);
        RegClean.ClearKey(Legacy, false, ctx, r);
    }
}

// Overwrites a drive's free space so deleted files cannot be carved back. Live files are never touched:
// it fills free space with its own files inside a fresh hidden folder, then deletes them.
//  1. MFT slack: many tiny files make NTFS reuse the records of deleted files (names and small files).
//  2. Free clusters: large zero-filled files overwrite the data of deleted files.
// It always keeps 512 MB free, and always removes its own files, including when stopped.
class ShredCleaner : Cleaner
{
    const long Reserve = 512L * 1024 * 1024;
    const long MftHeadroom = 32L * 1024 * 1024;
    const int MftCap = 400000;
    const int Buffer = 8 * 1024 * 1024;
    const long ChunkFile = 1L * 1024 * 1024 * 1024;

    public override string Id { get { return "hygiene.shred-freespace"; } }
    public override string Name { get { return "Wipe free space"; } }
    public override string Group { get { return "Deep clean"; } }
    public override string Touches { get { return "Overwrites the free space on a drive so deleted files cannot be recovered"; } }
    public override string Warning { get { return "Slow: it writes the whole free space once. Asks again before it starts."; } }
    public override Risk Risk { get { return Risk.High; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }
    public override bool DefaultOn { get { return false; } }

    static readonly CleanOption Retrim = new CleanOption("ShredRetrim", "Retrim afterwards (SSD)", true);

    public static DriveInfo[] Drives()
    {
        var list = new List<DriveInfo>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat == "NTFS") list.Add(d); } catch { }
        }
        return list.ToArray();
    }

    static string Letter(DriveInfo d) { return d.Name.Substring(0, 1).ToUpperInvariant(); }

    // One on/off option per fixed NTFS drive, worked out on each side (the helper only accepts its own).
    public override CleanOption[] Options
    {
        get
        {
            var o = new List<CleanOption>();
            string system = Path.GetPathRoot(Environment.SystemDirectory).Substring(0, 1).ToUpperInvariant();
            foreach (DriveInfo d in Drives())
            {
                string l = Letter(d);
                o.Add(new CleanOption("ShredDrive." + l, "Drive " + l + ": (" + (Disk.IsSsd(l) ? "SSD" : "hard disk") + ", " + Format.Bytes(d.AvailableFreeSpace) + " free)", l == system));
            }
            o.Add(Retrim);
            return o.ToArray();
        }
    }

    public override string[] Details
    {
        get
        {
            return new[]
            {
                "Writes into <drive>\\.bosun-wipe-<random>, then deletes it. Existing files are not touched.",
                "Keeps 512 MB free throughout. Stopping removes the fill files at once.",
                "On an SSD, Windows and the drive may keep copies this cannot reach; Retrim then lets the drive discard the fill.",
            };
        }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        foreach (DriveInfo d in Drives())
        {
            string l = Letter(d);
            if (!ctx.Option("ShredDrive." + l, false)) continue;
            ctx.Check();
            bool ssd = Disk.IsSsd(l);
            long wipe = Math.Max(0, d.AvailableFreeSpace - Reserve);
            if (ctx.Survey)
            {
                r.Items++;
                r.Bytes += wipe;
                if (ssd) r.Note("Drive " + l + ": is an SSD. Windows and the drive may keep copies this cannot reach.");
                continue;
            }
            WipeDrive(d, ctx, r);
            if (ssd && ctx.Option(Retrim.Key, true))
            {
                ctx.Report("Retrimming " + l + ":");
                string output;
                if (Tool.Run("defrag.exe", l + ": /L", 3600000, out output) != 0) r.Note("Retrim of " + l + ": did not finish.");
            }
        }
        if (r.Items == 0 && r.Bytes == 0 && ctx.Survey) r.Note("No drive is selected.");
    }

    static void WipeDrive(DriveInfo d, CleanContext ctx, CleanResult r)
    {
        string l = Letter(d);
        string work = Path.Combine(d.RootDirectory.FullName, ".bosun-wipe-" + Guid.NewGuid().ToString("N").Substring(0, 12));
        var made = new List<string>();
        try
        {
            Directory.CreateDirectory(work);
            // A fresh random name; refuse if it somehow is not a plain folder.
            if ((File.GetAttributes(work) & FileAttributes.ReparsePoint) != 0) { r.Error = "The work folder was not a plain folder."; return; }
            try { File.SetAttributes(work, FileAttributes.Directory | FileAttributes.Hidden); } catch { }

            // 1. MFT slack, first: capped, so it leaves room for the fill.
            // It stops once NTFS starts growing the MFT: by then every free record has been reused, and
            // more tiny files would only enlarge the MFT for good (it never shrinks).
            var tiny = new byte[16];
            long mft0 = Disk.MftSize(l);
            int n = 0;
            while (n < MftCap)
            {
                if (n % 1024 == 0)
                {
                    ctx.Check();
                    d = new DriveInfo(d.Name);
                    if (d.AvailableFreeSpace <= Reserve + MftHeadroom) break;
                    if (mft0 > 0 && Disk.MftSize(l) > mft0) break;
                    if (n % 20480 == 0) ctx.Report("Wiping " + l + ": file records " + n.ToString("N0"));
                }
                string f = Path.Combine(work, "m" + n);
                try { File.WriteAllBytes(f, tiny); } catch (IOException) { break; }
                made.Add(f);
                n++;
            }
            r.Items += n;

            // 2. Free clusters, down to the reserve.
            var buffer = new byte[Buffer];
            long written = 0;
            int chunk = 0;
            bool full = false;
            while (!full)
            {
                ctx.Check();
                d = new DriveInfo(d.Name);
                if (d.AvailableFreeSpace <= Reserve) break;
                string f = Path.Combine(work, "f" + chunk++);
                made.Add(f);
                using (var fs = new FileStream(f, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    long inFile = 0, sinceCheck = 0;
                    while (inFile < ChunkFile)
                    {
                        if (sinceCheck >= 64L * 1024 * 1024)
                        {
                            ctx.Check();
                            sinceCheck = 0;
                            d = new DriveInfo(d.Name);
                            ctx.Report("Wiping " + l + ": " + Format.Bytes(written) + " written, " + Format.Bytes(Math.Max(0, d.AvailableFreeSpace - Reserve)) + " to go");
                        }
                        long room = new DriveInfo(d.Name).AvailableFreeSpace - Reserve;
                        if (room <= 0) { full = true; break; }
                        int size = (int)Math.Min(buffer.Length, Math.Min(room, ChunkFile - inFile));
                        try { fs.Write(buffer, 0, size); }
                        catch (IOException) { full = true; break; }
                        inFile += size; sinceCheck += size; written += size;
                    }
                }
            }
            r.Bytes += written;
        }
        finally
        {
            // Always give the space back, stopped or not. Only the files this run made.
            ctx.Report("Removing the fill files on " + l + ":");
            foreach (string f in made) { try { File.Delete(f); } catch { } }
            try { Directory.Delete(work, false); } catch { }
            if (Directory.Exists(work)) r.Note(work + " could not be removed; delete it to get the space back.");
        }
    }
}

// Whether a drive is an SSD: Windows reports "no seek penalty" for solid-state drives.
static class Disk
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFile(string path, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(IntPtr h, uint code, ref PropertyQuery inBuf, int inSize, out SeekPenalty outBuf, int outSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)] struct PropertyQuery { public int PropertyId, QueryType; public byte Extra; }
    [StructLayout(LayoutKind.Sequential)] struct SeekPenalty { public int Version, Size; [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty; }

    static readonly Dictionary<string, bool> cache = new Dictionary<string, bool>();

    public static bool IsSsd(string letter)
    {
        lock (cache)
        {
            bool v;
            if (cache.TryGetValue(letter, out v)) return v;
            v = Query(letter);
            cache[letter] = v;
            return v;
        }
    }

    // The NTFS master file table's current size (FSCTL_GET_NTFS_VOLUME_DATA), or 0 if unknown. Needs admin.
    public static long MftSize(string letter)
    {
        IntPtr h = CreateFile(@"\\.\" + letter + ":", 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h == new IntPtr(-1)) return 0;
        try
        {
            var buf = new byte[128];
            int got;
            if (!VolumeData(h, 0x00090064, IntPtr.Zero, 0, buf, buf.Length, out got, IntPtr.Zero) || got < 64) return 0;
            return BitConverter.ToInt64(buf, 56);   // MftValidDataLength
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    static extern bool VolumeData(IntPtr h, uint code, IntPtr inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

    static bool Query(string letter)
    {
        IntPtr h = CreateFile(@"\\.\" + letter + ":", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h == new IntPtr(-1)) return false;
        try
        {
            var q = new PropertyQuery { PropertyId = 7, QueryType = 0 };   // StorageDeviceSeekPenaltyProperty
            SeekPenalty sp;
            int got;
            if (!DeviceIoControl(h, 0x2D1400, ref q, Marshal.SizeOf(q), out sp, Marshal.SizeOf(typeof(SeekPenalty)), out got, IntPtr.Zero)) return false;
            return !sp.IncursSeekPenalty;
        }
        finally { CloseHandle(h); }
    }
}

// A themed yes/no box, used before anything High risk runs.
class ConfirmDialog : Form
{
    public static bool Ask(IWin32Window owner, string title, string[] lines, string yes)
    {
        using (var f = new ConfirmDialog(title, lines, yes)) return f.ShowDialog(owner) == DialogResult.OK;
    }

    ConfirmDialog(string title, string[] lines, string yes)
    {
        Text = "Bosun";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Surface;
        Font = Theme.Ui;
        int w = Theme.S(460), pad = Theme.S(22), y = pad;
        var head = new Label { Text = title, Font = Theme.TileTitle, ForeColor = Theme.Text, AutoSize = false, Location = new Point(pad, y), Size = new Size(w - pad * 2, Theme.S(28)) };
        Controls.Add(head);
        y += Theme.S(38);
        foreach (string line in lines)
        {
            Size s = TextRenderer.MeasureText(line, Theme.Ui, new Size(w - pad * 2, 0), TextFormatFlags.WordBreak);
            Controls.Add(new Label { Text = line, ForeColor = Theme.Muted, AutoSize = false, Location = new Point(pad, y), Size = new Size(w - pad * 2, s.Height + Theme.S(2)) });
            y += s.Height + Theme.S(8);
        }
        y += Theme.S(10);
        var ok = new FlatButton { Primary = true, Text = yes, Height = Theme.S(38), DialogResult = DialogResult.OK };
        ok.Width = TextRenderer.MeasureText(yes, ok.Font).Width + Theme.S(36);
        var no = new FlatButton { Outline = true, Text = "Cancel", Height = Theme.S(38), Width = Theme.S(100), DialogResult = DialogResult.Cancel };
        ok.Location = new Point(w - pad - ok.Width, y);
        no.Location = new Point(ok.Left - Theme.S(10) - no.Width, y);
        Controls.Add(ok); Controls.Add(no);
        AcceptButton = no;      // Enter cancels: the safe answer is the default
        CancelButton = no;
        ClientSize = new Size(w, y + ok.Height + pad);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = Theme.Dark ? 1 : 0;
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
        int cap = Theme.ColorRef(Theme.Surface), text = Theme.ColorRef(Theme.Text);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_CAPTION_COLOR, ref cap, 4);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TEXT_COLOR, ref text, 4);
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); ActiveControl = null; }
}

// Shared: whether any of the named programs is running (caches are skipped while their program runs).
static class Procs
{
    public static string Running(params string[] names)
    {
        foreach (string n in names)
        {
            try
            {
                System.Diagnostics.Process[] p = System.Diagnostics.Process.GetProcessesByName(n);
                bool any = p.Length > 0;
                foreach (System.Diagnostics.Process x in p) x.Dispose();
                if (any) return n;
            }
            catch { }
        }
        return null;
    }
}

class RecycleBinCleaner : Cleaner
{
    [StructLayout(LayoutKind.Sequential)]
    struct QueryInfo { public int cbSize; public long Size; public long Items; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref QueryInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

    public override string Id { get { return "hygiene.recycle-bin"; } }
    public override string Name { get { return "Recycle Bin"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Everything in the Recycle Bin, on every drive"; } }
    public override string Warning { get { return "Files in the Recycle Bin cannot be restored afterwards."; } }
    public override Risk Risk { get { return Risk.Medium; } }
    public override string[] Details { get { return new[] { "The Recycle Bin of each drive, emptied through Windows (no prompt, no sound)." }; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        var q = new QueryInfo { cbSize = Marshal.SizeOf(typeof(QueryInfo)) };
        if (SHQueryRecycleBin(null, ref q) != 0) { r.Note("The Recycle Bin could not be read."); return; }
        if (ctx.Survey || q.Items == 0) { r.Items = q.Items; r.Bytes = q.Size; return; }
        int hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);   // no confirmation, no progress, no sound
        if (hr == 0) { r.Items = q.Items; r.Bytes = q.Size; }
        else r.Error = "Windows could not empty the Recycle Bin (0x" + hr.ToString("X8") + ").";
    }
}

class ThumbnailCacheCleaner : Cleaner
{
    public override string Id { get { return "hygiene.thumbcache"; } }
    public override string Name { get { return "Thumbnail and icon cache"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Explorer's saved picture previews and icons"; } }
    public override Risk Risk { get { return Risk.Low; } }
    static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer"); } }
    public override string[] Details
    {
        get { return new[] { @"%LOCALAPPDATA%\Microsoft\Windows\Explorer\thumbcache_*.db and iconcache_*.db", "Explorer keeps most of them open; those are freed after you sign out." }; }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User || !Directory.Exists(Dir)) return;
        FileClean.DeleteTopFiles(Dir, new[] { "thumbcache_*.db", "iconcache_*.db" }, ctx, r);
        if (r.Skipped > 0) r.Note(Format.Count(r.Skipped, "file is", "files are") + " in use by Explorer and will be left until you sign out.");
    }
}

class CrashDumpsCleaner : Cleaner
{
    public override string Id { get { return "hygiene.crash-dumps"; } }
    public override string Name { get { return "Crash dumps"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Memory dumps saved when programs or Windows crashed"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.Part; } }
    static string Win { get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows); } }
    public override string[] Details
    {
        get { return new[] { @"%LOCALAPPDATA%\CrashDumps", @"%WINDIR%\Minidump\*.dmp (needs admin)", @"%WINDIR%\MEMORY.DMP (needs admin)" }; }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (ctx.User)
        {
            string user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps");
            if (Directory.Exists(user)) FileClean.ClearContents(user, ctx, r, null);
        }
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        string mini = Path.Combine(Win, "Minidump");
        if (Directory.Exists(mini)) FileClean.DeleteTopFiles(mini, new[] { "*.dmp" }, ctx, r);
        FileClean.DeleteOne(Path.Combine(Win, "MEMORY.DMP"), ctx, r);
    }
}

class ErrorReportsCleaner : Cleaner
{
    public override string Id { get { return "hygiene.wer"; } }
    public override string Name { get { return "Error reports"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Windows Error Reporting files waiting to be sent, or already sent"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.Part; } }
    public override string[] Details
    {
        get
        {
            return new[]
            {
                @"%LOCALAPPDATA%\Microsoft\Windows\WER\ReportArchive and ReportQueue",
                @"%PROGRAMDATA%\Microsoft\Windows\WER\ReportArchive and ReportQueue (needs admin)",
            };
        }
    }

    static void Clear(string baseDir, CleanContext ctx, CleanResult r)
    {
        foreach (string sub in new[] { "ReportArchive", "ReportQueue" })
        {
            string d = Path.Combine(baseDir, @"Microsoft\Windows\WER\" + sub);
            if (Directory.Exists(d)) FileClean.ClearContents(d, ctx, r, null);
        }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (ctx.User) Clear(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ctx, r);
        if (ctx.Admin) Clear(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ctx, r);
        else r.NeedsAdmin = true;
    }
}

class ShaderCacheCleaner : Cleaner
{
    public override string Id { get { return "hygiene.shader-cache"; } }
    public override string Name { get { return "Graphics shader caches"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Compiled graphics shaders kept by DirectX and the graphics driver"; } }
    public override string Warning { get { return "Games may stutter once while the caches are rebuilt."; } }
    public override Risk Risk { get { return Risk.Low; } }
    static readonly string[] Dirs = { "D3DSCache", @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"AMD\DxCache", @"AMD\GLCache", @"Intel\ShaderCache" };
    public override string[] Details
    {
        get
        {
            var d = new List<string>();
            foreach (string s in Dirs) d.Add(@"%LOCALAPPDATA%\" + s);
            return d.ToArray();
        }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string s in Dirs)
        {
            string d = Path.Combine(local, s);
            if (Directory.Exists(d)) FileClean.ClearContents(d, ctx, r, null);
        }
        if (r.Skipped > 0) r.Note(Format.Count(r.Skipped, "file is", "files are") + " in use by a running game or app and will be left.");
    }
}

class BrowserCacheCleaner : Cleaner
{
    // Chromium browsers: (name, process, User Data folder under %LOCALAPPDATA%).
    static readonly string[][] Chromium =
    {
        new[] { "Edge", "msedge", @"Microsoft\Edge\User Data" },
        new[] { "Chrome", "chrome", @"Google\Chrome\User Data" },
        new[] { "Brave", "brave", @"BraveSoftware\Brave-Browser\User Data" },
        new[] { "Vivaldi", "vivaldi", @"Vivaldi\User Data" },
    };
    static readonly string[] CacheDirs = { "Cache", "Code Cache", "GPUCache" };

    public override string Id { get { return "hygiene.browser-cache"; } }
    public override string Name { get { return "Browser caches"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Cached web pages and images in Edge, Chrome, Brave, Vivaldi and Firefox"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override string[] Details
    {
        get
        {
            return new[]
            {
                "Only the Cache, Code Cache and GPUCache folders of each browser profile, and Firefox's cache2.",
                "Never cookies, history, saved passwords or open tabs: you stay signed in.",
                "A browser that is open is skipped; close it first to clean it.",
            };
        }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string[] b in Chromium)
        {
            string data = Path.Combine(local, b[2]);
            if (!Directory.Exists(data)) continue;
            if (!ctx.Survey && Procs.Running(b[1]) != null) { r.Note(b[0] + " is open, so it was skipped. Close it to clean it."); continue; }
            if (ctx.Survey && Procs.Running(b[1]) != null) r.Note(b[0] + " is open and will be skipped unless you close it.");
            string[] profiles;
            try { profiles = Directory.GetDirectories(data); } catch { continue; }
            foreach (string p in profiles)
            {
                string name = Path.GetFileName(p);
                if (name != "Default" && !name.StartsWith("Profile ") && name != "Guest Profile") continue;
                foreach (string c in CacheDirs)
                {
                    string d = Path.Combine(p, c);
                    if (Directory.Exists(d)) FileClean.ClearContents(d, ctx, r, null);
                }
            }
        }
        string ff = Path.Combine(local, @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(ff))
        {
            bool open = Procs.Running("firefox") != null;
            if (open) r.Note(ctx.Survey ? "Firefox is open and will be skipped unless you close it." : "Firefox is open, so it was skipped. Close it to clean it.");
            if (!open || ctx.Survey)
            {
                string[] profiles;
                try { profiles = Directory.GetDirectories(ff); } catch { profiles = new string[0]; }
                foreach (string p in profiles)
                {
                    string d = Path.Combine(p, "cache2");
                    if (Directory.Exists(d)) FileClean.ClearContents(d, ctx, r, null);
                }
            }
        }
    }
}

class AppCacheCleaner : Cleaner
{
    // (name, process, folder under %APPDATA%)
    static readonly string[][] Apps =
    {
        new[] { "Discord", "Discord", "discord" },
        new[] { "VS Code", "Code", "Code" },
        new[] { "Teams (classic)", "Teams", @"Microsoft\Teams" },
        new[] { "Slack", "slack", "Slack" },
    };
    static readonly string[] CacheDirs = { "Cache", "Code Cache", "GPUCache" };

    public override string Id { get { return "hygiene.app-cache"; } }
    public override string Name { get { return "App caches"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Cached content in Discord, VS Code, Teams (classic) and Slack"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override string[] Details
    {
        get
        {
            return new[]
            {
                @"%APPDATA%\<app>\Cache, Code Cache and GPUCache only. Sign-ins and settings stay.",
                "An app that is open is skipped; close it first to clean it.",
            };
        }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (string[] a in Apps)
        {
            string root = Path.Combine(roaming, a[2]);
            if (!Directory.Exists(root)) continue;
            if (Procs.Running(a[1]) != null)
            {
                r.Note(ctx.Survey ? a[0] + " is open and will be skipped unless you close it." : a[0] + " is open, so it was skipped. Close it to clean it.");
                if (!ctx.Survey) continue;
            }
            foreach (string c in CacheDirs)
            {
                string d = Path.Combine(root, c);
                if (Directory.Exists(d)) FileClean.ClearContents(d, ctx, r, null);
            }
        }
    }
}

class DeliveryOptimizationCleaner : Cleaner
{
    static string Cache
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"); }
    }

    public override string Id { get { return "hygiene.delivery-opt"; } }
    public override string Name { get { return "Delivery Optimization cache"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Pieces of Windows and Store updates kept to share with other PCs"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }
    public override string[] Details
    {
        get { return new[] { "Cleared with Windows' own Delete-DeliveryOptimizationCache.", @"%WINDIR%\ServiceProfiles\NetworkService\...\DeliveryOptimization\Cache" }; }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        if (ctx.Survey)
        {
            if (Directory.Exists(Cache)) FileClean.ClearContents(Cache, ctx, r, null);
            return;
        }
        var before = new CleanResult();
        var count = new CleanContext { Survey = true, Admin = true, User = false };
        if (Directory.Exists(Cache)) FileClean.ClearContents(Cache, count, before, null);
        string o;
        int code = Tool.Run(@"WindowsPowerShell\v1.0\powershell.exe", "-NoProfile -NonInteractive -Command Delete-DeliveryOptimizationCache -Force", 600000, out o);
        if (code != 0) { r.Error = "Windows could not clear the cache."; return; }
        var after = new CleanResult();
        if (Directory.Exists(Cache)) FileClean.ClearContents(Cache, count, after, null);
        r.Items = Math.Max(0, before.Items - after.Items);
        r.Bytes = Math.Max(0, before.Bytes - after.Bytes);
    }
}

class UpdateCacheCleaner : Cleaner
{
    static string Download { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"SoftwareDistribution\Download"); } }

    public override string Id { get { return "hygiene.update-cache"; } }
    public override string Name { get { return "Windows Update downloads"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Update files Windows already downloaded"; } }
    public override string Warning { get { return "An update that was waiting to install downloads again."; } }
    public override Risk Risk { get { return Risk.Medium; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }
    public override string[] Details
    {
        get { return new[] { @"%WINDIR%\SoftwareDistribution\Download", "Windows Update and BITS are stopped while it runs, then started again.", "Skipped while an update is installing." }; }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        if (!Directory.Exists(Download)) return;
        // TiWorker runs only while Windows is installing; TrustedInstaller also idles for a while after any servicing.
        if (Procs.Running("TiWorker") != null)
        {
            r.Note("Windows is installing updates now, so this was " + (ctx.Survey ? "counted but will be skipped." : "skipped."));
            if (!ctx.Survey) return;
        }
        if (ctx.Survey) { FileClean.ClearContents(Download, ctx, r, null); return; }
        string o;
        Tool.Run("net.exe", "stop wuauserv /y", 120000, out o);
        Tool.Run("net.exe", "stop bits /y", 120000, out o);
        try { FileClean.ClearContents(Download, ctx, r, null); }
        finally
        {
            Tool.Run("net.exe", "start bits", 120000, out o);
            Tool.Run("net.exe", "start wuauserv", 120000, out o);
        }
    }
}

class ComponentStoreCleaner : Cleaner
{
    public override string Id { get { return "hygiene.component-store"; } }
    public override string Name { get { return "Old Windows components"; } }
    public override string Group { get { return "Files and caches"; } }
    public override string Touches { get { return "Superseded versions of Windows components kept after updates"; } }
    public override string Warning { get { return "Slow: it can take many minutes. Installed updates can no longer be uninstalled afterwards."; } }
    public override Risk Risk { get { return Risk.Medium; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }
    public override string[] Details
    {
        get { return new[] { "Survey: DISM /Online /Cleanup-Image /AnalyzeComponentStore", "Clean: DISM /Online /Cleanup-Image /StartComponentCleanup" }; }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        string o;
        if (ctx.Survey)
        {
            ctx.Report("Old Windows components: asking DISM");
            if (Tool.Run("Dism.exe", "/Online /Cleanup-Image /AnalyzeComponentStore /English", 1800000, out o) != 0) { r.Note(DismReason(o, "DISM could not analyse the component store.")); return; }
            foreach (string line in o.Split('\n'))
            {
                string l = line.Trim();
                if (l.StartsWith("Number of Reclaimable Packages", StringComparison.OrdinalIgnoreCase))
                {
                    long n;
                    if (long.TryParse(l.Substring(l.LastIndexOf(':') + 1).Trim(), out n)) r.Items = n;
                }
                if (l.StartsWith("Component Store Cleanup Recommended", StringComparison.OrdinalIgnoreCase))
                    r.Note("DISM: cleanup recommended: " + l.Substring(l.LastIndexOf(':') + 1).Trim() + ".");
            }
            return;
        }
        ctx.Report("Old Windows components: DISM is cleaning (this can take a while)");
        if (Tool.Run("Dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", 7200000, out o) == 0) r.Items = Math.Max(1, r.Items);
        else r.Error = DismReason(o, "DISM did not finish the cleanup.");
    }

    // DISM's own "Error: N" line and the message after it, e.g. "DISM error 2: The system cannot find the file specified."
    static string DismReason(string output, string fallback)
    {
        string[] lines = (output ?? "").Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string l = lines[i].Trim();
            if (!l.StartsWith("Error:", StringComparison.OrdinalIgnoreCase)) continue;
            string next = "";
            for (int j = i + 1; j < lines.Length && next.Length == 0; j++) next = lines[j].Trim();
            return "DISM error " + l.Substring(6).Trim() + (next.Length > 0 ? ": " + next : ".");
        }
        return fallback;
    }
}

class UserAssistCleaner : Cleaner
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
    public override string Id { get { return "hygiene.userassist"; } }
    public override string Name { get { return "Program use counts (UserAssist)"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "How often and when each program and shortcut was opened from Explorer and Start"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override string[] Details { get { return new[] { @"HKCU\" + Key + @"\{...}\Count" }; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        string[] guids;
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key))
        {
            if (k == null) return;
            guids = k.GetSubKeyNames();
        }
        foreach (string g in guids) RegClean.ClearKey(Key + "\\" + g + "\\Count", false, ctx, r);
    }
}

class RecentDocsCleaner : Cleaner
{
    const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    public override string Id { get { return "hygiene.recentdocs"; } }
    public override string Name { get { return "Recent files lists"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "Files and folders recently opened, including in Open and Save dialogs"; } }
    public override Risk Risk { get { return Risk.Low; } }
    public override string[] Details
    {
        get { return new[] { @"HKCU\...\Explorer\RecentDocs", @"HKCU\...\Explorer\ComDlg32\OpenSavePidlMRU", @"HKCU\...\Explorer\ComDlg32\LastVisitedPidlMRU" }; }
    }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;
        RegClean.ClearKey(Explorer + @"\RecentDocs", true, ctx, r);
        RegClean.ClearKey(Explorer + @"\ComDlg32\OpenSavePidlMRU", true, ctx, r);
        RegClean.ClearKey(Explorer + @"\ComDlg32\LastVisitedPidlMRU", false, ctx, r);
    }
}

class ActivityHistoryCleaner : Cleaner
{
    public override string Id { get { return "hygiene.activity"; } }
    public override string Name { get { return "Activity history"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "Windows' timeline of apps, files and sites you used"; } }
    public override string Warning { get { return "The Connected Devices service keeps it open; it is freed after you sign out."; } }
    public override Risk Risk { get { return Risk.Medium; } }
    static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ConnectedDevicesPlatform"); } }
    public override string[] Details { get { return new[] { @"%LOCALAPPDATA%\ConnectedDevicesPlatform\*\ActivitiesCache.db*" }; } }

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User || !Directory.Exists(Dir)) return;
        string[] subs;
        try { subs = Directory.GetDirectories(Dir); } catch { return; }
        foreach (string s in subs)
        {
            try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
            FileClean.DeleteTopFiles(s, new[] { "ActivitiesCache.db*" }, ctx, r);
        }
        if (r.Skipped > 0) r.Note(Format.Count(r.Skipped, "file is", "files are") + " held by Windows and will be left until you sign out.");
    }
}

// Runs one cleaner: the parts that need no admin here, the admin part in the elevated helper
// (or here too when Bosun itself runs as administrator).
static class Runner
{
    public static void RunOne(Cleaner c, CleanContext ctx, CleanResult res)
    {
        ctx.Admin = Elevation.IsAdmin;
        if (c.Admin != AdminNeed.All || Elevation.IsAdmin) c.Run(ctx, res);
        else res.NeedsAdmin = true;
        if (!Elevation.IsAdmin && c.Admin != AdminNeed.None)
        {
            ctx.Check();
            var opts = new Dictionary<string, bool>();
            foreach (CleanOption o in c.Options) opts[o.Key] = ctx.Option(o.Key, o.Default);
            var values = new Dictionary<string, string>(ctx.Values);
            if (ctx.Keep.Count > 0)
                values["Keep"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", ctx.Keep.ToArray())));
            res.Add(Helper.Run(c.Id, ctx.Survey, opts, values, ctx.Progress));
            if (ctx.Cancel) throw new OperationCanceledException();
        }
    }

    // Bosun.exe --survey id[,id...]: counts only and prints one line per item (for checks and scripts).
    public static int SurveyCli(string ids)
    {
        int bad = 0;
        foreach (string id in ids.Split(','))
        {
            Cleaner c = Cleaners.Find(id.Trim());
            if (c == null) { Console.WriteLine(id + "\tunknown"); bad++; continue; }
            var ctx = new CleanContext { Survey = true };
            ctx.LoadKeep(Folders.NeverTouch());
            foreach (CleanOption o in c.Options) ctx.Options[o.Key] = o.Value;
            var r = new CleanResult { Id = c.Id };
            try { RunOne(c, ctx, r); }
            catch (Exception ex) { r.Error = ex.Message; }
            Console.WriteLine(c.Id + "\titems=" + r.Items + "\tbytes=" + r.Bytes + "\tskipped=" + r.Skipped +
                "\tneeds-admin=" + (r.NeedsAdmin ? "yes" : "no") + (r.Error != null ? "\terror=" + r.Error : "") +
                (r.Notes.Count > 0 ? "\tnotes=" + string.Join(" | ", r.Notes.ToArray()) : ""));
            if (r.Error != null) bad++;
        }
        Helper.Stop();
        return bad == 0 ? 0 : 1;
    }
}

// ---------------------------------------------------------------------------------------------
// Page
// ---------------------------------------------------------------------------------------------

class HygieneDeck : IDeck
{
    public string Id { get { return "hygiene"; } }
    public string Title { get { return "Hygiene"; } }
    public string Glyph { get { return Theme.GlyphHygiene; } }
    public DeckPage CreatePage(MainForm host) { return new HygienePage(host); }

    public string Status(out bool warm)
    {
        warm = false;
        string last = Settings.Get("HygieneLastClean", null);
        DateTime t;
        if (last != null && DateTime.TryParse(last, null, System.Globalization.DateTimeStyles.RoundtripKind, out t))
            return "Last cleaned " + Format.Ago(t.ToUniversalTime());
        return "Not cleaned yet";
    }
}

// One cleaner: checkbox, name, risk, what it touches, options, and the survey or clean result.
class CleanRow : Control
{
    public readonly Cleaner C;
    public bool Checked;
    public bool Expanded;
    public CleanResult Result;
    public bool ResultIsClean;
    public string Busy;
    public event EventHandler Changed;
    public event EventHandler Resized;
    readonly List<Rectangle> optionRects = new List<Rectangle>();
    Rectangle checkRect, chevronRect;
    bool hover;

    public CleanRow(Cleaner c)
    {
        C = c;
        Checked = Settings.Get("Sel." + c.Id, c.DefaultOn ? "1" : "0") == "1";
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.CheckButton;
        AccessibleName = c.Name;
        Height = WantedHeight();
    }

    public int WantedHeight()
    {
        int h = Theme.S(66) + C.Options.Length * Theme.S(26);
        if (C.Warning != null) h += Theme.S(20);
        if (Expanded) h += Theme.S(10) + DetailLines().Count * Theme.S(19);
        return h;
    }

    List<string> DetailLines()
    {
        var lines = new List<string>(C.Details);
        if (Result != null) foreach (string n in Result.Notes) lines.Add(n);
        if (Result != null && Result.NeedsAdmin) lines.Add("Parts that need admin were not " + (ResultIsClean ? "cleaned" : "counted") + ".");
        return lines;
    }

    public void SetResult(CleanResult r, bool clean)
    {
        Result = r; ResultIsClean = clean; Busy = null;
        Height = WantedHeight();
        Invalidate();
        if (Resized != null) Resized(this, EventArgs.Empty);
    }

    public void SetChecked(bool on)
    {
        if (Checked == on) return;
        Checked = on;
        Settings.Set("Sel." + C.Id, on ? "1" : "0");
        AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        Invalidate();
    }

    public void ResetOptions()
    {
        foreach (CleanOption o in C.Options) Settings.Set("Opt." + o.Key, o.Default ? "1" : "0");
        Invalidate();
    }

    void Toggle()
    {
        Checked = !Checked;
        Settings.Set("Sel." + C.Id, Checked ? "1" : "0");
        AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        Invalidate();
        if (Changed != null) Changed(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new RectangleF(Theme.S(14) + 0.5f, Theme.S(3) + 0.5f, Width - Theme.S(28) - 1, Height - Theme.S(6) - 1);
        float radius = Theme.S(8);
        Theme.FillRound(g, Theme.Surface, card, radius);
        Theme.DrawRound(g, Focused ? Theme.Accent : hover ? Theme.BorderStrong : Theme.Border, card, radius, Focused ? 1.5f : 1f);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

        // Checkbox
        int cb = Theme.S(18);
        checkRect = new Rectangle((int)card.X + Theme.S(14), (int)card.Y + Theme.S(14), cb, cb);
        DrawCheck(g, checkRect, Checked);

        // Result on the right.
        int rx = (int)card.Right - Theme.S(16);
        int resultW = Theme.S(150);
        string big = null, small = null;
        Color bigColor = Theme.Text;
        if (Busy != null) { big = Busy; bigColor = Theme.Muted; }
        else if (Result != null)
        {
            if (Result.Error != null) { big = "Failed"; small = Result.Error; bigColor = Theme.Error; }
            else
            {
                bool counts = Result.Bytes > 0 || C.Admin != AdminNeed.None || Result.Items > 0;
                big = Result.Bytes > 0 ? Format.Bytes(Result.Bytes) : Format.Count(Result.Items, "item", "items");
                if (ResultIsClean) { big = (Result.Bytes > 0 ? "Freed " : "Cleared ") + big; bigColor = Theme.OkText; }
                small = Result.Bytes > 0 ? Format.Count(Result.Items, "item", "items") : null;
                if (Result.Skipped > 0) small = (small != null ? small + ", " : "") + Result.Skipped.ToString("N0") + " in use";
                if (!counts) big = "Nothing to clean";
            }
        }
        if (big != null)
            TextRenderer.DrawText(g, big, Theme.UiSemibold, new Rectangle(rx - resultW, (int)card.Y + Theme.S(11), resultW, Theme.S(22)), bigColor, flags | TextFormatFlags.Right);
        if (small != null)
            TextRenderer.DrawText(g, small, Theme.Small, new Rectangle(rx - resultW, (int)card.Y + Theme.S(33), resultW, Theme.S(18)), Theme.Muted, flags | TextFormatFlags.Right);

        // Name, risk chip, admin shield.
        int tx = checkRect.Right + Theme.S(14);
        int textRight = rx - resultW - Theme.S(10);
        var measure = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        Size ns = TextRenderer.MeasureText(g, C.Name, Theme.UiSemibold, Size.Empty, measure);
        int nameW = Math.Min(ns.Width, Math.Max(10, textRight - tx - Theme.S(120)));
        TextRenderer.DrawText(g, C.Name, Theme.UiSemibold, new Rectangle(tx, (int)card.Y + Theme.S(10), nameW + Theme.S(2), Theme.S(22)), Theme.Text, flags | TextFormatFlags.VerticalCenter);
        int cx = tx + nameW + Theme.S(10);
        string risk = C.Risk == Risk.Low ? "Low" : C.Risk == Risk.Medium ? "Medium" : "High";
        Color rb = C.Risk == Risk.Low ? Theme.OkSoft : C.Risk == Risk.Medium ? Theme.WarmSoft : Theme.BadSoft;
        Color rt = C.Risk == Risk.Low ? Theme.OkText : C.Risk == Risk.Medium ? Theme.WarmText : Theme.BadText;
        Size rs = TextRenderer.MeasureText(g, risk, Theme.SmallSemibold, Size.Empty, measure);
        var chip = new Rectangle(cx, (int)card.Y + Theme.S(11), rs.Width + Theme.S(16), Theme.S(20));
        Theme.FillRound(g, rb, chip, chip.Height / 2f);
        TextRenderer.DrawText(g, risk, Theme.SmallSemibold, chip, rt, flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (C.Admin != AdminNeed.None)
            TextRenderer.DrawText(g, Theme.GlyphShield, Theme.Icons, new Rectangle(chip.Right + Theme.S(6), chip.Top, Theme.S(20), chip.Height), Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        int y = (int)card.Y + Theme.S(34);
        TextRenderer.DrawText(g, C.Touches, Theme.Small, new Rectangle(tx, y, textRight - tx, Theme.S(18)), Theme.Muted, flags);
        y += Theme.S(22);

        if (C.Warning != null)
        {
            TextRenderer.DrawText(g, C.Warning, Theme.Small, new Rectangle(tx, y, (int)card.Right - tx - Theme.S(16), Theme.S(18)), Theme.WarmText, flags);
            y += Theme.S(20);
        }

        optionRects.Clear();
        foreach (CleanOption o in C.Options)
        {
            int ob = Theme.S(15);
            var box = new Rectangle(tx, y + Theme.S(3), ob, ob);
            DrawCheck(g, box, o.Value);
            Size os = TextRenderer.MeasureText(g, o.Label, Theme.Small, Size.Empty, measure);
            TextRenderer.DrawText(g, o.Label, Theme.Small, new Rectangle(box.Right + Theme.S(8), y, os.Width + Theme.S(4), Theme.S(21)), Theme.Text, flags | TextFormatFlags.VerticalCenter);
            optionRects.Add(new Rectangle(box.X - Theme.S(2), y, box.Width + Theme.S(12) + os.Width, Theme.S(21)));
            y += Theme.S(26);
        }

        // Chevron: show the exact paths and any notes.
        chevronRect = new Rectangle((int)card.Right - Theme.S(34), (int)card.Bottom - Theme.S(26), Theme.S(22), Theme.S(20));
        TextRenderer.DrawText(g, Expanded ? Theme.GlyphUp : Theme.GlyphDown, Theme.IconsSmall, chevronRect, Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        if (Expanded)
        {
            y += Theme.S(4);
            foreach (string line in DetailLines())
            {
                TextRenderer.DrawText(g, line, Theme.Small, new Rectangle(tx, y, (int)card.Right - tx - Theme.S(44), Theme.S(18)), Theme.Muted, flags | TextFormatFlags.PathEllipsis);
                y += Theme.S(19);
            }
        }
    }

    public static void DrawCheck(Graphics g, Rectangle r, bool on)
    {
        if (on)
        {
            Theme.FillRound(g, Theme.Accent, r, Theme.S(4));
            TextRenderer.DrawText(g, Theme.GlyphCheck, Theme.IconsSmall, r, Theme.OnAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
        else
        {
            Theme.FillRound(g, Theme.Field, r, Theme.S(4));
            Theme.DrawRound(g, Theme.BorderStrong, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.S(4), 1f);
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        Focus();
        if (e.Button != MouseButtons.Left) return;
        for (int i = 0; i < optionRects.Count; i++)
            if (optionRects[i].Contains(e.Location))
            {
                CleanOption o = C.Options[i];
                Settings.Set("Opt." + o.Key, o.Value ? "0" : "1");
                Invalidate();
                if (Changed != null) Changed(this, EventArgs.Empty);
                return;
            }
        if (chevronRect.Contains(e.Location)) { SetExpanded(!Expanded); return; }
        Toggle();
    }

    public void SetExpanded(bool on)
    {
        Expanded = on;
        Height = WantedHeight();
        Invalidate();
        if (Resized != null) Resized(this, EventArgs.Empty);
    }

    protected override bool IsInputKey(Keys k) { return k == Keys.Space || k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space) { Toggle(); e.Handled = true; e.SuppressKeyPress = true; }
        if (e.KeyCode == Keys.Right && !Expanded) { SetExpanded(true); e.Handled = true; }
        if (e.KeyCode == Keys.Left && Expanded) { SetExpanded(false); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

// A checkbox drawn in the palette (the stock one stays light in dark mode).
class CheckLine : Control
{
    bool on;
    public event EventHandler Changed;

    public CheckLine(string text)
    {
        Text = text;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.CheckButton;
        AccessibleName = text;
    }

    public bool Checked { get { return on; } set { if (on != value) { on = value; Invalidate(); } } }

    void Flip() { on = !on; Invalidate(); if (Changed != null) Changed(this, EventArgs.Empty); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int box = Theme.S(15);
        var r = new Rectangle(Theme.S(2), (Height - box) / 2, box, box);
        CleanRow.DrawCheck(g, r, on);
        TextRenderer.DrawText(g, Text, Theme.Small, new Rectangle(r.Right + Theme.S(8), 0, Width - r.Right - Theme.S(8), Height), Focused ? Theme.Accent : Theme.Text,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    protected override void OnMouseClick(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) Flip(); base.OnMouseClick(e); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Space || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) { Flip(); e.Handled = true; } base.OnKeyDown(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

// Progress for a run of items. Finished items fill the bar; the item in progress gets a lighter
// segment with a band sweeping across it, so a long single step (DISM, a wipe) visibly keeps going.
class ProgressStrip : Control
{
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 40 };
    int total = 1, done;
    string verb = "", current = "";
    DateTime started;
    float sweep;

    public ProgressStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.ProgressBar;
        tick.Tick += delegate { sweep = (sweep + 0.015f) % 1.4f; Invalidate(); };
        Visible = false;
    }

    public void Begin(int items, string verb)
    {
        total = Math.Max(1, items); done = 0; this.verb = verb; current = "";
        started = DateTime.UtcNow; sweep = 0;
        Visible = true;
        tick.Start();
        Invalidate();
    }

    // index: how many items are finished; name: the one now running.
    public void Step(int index, string name)
    {
        done = Math.Min(index, total); current = name;
        AccessibleName = verb + " " + name + ", " + (done + 1) + " of " + total;
        Invalidate();
    }

    public void End() { tick.Stop(); Visible = false; }

    protected override void Dispose(bool disposing) { if (disposing) tick.Dispose(); base.Dispose(disposing); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        TimeSpan t = DateTime.UtcNow - started;
        string elapsed = (int)t.TotalMinutes + ":" + t.Seconds.ToString("00");
        Size es = TextRenderer.MeasureText(elapsed, Theme.Small);
        string caption = verb + (current.Length > 0 ? " " + current : "") + ", " + Math.Min(done + 1, total) + " of " + total;
        TextRenderer.DrawText(g, caption, Theme.SmallSemibold, new Rectangle(0, 0, Width - es.Width - Theme.S(8), Theme.S(18)), Theme.Text, flags);
        TextRenderer.DrawText(g, elapsed, Theme.Small, new Rectangle(Width - es.Width, 0, es.Width, Theme.S(18)), Theme.Muted, flags | TextFormatFlags.Right);

        var bar = new RectangleF(0, Theme.S(22), Width - 1, Theme.S(8));
        float r = bar.Height / 2;
        Theme.FillRound(g, Theme.ChipBg, bar, r);
        float doneW = bar.Width * done / total, segW = bar.Width / total;
        if (doneW > 0) Theme.FillRound(g, Theme.Accent, new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, doneW), bar.Height), r);
        if (done < total)
        {
            var seg = new RectangleF(bar.X + doneW, bar.Y, segW, bar.Height);
            Theme.FillRound(g, Theme.AccentSoft, seg, r);
            // the sweeping band, clipped to the running item's segment
            float bandW = Math.Max(Theme.S(14), seg.Width * 0.35f);
            float x = seg.X - bandW + (seg.Width + bandW) * Math.Min(1f, sweep);
            RectangleF band = RectangleF.Intersect(seg, new RectangleF(x, seg.Y, bandW, seg.Height));
            if (band.Width > 1) Theme.FillRound(g, Theme.Accent, band, r);
        }
    }
}

class HygienePage : DeckPage
{
    readonly ProgressStrip progress = new ProgressStrip();
    readonly FlatButton foldersButton = new FlatButton();
    readonly FlatButton selectAll = new FlatButton(), selectNone = new FlatButton();
    readonly FlatButton plansButton = new FlatButton();
    readonly Panel scroll = new Panel();
    readonly Panel footer = new Panel();
    readonly Label summary = new Label();
    readonly FlatButton survey = new FlatButton();
    readonly FlatButton clean = new FlatButton();
    readonly CheckLine anchor = new CheckLine("Make a restore point first");
    bool anchorSetByUser;
    readonly List<CleanRow> rows = new List<CleanRow>();
    readonly List<Label> headings = new List<Label>();
    string surveyedFor;              // selection + options the last survey covered
    Thread worker;
    CleanContext running;
    bool lastWasClean;
    string anchorLine;

    public HygienePage(MainForm host) : base(host)
    {
        scroll.Dock = DockStyle.Fill;
        scroll.AutoScroll = true;
        scroll.Resize += delegate { LayoutRows(); };
        string group = null;
        foreach (Cleaner c in Cleaners.All)
        {
            if (c.Group != group)
            {
                group = c.Group;
                var h = new Label { Text = group, Font = Theme.SmallSemibold, AutoSize = false, Height = Theme.S(30), TextAlign = ContentAlignment.BottomLeft };
                headings.Add(h);
                scroll.Controls.Add(h);
            }
            var row = new CleanRow(c);
            row.Changed += delegate { LayoutRows(); UpdateButtons(); };
            row.Resized += delegate { LayoutRows(); };
            row.KeyDown += RowKeys;
            row.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right) RowMenu((CleanRow)s, e.Location); };
            rows.Add(row);
            scroll.Controls.Add(row);
        }

        foldersButton.Outline = true;
        foldersButton.Text = "Folders...";
        foldersButton.Font = Theme.Small;
        foldersButton.Size = new Size(Theme.S(84), Theme.S(30));
        foldersButton.Click += delegate { EditFolders(); };
        host.Tips.SetToolTip(foldersButton, "Where Deep scan looks, and folders Hygiene never touches");
        foreach (FlatButton b in new[] { selectAll, selectNone })
        {
            b.Outline = true;
            b.Font = Theme.Small;
            b.Size = new Size(Theme.S(96), Theme.S(30));
        }
        selectAll.Text = "Select all";
        selectNone.Text = "Deselect all";
        selectAll.Click += delegate { SelectAll(true); };
        selectNone.Click += delegate { SelectAll(false); };
        host.Tips.SetToolTip(selectAll, "Tick every item (Ctrl+A)");
        plansButton.Outline = true;
        plansButton.Font = Theme.Small;
        plansButton.Text = "Plans";
        plansButton.Size = new Size(Theme.S(72), Theme.S(30));
        plansButton.Click += delegate { PlansMenu(); };
        host.Tips.SetToolTip(plansButton, "Save what is ticked as a plan, or load one. Bosun.exe --execute1 runs Plan 1.");
        host.Tips.SetToolTip(selectNone, "Untick every item (Ctrl+Shift+A)");

        footer.Dock = DockStyle.Bottom;
        footer.Height = Theme.S(92);
        footer.Paint += (s, e) => { using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
        footer.Resize += delegate { LayoutFooter(); };
        summary.AutoSize = false;
        summary.AutoEllipsis = true;
        summary.TextAlign = ContentAlignment.MiddleLeft;
        survey.Outline = true;
        survey.Text = "Survey";
        survey.Height = Theme.S(40);
        survey.Width = Theme.S(110);
        survey.Click += delegate { Start(true); };
        clean.Primary = true;
        clean.Text = "Clean";
        clean.Height = Theme.S(40);
        clean.Width = Theme.S(110);
        clean.Click += delegate { if (worker != null) Stop(); else Start(false); };
        host.Tips.SetToolTip(survey, "Count what would be cleaned. Nothing is changed.");
        anchor.Changed += delegate { anchorSetByUser = true; };
        host.Tips.SetToolTip(anchor, "A System Restore point before cleaning (needs admin). On by default when a Medium or High item is ticked.");
        footer.Controls.Add(anchor);
        footer.Controls.Add(progress);
        footer.Controls.Add(summary);
        footer.Controls.Add(survey);
        footer.Controls.Add(clean);

        Controls.Add(scroll);
        Controls.Add(footer);
        UpdateButtons();
    }

    public override IButtonControl Accept { get { return null; } }
    public override void FocusFirst() { if (rows.Count > 0) rows[0].Focus(); }
    public override Control[] HeaderControls { get { return new Control[] { plansButton, selectAll, selectNone, foldersButton }; } }

    void PlansMenu()
    {
        bool idle = worker == null;
        List<Plan> saved = Plans.All();
        ContextMenuStrip menu = Menus.New();
        foreach (Plan p in saved)
        {
            Plan plan = p;
            Menus.Add(menu, "Load " + p.Title + "  (" + Format.Count(p.Count, "item", "items") + ")", idle, () => LoadPlan(plan));
        }
        if (saved.Count == 0) Menus.Add(menu, "No plans saved yet", false, () => { });
        menu.Items.Add(new ToolStripSeparator());
        var save = new ToolStripMenuItem("Save the ticked items as") { Enabled = idle };
        for (int n = 1; n <= Plans.Max; n++)
        {
            int number = n;
            Plan old = Plans.Load(n);
            save.DropDownItems.Add(old != null ? old.Title + " (replace)" : "Plan " + n, null, delegate { SavePlan(number, old); });
        }
        save.DropDown.Renderer = new ThemedRenderer();
        menu.Items.Add(save);
        if (saved.Count > 0)
        {
            var copy = new ToolStripMenuItem("Copy the command line for");
            var del = new ToolStripMenuItem("Delete") { Enabled = idle };
            foreach (Plan p in saved)
            {
                Plan plan = p;
                copy.DropDownItems.Add(p.Title + "   --execute" + p.Number, null, delegate
                {
                    Menus.Copy(Plans.CommandLine(plan.Number));
                    summary.Text = "Copied the command line for " + plan.Title + ".";
                });
                del.DropDownItems.Add(p.Title, null, delegate { Plans.Delete(plan.Number); summary.Text = "Deleted " + plan.Title + "."; });
            }
            copy.DropDown.Renderer = new ThemedRenderer();
            del.DropDown.Renderer = new ThemedRenderer();
            menu.Items.Add(copy);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(del);
        }
        Menus.Show(menu, plansButton, new Point(0, plansButton.Height));
    }

    void SavePlan(int n, Plan old)
    {
        string arg = Plans.Ticked();
        if (arg == null) { summary.Text = "Nothing is ticked. Tick what the plan should clean first."; return; }
        string name = AskText.Ask(Host, "Save plan " + n, "A name for this plan, e.g. Weekly tidy. Bosun.exe --execute" + n + " runs it.",
            old != null ? old.Name : "Plan " + n);
        if (name == null) return;
        name = name.Trim();
        var p = new Plan { Number = n, Name = name.Length > 0 ? name : "Plan " + n, Arg = arg, Anchor = anchor.Checked };
        Plans.Save(p);
        summary.Text = "Saved " + p.Title + ": " + Format.Count(p.Count, "item", "items") + ". Bosun.exe --execute" + n + " runs it.";
    }

    void LoadPlan(Plan p)
    {
        if (worker != null) return;
        Dictionary<string, bool> opts;
        List<Cleaner> items = p.Items(out opts);
        if (items == null) return;
        foreach (KeyValuePair<string, bool> kv in opts) Settings.Set("Opt." + kv.Key, kv.Value ? "1" : "0");
        foreach (CleanRow r in rows) { r.SetChecked(items.Contains(r.C)); r.Invalidate(); }
        anchor.Checked = p.Anchor;
        anchorSetByUser = true;
        UpdateButtons();
        summary.Text = "Loaded " + p.Title + ". Survey to see what it would clean.";
    }

    public override bool HandleKey(KeyEventArgs e)
    {
        if (e.Control && !e.Alt && e.KeyCode == Keys.A && !(Host.ActiveControl is TextBoxBase))
        {
            SelectAll(!e.Shift);
            e.SuppressKeyPress = true;
            return true;
        }
        return base.HandleKey(e);
    }

    void SelectAll(bool on)
    {
        if (worker != null) return;
        foreach (CleanRow r in rows) r.SetChecked(on);
        UpdateButtons();
    }

    void RowMenu(CleanRow row, Point at)
    {
        bool idle = worker == null;
        var menu = new ContextMenuStrip { Renderer = new ThemedRenderer(), Font = Theme.Ui, ShowImageMargin = false };
        Func<string, bool, Action, ToolStripItem> add = (text, enabled, act) =>
        {
            ToolStripItem i = menu.Items.Add(text, null, delegate { act(); });
            i.Enabled = enabled;
            return i;
        };
        add(row.Checked ? "Deselect" : "Select", idle, () => { row.SetChecked(!row.Checked); UpdateButtons(); });
        add("Select only this", idle, () => { foreach (CleanRow r in rows) r.SetChecked(r == row); UpdateButtons(); });
        add("Select all", idle, () => SelectAll(true));
        add("Deselect all", idle, () => SelectAll(false));
        menu.Items.Add(new ToolStripSeparator());
        add("Survey only this", idle, () => Start(true, new List<CleanRow> { row }));
        add(row.Expanded ? "Hide details" : "Show details", true, () => row.SetExpanded(!row.Expanded));
        if (row.C.Options.Length > 0) add("Reset its options", idle, () => { row.ResetOptions(); UpdateButtons(); });
        add("Copy result", row.Result != null, () => CopyResult(row));
        if (row.C is DeepScanCleaner)
        {
            menu.Items.Add(new ToolStripSeparator());
            add("Found items...", idle && DeepScanCleaner.LastFound.Count > 0, ShowFound);
        }
        menu.Items.Add(new ToolStripSeparator());
        add("Folders...", idle, EditFolders);
        menu.Closed += delegate { Post(() => menu.Dispose()); };
        menu.Show(row, at);
    }

    void CopyResult(CleanRow row)
    {
        if (row.Result == null) return;
        CleanResult r = row.Result;
        var sb = new StringBuilder();
        sb.Append(row.C.Name).Append(": ");
        if (r.Error != null) sb.Append("failed, ").Append(r.Error);
        else sb.Append(row.ResultIsClean ? "cleaned " : "would clean ").Append(Format.Count(r.Items, "item", "items"))
               .Append(r.Bytes > 0 ? ", " + Format.Bytes(r.Bytes) : "").Append(r.Skipped > 0 ? ", " + r.Skipped.ToString("N0") + " in use" : "");
        sb.AppendLine();
        foreach (string n in r.Notes) sb.Append("  ").AppendLine(n);
        try { Clipboard.SetText(sb.ToString()); } catch (System.Runtime.InteropServices.ExternalException) { }
    }

    void ShowFound()
    {
        using (var d = new FoundDialog(DeepScanCleaner.LastFound))
        {
            d.ShowDialog(Host);
            if (!d.KeptAny) return;
        }
        surveyedFor = null;     // Never touch changed: survey again before a clean
        UpdateButtons();
    }

    void EditFolders()
    {
        if (worker != null) return;
        using (var d = new FoldersDialog())
        {
            if (d.ShowDialog(Host) != DialogResult.OK) return;
            d.Save();
        }
        surveyedFor = null;     // what a clean would touch may have changed: survey again first
        UpdateButtons();
    }

    public override string BusyWith
    {
        get { return worker != null && running != null && !running.Survey ? "Cleaning is running." : null; }
    }

    public override void Leaving() { if (worker != null) Stop(); }

    public override void ApplyTheme()
    {
        base.ApplyTheme();
        scroll.BackColor = Theme.Bg;
        footer.BackColor = Theme.Surface;
        summary.ForeColor = Theme.Muted;
        anchor.Invalidate();
        foreach (Label h in headings) h.ForeColor = Theme.Muted;
    }

    public override void ApplyChrome()
    {
        if (scroll.IsHandleCreated) Native.SetWindowTheme(scroll.Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
    }

    void LayoutRows()
    {
        int y = scroll.AutoScrollPosition.Y + Theme.S(6);
        int w = scroll.ClientSize.Width;
        int hi = 0;
        string group = null;
        foreach (CleanRow r in rows)
        {
            if (r.C.Group != group)
            {
                group = r.C.Group;
                Label h = headings[hi++];
                h.SetBounds(Theme.S(16), y, w - Theme.S(32), Theme.S(30));
                y += Theme.S(34);
            }
            r.SetBounds(0, y, w, r.WantedHeight());
            y += r.Height;
        }
    }

    void LayoutFooter()
    {
        clean.Location = new Point(footer.Width - Theme.S(20) - clean.Width, (footer.Height - clean.Height) / 2);
        survey.Location = new Point(clean.Left - Theme.S(10) - survey.Width, clean.Top);
        anchor.SetBounds(Theme.S(18), Theme.S(12), Math.Max(10, survey.Left - Theme.S(40)), Theme.S(24));
        progress.SetBounds(Theme.S(20), Theme.S(10), Math.Max(10, survey.Left - Theme.S(40)), Theme.S(32));
        summary.SetBounds(Theme.S(20), anchor.Bottom + Theme.S(2), Math.Max(10, survey.Left - Theme.S(40)), footer.Height - anchor.Bottom - Theme.S(14));
    }

    string Selection() { return SelectionOf(rows.FindAll(r => r.Checked)); }

    static string SelectionOf(List<CleanRow> chosenRows)
    {
        var sb = new StringBuilder();
        foreach (CleanRow r in chosenRows)
        {
            sb.Append(r.C.Id);
            foreach (CleanOption o in r.C.Options) sb.Append(o.Key).Append(o.Value ? "1" : "0");
            sb.Append(';');
        }
        return sb.ToString();
    }

    void UpdateButtons()
    {
        if (worker != null) return;
        string sel = Selection();
        bool any = sel.Length > 0;
        survey.Enabled = any;
        clean.Text = "Clean";
        clean.Enabled = any && sel == surveyedFor;

        int n = 0, admin = 0; long bytes = 0; bool have = true, risky = false;
        foreach (CleanRow r in rows)
        {
            if (!r.Checked) continue;
            n++;
            if (r.C.Risk != Risk.Low) risky = true;
            if (r.C.Admin != AdminNeed.None) admin++;
            if (r.Result != null && !r.ResultIsClean) bytes += r.Result.Bytes; else have = false;
        }
        if (!anchorSetByUser) anchor.Checked = risky;
        if (!any) summary.Text = "Nothing selected.";
        else if (sel != surveyedFor) summary.Text = "Selected: " + Format.Count(n, "item", "items") + ". Survey first to see what would go.";
        else summary.Text = "Selected: " + Format.Count(n, "item", "items") + (have ? ", " + Format.Bytes(bytes) : "") + "." +
            (admin > 0 && !Elevation.IsAdmin ? " " + admin + " need admin." : "");
    }

    void RowKeys(object sender, KeyEventArgs e)
    {
        int i = rows.IndexOf((CleanRow)sender);
        if (e.KeyCode == Keys.Down && i + 1 < rows.Count) { rows[i + 1].Focus(); scroll.ScrollControlIntoView(rows[i + 1]); e.Handled = true; }
        if (e.KeyCode == Keys.Up && i > 0) { rows[i - 1].Focus(); scroll.ScrollControlIntoView(rows[i - 1]); e.Handled = true; }
        if (e.KeyCode == Keys.Apps || (e.KeyCode == Keys.F10 && e.Shift)) { RowMenu(rows[i], new Point(Theme.S(48), Theme.S(36))); e.Handled = true; }
    }

    // Runs the selection on a worker thread: a survey (count only) or a clean.
    void Start(bool surveyOnly) { Start(surveyOnly, null); }

    // only: run just these rows (a survey of one item from its menu), whatever is ticked.
    void Start(bool surveyOnly, List<CleanRow> only)
    {
        if (worker != null) return;
        if (only != null && !surveyOnly) return;
        var chosen = only ?? rows.FindAll(r => r.Checked);
        string sel = SelectionOf(chosen);
        if (sel.Length == 0) return;
        if (!surveyOnly && sel != surveyedFor) return;   // survey before scrub
        if (!surveyOnly && !ConfirmHighRisk()) return;
        var ctx = new CleanContext { Survey = surveyOnly, User = true };
        ctx.LoadKeep(Folders.NeverTouch());
        foreach (CleanRow r in chosen) foreach (CleanOption o in r.C.Options) ctx.Options[o.Key] = o.Value;
        ctx.Progress = text => Post((Action)(() => { summary.Text = text; }));
        running = ctx;

        foreach (CleanRow r in chosen) { r.Busy = surveyOnly ? "Counting..." : "Waiting..."; r.Invalidate(); }
        survey.Enabled = false;
        clean.Text = "Stop";
        clean.Enabled = true;
        summary.Text = surveyOnly ? "Surveying..." : "Cleaning...";

        bool anchorFirst = !surveyOnly && anchor.Checked;
        int steps = chosen.Count + (anchorFirst ? 1 : 0);
        anchor.Visible = false;
        progress.Begin(steps, surveyOnly ? "Surveying" : "Cleaning");
        worker = new Thread(() =>
        {
            var results = new Dictionary<string, CleanResult>();
            bool cancelled = false;
            int index = 0;
            if (anchorFirst)
            {
                Post((Action)(() => progress.Step(0, "Restore point")));
                index = 1;
                bool made;
                string line = Anchors.Drop(true, out made);
                Post((Action)(() => { anchorLine = line; summary.Text = line; }));
            }
            foreach (CleanRow r in chosen)
            {
                var res = new CleanResult { Id = r.C.Id };
                CleanRow row = r;
                int at = index++;
                Post((Action)(() => { row.Busy = surveyOnly ? "Counting..." : "Cleaning..."; row.Invalidate(); progress.Step(at, row.C.Name); }));
                try { Runner.RunOne(r.C, ctx, res); }
                catch (OperationCanceledException) { cancelled = true; }
                catch (Exception ex) { res.Error = ex.Message; }
                results[r.C.Id] = res;
                CleanResult done = res;
                Post((Action)(() => row.SetResult(done, !surveyOnly)));
                if (cancelled) break;
            }
            Post((Action)(() => Finished(surveyOnly, sel, results, cancelled, chosen)));
        });
        worker.IsBackground = true;
        worker.SetApartmentState(ApartmentState.STA);   // the UAC prompt for the admin helper
        worker.Start();
        Changed();
    }

    bool ConfirmHighRisk()
    {
        var lines = new List<string>();
        foreach (CleanRow r in rows)
        {
            if (!r.Checked || r.C.Risk != Risk.High) continue;
            string amount = r.C is ShredCleaner && r.Result != null && r.Result.Bytes > 0 ? " It will write about " + Format.Bytes(r.Result.Bytes) + "." : "";
            lines.Add(r.C.Name + ": " + r.C.Touches.ToLowerInvariant() + "." + amount);
            if (r.Result != null) foreach (string n in r.Result.Notes) lines.Add(n);
        }
        if (lines.Count == 0) return true;
        if (rows.Exists(x => x.Checked && x.C is ShredCleaner)) lines.Add("You can stop the wipe at any time; its own files are removed straight away.");
        lines.Add("This cannot be undone.");
        return ConfirmDialog.Ask(Host, "Start the High risk items?", lines.ToArray(), "Start");
    }

    void Stop()
    {
        if (running != null) running.Cancel = true;
        Helper.Cancel();
        clean.Enabled = false;
        summary.Text = "Stopping...";
    }

    void Finished(bool surveyOnly, string sel, Dictionary<string, CleanResult> results, bool cancelled, List<CleanRow> chosen)
    {
        worker = null;
        running = null;
        progress.End();
        anchor.Visible = true;
        Changed();
        foreach (CleanRow r in chosen) if (!results.ContainsKey(r.C.Id)) { r.Busy = null; r.Invalidate(); }
        long bytes = 0, items = 0, skipped = 0; int admin = 0, failed = 0;
        foreach (CleanResult res in results.Values)
        {
            bytes += res.Bytes; items += res.Items; skipped += res.Skipped;
            if (res.NeedsAdmin) admin++;
            if (res.Error != null) failed++;
        }

        lastWasClean = !surveyOnly;
        if (!surveyOnly) foreach (KeyValuePair<string, CleanResult> kv in results) Logbook.Write(kv.Key, Logbook.Result(kv.Value) + (cancelled ? " (stopped)" : ""));
        string text;
        if (surveyOnly)
        {
            surveyedFor = cancelled ? null : sel;
            Settings.Set("HygieneLastSurvey", DateTime.UtcNow.ToString("o"));
            text = cancelled ? "Survey stopped." : "Would clean " + Format.Count(items, "item", "items") + (bytes > 0 ? ", " + Format.Bytes(bytes) : "") + ".";
        }
        else
        {
            surveyedFor = null;       // the next clean needs a fresh survey
            Settings.Set("HygieneLastClean", DateTime.UtcNow.ToString("o"));
            text = (cancelled ? "Stopped. " : "") + "Cleaned " + Format.Count(items, "item", "items") + (bytes > 0 ? ", freed " + Format.Bytes(bytes) : "") + ".";
        }
        if (skipped > 0) text += " " + skipped.ToString("N0") + " in use, left in place.";
        if (admin > 0) text += Helper.Declined ? " Admin was declined, so parts that need it were skipped." : " Parts that need admin were skipped.";
        if (failed > 0) text += " " + failed + " failed.";
        if (!surveyOnly && anchorLine != null) text = anchorLine + " " + text;
        anchorLine = null;
        summary.Text = text;
        clean.Text = "Clean";
        survey.Enabled = true;
        clean.Enabled = surveyOnly && !cancelled && Selection() == surveyedFor;
        LayoutRows();
        if (!surveyOnly) UpdateButtonsKeepText();
    }

    void UpdateButtonsKeepText()
    {
        string keep = summary.Text;
        UpdateButtons();
        summary.Text = keep;
    }
}
