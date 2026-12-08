// Deep scan: searches the folders the owner chooses (the profile until that list is changed) for leftovers
// that tools make again on their own: project dependency folders, Python and Angular caches, Vim swap
// files, thumbnail and Office temp files, backup copies. Each kind is its own option.
//
// It never goes inside AppData, a profile's dot-folders (tool homes such as .vscode or .npm keep their
// own node_modules), .git, Windows, Program Files, Never touch folders or a link, and never inside a
// dependency tree it does not remove. Folders synced to the cloud are searched only when asked.
// Everything it finds is deleted through FileClean, with the same checks as every other item.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

class DeepFind
{
    public string Kind, Path;
    public long Bytes, Items;
    public bool Folder;
}

class DeepScanCleaner : Cleaner
{
    public override string Id { get { return "hygiene.deep-scan"; } }
    public override string Name { get { return "Deep scan"; } }
    public override string Group { get { return "Deep clean"; } }
    public override string Touches { get { return "Build caches, dependency folders and leftover files in your own folders"; } }
    public override Risk Risk { get { return Risk.Medium; } }
    public override string Warning { get { return "It deletes from your own folders: after a survey, check what it found under the arrow."; } }

    public static readonly CleanOption Node = new CleanOption("DeepNode", "Project node_modules folders (npm install brings them back)", false);
    public static readonly CleanOption Venv = new CleanOption("DeepVenv", "Python virtual environments (folders with a pyvenv.cfg)", false);
    public static readonly CleanOption Pycache = new CleanOption("DeepPycache", "Python bytecode caches (__pycache__)", true);
    public static readonly CleanOption Angular = new CleanOption("DeepAngular", "Angular build caches (.angular)", true);
    public static readonly CleanOption Vim = new CleanOption("DeepVim", "Vim swap files (.swp, .swo, .swn)", true);
    public static readonly CleanOption Junk = new CleanOption("DeepJunk", "Thumbs.db, .DS_Store and Office temp files", true);
    public static readonly CleanOption Backup = new CleanOption("DeepBackup", "Backup copies (*.bak, name.ext~)", false);
    public static readonly CleanOption Cloud = new CleanOption("DeepCloud", "Also search folders synced to the cloud, such as OneDrive", false);
    public override CleanOption[] Options { get { return new[] { Node, Venv, Pycache, Angular, Vim, Junk, Backup, Cloud }; } }

    public override string[] Details
    {
        get
        {
            var d = new List<string>();
            List<string> look = Folders.DeepScanIn();
            if (look.Count == 0) d.Add("No folders to look in yet: add one under Folders...");
            foreach (string f in look) d.Add("Looks in " + Folders.Show(f));
            d.Add("Never inside AppData, dot-folders in a profile, .git, Windows, Program Files, links or Never touch folders");
            d.Add("node_modules only next to a package.json; .angular only in an Angular workspace");
            return d.ToArray();
        }
    }

    // What the last survey or clean found, for the list of found items.
    public static List<DeepFind> LastFound = new List<DeepFind>();

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.User) return;   // never in the admin helper: these are the owner's own folders
        var s = new DeepScan(ctx, r)
        {
            Node = ctx.Option(Node.Key, Node.Default),
            Venv = ctx.Option(Venv.Key, Venv.Default),
            Pycache = ctx.Option(Pycache.Key, Pycache.Default),
            Angular = ctx.Option(Angular.Key, Angular.Default),
            Vim = ctx.Option(Vim.Key, Vim.Default),
            Junk = ctx.Option(Junk.Key, Junk.Default),
            Backup = ctx.Option(Backup.Key, Backup.Default),
            Cloud = ctx.Option(Cloud.Key, Cloud.Default),
        };
        try { s.Run(Folders.DeepScanIn()); }
        finally { s.Summarize(); LastFound = s.Found; }
    }
}

class DeepScan
{
    public bool Node, Venv, Pycache, Angular, Vim, Junk, Backup, Cloud;
    public readonly List<DeepFind> Found = new List<DeepFind>();

    readonly CleanContext ctx;
    readonly CleanResult r;
    readonly string usersDir, profile;
    readonly HashSet<string> systemDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    bool vimRunning, vimLeft, cloudSkipped, cloudOnly, unreadable;
    int lastReport;

    static readonly string[] DriveRootSkips =
    {
        "$recycle.bin", "system volume information", "recovery", "$winreagent", "$sysreset", "config.msi",
        "windows.old", "$windows.~bt", "$windows.~ws", "msocache", "perflogs",
    };
    static readonly string[] FolderKinds = { "node_modules", "venv", "__pycache__", ".angular" };
    static readonly string[] FileKinds = { "Vim swap", "Thumbs and temp", "Backup" };
    static readonly Regex OfficeTemp = new Regex(@"^(~wr[a-z]\d{4}|ppt\d{4})\.tmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Tilde = new Regex(@"\.[A-Za-z0-9]{1,4}~$", RegexOptions.CultureInvariant);

    public DeepScan(CleanContext ctx, CleanResult r)
    {
        this.ctx = ctx;
        this.r = r;
        profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        usersDir = Path.GetDirectoryName(profile);
        foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
        {
            string p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p)) systemDirs.Add(p.TrimEnd('\\'));
        }
    }

    public void Run(List<string> roots)
    {
        if (roots.Count == 0) { r.Note("Deep scan has no folders to look in. Add one under Folders..."); return; }
        if (Vim) vimRunning = Procs.Running("vim", "gvim", "nvim", "nvim-qt") != null;

        // Resolve each folder once, and drop one that lies inside another on the list.
        var starts = new List<KeyValuePair<string, string>>();   // as given (full), real
        foreach (string given in roots)
        {
            string full;
            try { full = Path.GetFullPath(given).TrimEnd('\\'); }
            catch { r.Note("Skipped: " + given + " is not a valid path."); continue; }
            if (full.EndsWith(":")) full += "\\";
            if (!Directory.Exists(full)) { r.Note("Skipped: " + Folders.Show(full) + " does not exist."); continue; }
            if (ctx.IsKept(full.TrimEnd('\\'))) { r.Note(FileClean.KeptNote); continue; }
            FileAttributes a;
            try { a = File.GetAttributes(full); } catch { unreadable = true; continue; }
            if (FileClean.IsLink(full, a)) { r.Note("Skipped: " + Folders.Show(full) + " is a link."); continue; }
            string real = FileClean.RealPath(full, true);
            if (real == null) { unreadable = true; continue; }
            real = real.TrimEnd('\\');
            // The list lives in HKCU and a scheduled clean may run elevated: a folder in or under Windows,
            // Program Files, ProgramData or another account's profile is never a place to start.
            if (systemDirs.Any(d => real.Equals(d, StringComparison.OrdinalIgnoreCase) || real.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase)) ||
                OtherProfile(real))
            { r.Note("Skipped: " + Folders.Show(full) + " is a system folder or another account's."); continue; }
            starts.Add(new KeyValuePair<string, string>(full, real));
        }
        for (int i = 0; i < starts.Count; i++)
        {
            KeyValuePair<string, string> s = starts[i];
            bool inner = false;
            for (int j = 0; j < starts.Count && !inner; j++)
            {
                if (j == i) continue;
                string o = starts[j].Value;
                inner = (j < i && s.Value.Equals(o, StringComparison.OrdinalIgnoreCase)) ||
                        s.Value.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase);
            }
            if (inner) continue;
            // A folder added on purpose is searched even when it is synced to the cloud.
            bool cloudStart = false;
            try { cloudStart = (File.GetAttributes(s.Key) & FileAttributes.ReparsePoint) != 0 && FileClean.IsCloud(FileClean.ReparseTag(s.Key)); } catch { }
            Walk(s.Key, Cloud || cloudStart);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FindData
    {
        public uint Attributes;
        public uint Created1, Created2, Accessed1, Accessed2, Written1, Written2;
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AltName;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr FindFirstFileExW(string name, int infoLevel, out FindData data, int searchOp, IntPtr filter, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool FindNextFileW(IntPtr h, out FindData data);
    [DllImport("kernel32.dll")]
    static extern bool FindClose(IntPtr h);

    struct Entry { public string Name; public FileAttributes Attr; public uint Tag; }

    // One folder's entries. A reparse point's tag comes with the listing, so no entry is opened.
    static List<Entry> Listing(string dir)
    {
        var list = new List<Entry>();
        FindData d;
        // FindExInfoBasic (no short names), FIND_FIRST_EX_LARGE_FETCH.
        IntPtr h = FindFirstFileExW(@"\\?\" + dir.TrimEnd('\\') + @"\*", 1, out d, 0, IntPtr.Zero, 2);
        if (h == new IntPtr(-1)) return Marshal.GetLastWin32Error() == 2 ? list : null;
        try
        {
            do
            {
                if (d.Name == "." || d.Name == "..") continue;
                var a = (FileAttributes)d.Attributes;
                list.Add(new Entry { Name = d.Name, Attr = a, Tag = (a & FileAttributes.ReparsePoint) != 0 ? d.Reserved0 : 0 });
            } while (FindNextFileW(h, out d));
        }
        finally { FindClose(h); }
        return list;
    }

    // What a venv made by python -m venv or virtualenv holds. A folder with anything else in it (a project
    // made into a venv in place) is never removed.
    static readonly string[] VenvParts = { "pyvenv.cfg", ".gitignore", "cachedir.tag", "scripts", "lib", "lib64", "include", "bin", "share", "etc", "man" };

    void Walk(string start, bool cloud)
    {
        var stack = new Stack<string>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            ctx.Check();
            string dir = stack.Pop();
            Report(dir);
            List<Entry> entries = Listing(dir);
            if (entries == null) { unreadable = true; continue; }

            bool package = false, angular = false, venv = false, onlyVenvParts = true;
            foreach (Entry e in entries)
            {
                string n = e.Name.ToLowerInvariant();
                if (Array.IndexOf(VenvParts, n) < 0) onlyVenvParts = false;
                if ((e.Attr & FileAttributes.Directory) != 0) continue;
                if (n == "package.json") package = true;
                else if (n == "angular.json") angular = true;
                else if (n == "pyvenv.cfg") venv = true;
            }
            if (venv && onlyVenvParts)
            {
                // A Python virtual environment: removed whole or left whole, never searched inside.
                if (Venv && !string.Equals(dir, start, StringComparison.OrdinalIgnoreCase)) Take("venv", dir, true);
                continue;
            }

            string trimmed = dir.TrimEnd('\\');
            bool isProfile = usersDir != null && string.Equals(Path.GetDirectoryName(trimmed), usersDir, StringComparison.OrdinalIgnoreCase);
            bool isDriveRoot = trimmed.Length <= 2;
            foreach (Entry e in entries)
            {
                string full = Path.Combine(dir, e.Name);
                if (ctx.IsKept(full)) { r.Note(FileClean.KeptNote); continue; }
                if (FileClean.CloudOnly(e.Attr)) { cloudOnly = true; continue; }
                bool isDir = (e.Attr & FileAttributes.Directory) != 0;
                if ((e.Attr & FileAttributes.ReparsePoint) != 0)
                {
                    if (e.Tag == 0 || (e.Tag & 0x20000000) != 0) continue;              // a link: never followed or deleted
                    if (isDir && FileClean.IsCloud(e.Tag) && !cloud) { cloudSkipped = true; continue; }
                }
                if (isDir) Folder(full, e.Name, isProfile, isDriveRoot, package, angular, stack);
                else FileFound(full, e.Name);
            }
        }
    }

    // Inside C:\Users but not in the current profile (Public and the Default template included).
    bool OtherProfile(string path)
    {
        if (usersDir == null || !path.StartsWith(usersDir + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        return !(path.Equals(profile, StringComparison.OrdinalIgnoreCase) || path.StartsWith(profile + "\\", StringComparison.OrdinalIgnoreCase));
    }

    void Folder(string full, string name, bool inProfile, bool atDriveRoot, bool package, bool angular, Stack<string> stack)
    {
        string lower = name.ToLowerInvariant();
        if (lower == ".git" || lower == ".hg" || lower == ".svn") return;
        if (OtherProfile(full)) return;
        // A profile's AppData and dot-folders (tool homes such as .vscode, .npm or .cargo).
        if (inProfile && (lower == "appdata" || lower.StartsWith("."))) return;
        if (atDriveRoot && Array.IndexOf(DriveRootSkips, lower) >= 0) return;
        if (systemDirs.Contains(full)) return;

        if (lower == "node_modules")
        {
            if (Node && package) Take("node_modules", full, true);
            return;   // a dependency tree: never searched inside
        }
        if (lower == "site-packages") return;
        if (lower == "__pycache__") { if (Pycache) Take("__pycache__", full, true); return; }
        if (lower == ".angular" && (angular || Directory.Exists(Path.Combine(full, "cache"))))
        {
            if (Angular) Take(".angular", full, true);
            return;
        }
        stack.Push(full);
    }

    void FileFound(string full, string name)
    {
        string lower = name.ToLowerInvariant();
        string kind = null;
        if (lower.Length > 5 && lower.StartsWith(".") && (lower.EndsWith(".swp") || lower.EndsWith(".swo") || lower.EndsWith(".swn")))
        {
            if (!Vim) return;
            if (vimRunning) { vimLeft = true; return; }
            kind = "Vim swap";
        }
        else if (lower == "thumbs.db" || lower == ".ds_store" || OfficeTemp.IsMatch(lower)) { if (Junk) kind = "Thumbs and temp"; }
        else if (lower.EndsWith(".bak") || Tilde.IsMatch(name)) { if (Backup) kind = "Backup"; }
        if (kind != null) Take(kind, full, false);
    }

    void Take(string kind, string path, bool folder)
    {
        var sub = new CleanResult();
        if (folder) FileClean.RemoveFolder(path, ctx, sub);
        else FileClean.DeleteOne(path, ctx, sub);
        if (folder)
        {
            // The folder itself counts when it goes: in a survey, when something in it can go or it is empty
            // (a folder whose files are all kept only in the cloud stays, and is not listed).
            bool empty = false;
            try { empty = !Directory.EnumerateFileSystemEntries(path).Any(); } catch { }
            if (ctx.Survey ? (sub.Items > 0 || empty) : !Directory.Exists(path)) sub.Items++;
        }
        if (sub.Items == 0 && sub.Skipped == 0) { foreach (string n in sub.Notes) r.Note(n); return; }
        r.Items += sub.Items; r.Bytes += sub.Bytes; r.Skipped += sub.Skipped;
        foreach (string n in sub.Notes) r.Note(n);
        Found.Add(new DeepFind { Kind = kind, Path = path, Bytes = sub.Bytes, Items = sub.Items, Folder = folder });
    }

    void Report(string dir)
    {
        int now = Environment.TickCount;
        if (unchecked(now - lastReport) < 150) return;
        lastReport = now;
        ctx.Report("Deep scan: " + Folders.Show(dir));
    }

    // Notes: one line per kind, then the biggest folders found.
    public void Summarize()
    {
        foreach (string k in FolderKinds.Concat(FileKinds))
        {
            long n = 0, b = 0;
            foreach (DeepFind f in Found) if (f.Kind == k) { n++; b += f.Bytes; }
            if (n == 0) continue;
            bool isFolder = Array.IndexOf(FolderKinds, k) >= 0;
            r.Note(k + ": " + Format.Count(n, isFolder ? "folder" : "file", isFolder ? "folders" : "files") + ", " + Format.Bytes(b));
        }
        List<DeepFind> big = Found.Where(f => f.Folder).OrderByDescending(f => f.Bytes).ToList();
        foreach (DeepFind f in big.Take(12)) r.Note(Folders.Show(f.Path) + "   " + Format.Bytes(f.Bytes));
        if (big.Count > 12) r.Note("and " + (big.Count - 12).ToString("N0") + " more folders");
        if (cloudSkipped) r.Note("Folders synced to the cloud were not searched (see the last option).");
        if (cloudOnly) r.Note(FileClean.CloudNote);
        if (vimLeft) r.Note("Vim is running, so swap files were left alone.");
        if (unreadable) r.Note("Some folders could not be read and were left alone.");
    }
}
