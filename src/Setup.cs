// BosunSetup.exe: installs Bosun for the signed-in account, no admin needed.
//  - %LOCALAPPDATA%\Programs\Bosun: Bosun.exe, LICENSE.txt and "Uninstall Bosun.exe" (a copy of this setup)
//  - a Start menu shortcut, and a desktop one if asked for
//  - an entry in Settings > Apps (HKCU ...\Uninstall\Bosun) that runs the uninstaller
// Running it again updates in place. "--quiet" installs or uninstalls without a window.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Bosun Setup")]
[assembly: AssemblyProduct("Bosun")]

static class Installer
{
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Bosun";
    public const string UninstallerName = "Uninstall Bosun.exe";

    public static string Dir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Bosun"); }
    }
    public static string Exe { get { return Path.Combine(Dir, "Bosun.exe"); } }
    static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Bosun.lnk"); } }
    static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Bosun.lnk"); } }
    static string DataDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bosun"); } }

    // The version already installed, or null.
    public static string Installed()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                return k != null && File.Exists(Exe) ? k.GetValue("DisplayVersion") as string : null;
        }
        catch { return null; }
    }

    // True when a Bosun.exe from the install folder is running (it must be closed to replace or remove it).
    public static bool Running()
    {
        foreach (Process p in Process.GetProcessesByName("Bosun"))
        {
            try { if (string.Equals(p.MainModule.FileName, Exe, StringComparison.OrdinalIgnoreCase)) return true; }
            catch { }
            finally { p.Dispose(); }
        }
        return false;
    }

    static void Resource(string name, string path)
    {
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            if (s == null) throw new InvalidOperationException("This setup is missing " + name + ".");
            string tmp = path + ".new";
            using (var f = File.Create(tmp)) s.CopyTo(f);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
    }

    public static string LicenseText()
    {
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("LICENSE.txt"))
        using (var r = new StreamReader(s)) return r.ReadToEnd();
    }

    public static void Install(bool desktop)
    {
        if (Running()) throw new InvalidOperationException("Bosun is open. Close it, then try again.");
        Directory.CreateDirectory(Dir);
        Resource("Bosun.exe", Exe);
        Resource("LICENSE.txt", Path.Combine(Dir, "LICENSE.txt"));
        string self = Application.ExecutablePath, uninstaller = Path.Combine(Dir, UninstallerName);
        if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase))
            File.Copy(self, uninstaller, true);

        Shortcut(StartMenuLink);
        if (desktop) Shortcut(DesktopLink);

        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "Bosun");
            k.SetValue("DisplayVersion", BosunVersion.Text);
            k.SetValue("Publisher", "elemosecurity");
            k.SetValue("DisplayIcon", Exe);
            k.SetValue("InstallLocation", Dir);
            k.SetValue("UninstallString", "\"" + uninstaller + "\" --uninstall");
            k.SetValue("QuietUninstallString", "\"" + uninstaller + "\" --uninstall --quiet");
            k.SetValue("URLInfoAbout", "https://github.com/dboudreau00/Bosun");
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            long kb = 0;
            foreach (string f in Directory.GetFiles(Dir)) kb += new FileInfo(f).Length / 1024;
            k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
        }
    }

    static void Shortcut(string link)
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(t);
        try
        {
            dynamic sc = shell.CreateShortcut(link);
            sc.TargetPath = Exe;
            sc.WorkingDirectory = Dir;
            sc.Description = "Housekeeping for a Windows PC";
            sc.IconLocation = Exe + ",0";
            sc.Save();
        }
        finally { Marshal.ReleaseComObject(shell); }
    }

    // Names of saved schedules (each is a task in \Bosun), checked the way Bosun checks them.
    public static List<string> ScheduleNames()
    {
        var names = new List<string>();
        try
        {
            string f = Path.Combine(DataDir, "schedules.json");
            if (!File.Exists(f)) return names;
            var list = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(f));
            foreach (var s in list ?? new List<Dictionary<string, object>>())
            {
                object n;
                if (s.TryGetValue("Name", out n) && ValidName(n as string)) names.Add((string)n);
            }
        }
        catch { }
        return names;
    }

    static bool ValidName(string n)
    {
        if (string.IsNullOrEmpty(n) || n.Length > 40 || n.Trim() != n) return false;
        foreach (char c in n) if (!(char.IsLetterOrDigit(c) && c < 128) && c != ' ' && c != '-' && c != '_') return false;
        return true;
    }

    // Removes Bosun. Only Bosun's own files are deleted; the folder goes only when it is then empty.
    public static string Uninstall(bool settings, bool schedules)
    {
        if (Running()) throw new InvalidOperationException("Bosun is open. Close it, then try again.");
        var notes = new List<string>();
        if (schedules)
        {
            List<string> names = ScheduleNames();
            if (names.Count > 0)
            {
                // The tasks run with highest rights, so removing them needs admin: one prompt for all.
                var cmd = new StringBuilder("/c");
                for (int i = 0; i < names.Count; i++)
                    cmd.Append(i == 0 ? " " : " & ").Append("schtasks /Delete /TN \"\\Bosun\\" + names[i] + "\" /F");
                try
                {
                    var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), cmd.ToString())
                    { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                    using (Process p = Process.Start(psi)) p.WaitForExit(60000);
                }
                catch (System.ComponentModel.Win32Exception) { notes.Add("The schedules were left in Task Scheduler (admin was declined)."); }
            }
        }
        foreach (string f in new[] { "Bosun.exe", "LICENSE.txt", UninstallerName })
        {
            try { string p = Path.Combine(Dir, f); if (File.Exists(p)) File.Delete(p); }
            catch { notes.Add(f + " could not be removed."); }
        }
        try { if (Directory.Exists(Dir) && Directory.GetFileSystemEntries(Dir).Length == 0) Directory.Delete(Dir); } catch { }
        foreach (string link in new[] { StartMenuLink, DesktopLink }) { try { if (File.Exists(link)) File.Delete(link); } catch { } }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        if (settings)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Bosun", false); } catch { }
            foreach (string f in new[] { "logbook.txt", "layouts.json", "schedules.json" })
            {
                try { string p = Path.Combine(DataDir, f); if (File.Exists(p)) File.Delete(p); } catch { }
            }
            try { if (Directory.Exists(DataDir) && Directory.GetFileSystemEntries(DataDir).Length == 0) Directory.Delete(DataDir); } catch { }
        }
        return string.Join(" ", notes.ToArray());
    }

    // The uninstaller lives in the install folder, so it hands over to a copy in %TEMP% that can delete it.
    public static int HandOff(bool quiet, bool settings, bool schedules)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "bosun-uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
        File.Copy(Application.ExecutablePath, tmp, true);
        Process.Start(tmp, "--uninstall-run " + Process.GetCurrentProcess().Id + (quiet ? " --quiet" : "") +
            (settings ? " --settings" : "") + (schedules ? " --schedules" : ""));
        return 0;
    }

    // The %TEMP% copy removes itself shortly after it exits.
    public static void DeleteSelfLater()
    {
        try
        {
            string me = Application.ExecutablePath;
            if (!me.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/c ping 127.0.0.1 -n 3 > nul & del /f /q \"" + me + "\"") { CreateNoWindow = true, UseShellExecute = false };
            Process.Start(psi);
        }
        catch { }
    }
}

class SetupForm : Form
{
    readonly bool dark;
    readonly Color bg, text, muted, accent, field;
    readonly bool uninstall;
    readonly CheckBox optA = new CheckBox(), optB = new CheckBox();
    readonly Button go = new Button(), cancel = new Button();
    readonly Label status = new Label();
    bool done;

    public SetupForm(bool uninstall)
    {
        this.uninstall = uninstall;
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                dark = k != null && k.GetValue("AppsUseLightTheme") is int && (int)k.GetValue("AppsUseLightTheme") == 0;
        }
        catch { }
        bg = dark ? Color.FromArgb(0x1F, 0x23, 0x28) : Color.White;
        text = dark ? Color.FromArgb(0xE6, 0xEA, 0xEF) : Color.FromArgb(0x1B, 0x27, 0x33);
        muted = dark ? Color.FromArgb(0x98, 0xA3, 0xB1) : Color.FromArgb(0x66, 0x73, 0x85);
        accent = dark ? Color.FromArgb(0x3A, 0x78, 0xC2) : Color.FromArgb(0x2B, 0x64, 0xA8);
        field = dark ? Color.FromArgb(0x16, 0x19, 0x1D) : Color.FromArgb(0xF3, 0xF5, 0xF8);

        float sc;
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) sc = g.DpiX / 96f;
        Func<int, int> S = v => (int)Math.Round(v * sc);
        Text = uninstall ? "Uninstall Bosun" : "Bosun Setup";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = bg; ForeColor = text;
        Font = new Font("Segoe UI", 9.5f);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        int w = S(560), pad = S(24), y = pad;

        var head = new Panel { Location = new Point(pad, y), Size = new Size(w - pad * 2, S(48)), BackColor = bg };
        string installed = Installer.Installed();
        string title = uninstall ? "Uninstall Bosun" : installed == null ? "Install Bosun " + BosunVersion.Text
            : installed == BosunVersion.Text ? "Reinstall Bosun " + BosunVersion.Text : "Update Bosun " + installed + " to " + BosunVersion.Text;
        head.Paint += (s, e) =>
        {
            Logo.Draw(e.Graphics, new RectangleF(0, S(4), S(40), S(40)));
            TextRenderer.DrawText(e.Graphics, title, new Font("Segoe UI Semibold", 14f), new Point(S(54), S(10)), text);
        };
        Controls.Add(head);
        y += S(60);

        string intro = uninstall
            ? "Removes Bosun from %LOCALAPPDATA%\\Programs\\Bosun, its shortcuts, and its entry in Settings > Apps."
            : "Installs Bosun for your account in %LOCALAPPDATA%\\Programs\\Bosun, with a Start menu shortcut and an entry in Settings > Apps to remove it. No admin rights are needed.";
        Size isz = TextRenderer.MeasureText(intro, Font, new Size(w - pad * 2, 0), TextFormatFlags.WordBreak);
        Controls.Add(new Label { Text = intro, Location = new Point(pad, y), Size = new Size(w - pad * 2, isz.Height + S(4)), ForeColor = muted, UseMnemonic = false });
        y += isz.Height + S(14);

        if (!uninstall)
        {
            Controls.Add(new Label { Text = "License (MIT)", Location = new Point(pad, y), AutoSize = true, ForeColor = muted, Font = new Font("Segoe UI Semibold", 8.5f) });
            y += S(22);
            var lic = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
                BackColor = field, ForeColor = text, Font = new Font("Consolas", 8.5f),
                Location = new Point(pad, y), Size = new Size(w - pad * 2, S(170)), TabStop = false,
            };
            try { lic.Text = Installer.LicenseText().Replace("\r\n", "\n").Replace("\n", "\r\n"); } catch { lic.Text = "MIT License"; }
            Controls.Add(lic);
            y += S(182);
            optA.Text = "Create a desktop shortcut";
            optB.Text = "Open Bosun when done";
            optB.Checked = true;
        }
        else
        {
            int n = Installer.ScheduleNames().Count;
            optA.Text = "Also remove Bosun's settings, logbook and saved layouts";
            optB.Text = n > 0 ? "Also remove its " + n + (n == 1 ? " schedule" : " schedules") + " from Task Scheduler (needs admin)" : "No schedules to remove";
            optB.Checked = n > 0;
            optB.Enabled = n > 0;
        }
        foreach (CheckBox c in new[] { optA, optB })
        {
            c.Location = new Point(pad, y); c.AutoSize = true; c.ForeColor = text; c.BackColor = bg;
            Controls.Add(c);
            y += S(28);
        }
        y += S(6);
        status.Location = new Point(pad, y); status.Size = new Size(w - pad * 2, S(40)); status.ForeColor = muted; status.UseMnemonic = false;
        Controls.Add(status);
        y += S(46);

        go.Text = uninstall ? "Uninstall" : installed == null ? "Install" : "Update";
        cancel.Text = "Cancel";
        foreach (Button b in new[] { go, cancel })
        {
            b.FlatStyle = FlatStyle.Flat;
            b.Size = new Size(S(110), S(36));
            b.FlatAppearance.BorderColor = b == go ? accent : muted;
            b.BackColor = b == go ? accent : bg;
            b.ForeColor = b == go ? Color.White : text;
            Controls.Add(b);
        }
        go.Location = new Point(w - pad - go.Width, y);
        cancel.Location = new Point(go.Left - S(10) - cancel.Width, y);
        go.Click += delegate { Go(); };
        cancel.Click += delegate { Close(); };
        AcceptButton = go;
        CancelButton = cancel;
        ClientSize = new Size(w, y + go.Height + pad);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, 20, ref on, 4);
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    void Go()
    {
        if (done) { Close(); return; }
        go.Enabled = false;
        try
        {
            if (uninstall)
            {
                string notes = Installer.Uninstall(optA.Checked, optB.Checked && optB.Enabled);
                status.Text = "Bosun was removed." + (notes.Length > 0 ? " " + notes : "");
            }
            else
            {
                Installer.Install(optA.Checked);
                status.Text = "Bosun is installed. It is in the Start menu, and Settings > Apps can remove it.";
                if (optB.Checked) Process.Start(Installer.Exe);
            }
            status.ForeColor = text;
            done = true;
            go.Text = "Close";
            cancel.Visible = false;
            optA.Enabled = optB.Enabled = false;
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
            status.ForeColor = dark ? Color.FromArgb(0xF0, 0x7A, 0x66) : Color.FromArgb(0xB8, 0x3A, 0x26);
        }
        go.Enabled = true;
    }
}

static class SetupProgram
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);

    // BosunSetup.exe [--quiet] [--desktop]           install or update
    // "Uninstall Bosun.exe" --uninstall [--quiet]      remove (hands over to a copy in %TEMP%)
    [STAThread]
    static int Main(string[] args)
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
        var a = new List<string>(args);
        bool quiet = a.Contains("--quiet") || a.Contains("/S") || a.Contains("/quiet");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            if (a.Contains("--uninstall")) return Installer.HandOff(quiet, a.Contains("--settings"), a.Contains("--schedules"));
            int run = a.IndexOf("--uninstall-run");
            if (run >= 0)
            {
                int pid;
                if (run + 1 < a.Count && int.TryParse(a[run + 1], out pid))
                {
                    try { using (Process p = Process.GetProcessById(pid)) p.WaitForExit(10000); } catch { }
                }
                try
                {
                    if (quiet) Installer.Uninstall(a.Contains("--settings"), a.Contains("--schedules"));
                    else Application.Run(new SetupForm(true));
                }
                finally { Installer.DeleteSelfLater(); }
                return 0;
            }
            if (quiet) { Installer.Install(a.Contains("--desktop")); return 0; }
            Application.Run(new SetupForm(false));
            return 0;
        }
        catch (Exception ex)
        {
            if (!quiet) MessageBox.Show(ex.Message, "Bosun Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
