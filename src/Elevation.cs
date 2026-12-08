// Admin work without running the whole app as administrator.
//
// Bosun runs as the signed-in user. When a job needs admin, it starts a second, elevated copy of
// itself (one UAC prompt per session) and talks to it over a named pipe:
//  - the pipe has a random name, exactly one instance, and an ACL that admits only this user's SID;
//  - the parent checks the connected client is the process it started, and the child checks the
//    pipe's server is this same Bosun.exe;
//  - a job is an action id from Bosun's own built-in list plus on/off options it declares, never a
//    path or a command, so a non-admin process cannot point the admin copy anywhere.
// HKCU work always stays in the parent, so it lands in the owner's own registry hive.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class Elevation
{
    public static readonly bool IsAdmin = Check();

    static bool Check()
    {
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }
}

// Something the elevated copy may run, looked up by id. Cleaners are the first kind.
static class AdminActions
{
    public static Cleaner Find(string id) { if (id == "rigging.startup-machine") return new StartupMachineSwitch();
        if (id == "rigging.startup-impact") return new StartupDelays();
        if (id == "hull.health") return new DiskCounters();
        if (id == "hull.retrim") return new DriveOptimize();
        if (id == "rigging.schedule") return new ScheduleTask();
        return Cleaners.Find(id) ?? Switches.Find(id) ?? Anchors.Find(id); }
}

static class Helper
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint pid);

    static readonly object gate = new object();
    static NamedPipeServerStream pipe;
    static StreamReader reader;
    static StreamWriter writer;
    static Process child;
    static bool declined;
    static readonly object writeLock = new object();

    public static bool Declined { get { return declined; } }

    static bool Alive { get { return pipe != null && pipe.IsConnected && child != null && !child.HasExited; } }

    // Starts the elevated copy if it is not running. Returns null, or why admin is not available.
    // Call from an STA thread (it may show the UAC prompt).
    public static string Ensure()
    {
        lock (gate)
        {
            if (Alive) return null;
            if (declined) return "Admin was declined.";
            Close();
            string name = "Bosun." + Guid.NewGuid().ToString("N");
            var sec = new PipeSecurity();
            sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.ReadWrite, AccessControlType.Allow));
            pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, "--elevated " + name)
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                child = Process.Start(psi);
            }
            catch (Win32Exception ex)
            {
                Close();
                if (ex.NativeErrorCode == 1223) { declined = true; return "Admin was declined."; }
                return "Could not start the admin helper (" + ex.Message + ").";
            }

            IAsyncResult wait = pipe.BeginWaitForConnection(null, null);
            if (!wait.AsyncWaitHandle.WaitOne(30000)) { Close(); return "The admin helper did not start."; }
            pipe.EndWaitForConnection(wait);
            uint pid;
            if (child == null || !GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out pid) || pid != (uint)child.Id)
            {
                Close();
                return "An unexpected process answered the admin helper's pipe.";
            }
            var enc = new UTF8Encoding(false);
            reader = new StreamReader(pipe, enc);
            writer = new StreamWriter(pipe, enc) { AutoFlush = true, NewLine = "\n" };
            return null;
        }
    }

    // Runs one action in the elevated copy (its admin part only) and returns the result.
    public static CleanResult Run(string id, bool survey, Dictionary<string, bool> options, Dictionary<string, string> values, Action<string> progress)
    {
        var r = new CleanResult { Id = id };
        string why = Ensure();
        if (why != null) { r.NeedsAdmin = true; r.Note(why); return r; }
        lock (gate)
        {
            var sb = new StringBuilder();
            foreach (KeyValuePair<string, bool> o in options) sb.Append(' ').Append(o.Key).Append('=').Append(o.Value ? '1' : '0');
            if (values != null)
                foreach (KeyValuePair<string, string> v in values)
                    if (v.Key.IndexOfAny(new[] { ' ', '=', '\n' }) < 0 && v.Value.IndexOfAny(new[] { ' ', '\n' }) < 0) sb.Append(' ').Append(v.Key).Append('=').Append(v.Value);
            try
            {
                lock (writeLock) writer.WriteLine((survey ? "survey " : "clean ") + id + sb);
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("progress ")) { if (progress != null) progress(Unb64(line.Substring(9))); continue; }
                    if (line.StartsWith("result ")) return Parse(line.Substring(7), id);
                }
            }
            catch (IOException) { }
            Close();
            r.NeedsAdmin = true;
            r.Note("The admin helper stopped.");
            return r;
        }
    }

    // Asks the elevated copy to stop the job it is running.
    public static void Cancel()
    {
        try { StreamWriter w = writer; if (w != null) lock (writeLock) w.WriteLine("cancel"); } catch { }
    }

    public static void Stop()
    {
        lock (gate)
        {
            try { if (writer != null && pipe.IsConnected) lock (writeLock) writer.WriteLine("exit"); } catch { }
            Close();
        }
    }

    static void Close()
    {
        try { if (pipe != null) pipe.Dispose(); } catch { }
        pipe = null; reader = null; writer = null; child = null;
    }

    // ---- the elevated copy -----------------------------------------------------------------

    public static int Serve(string name)
    {
        if (!Elevation.IsAdmin) return 2;
        if (string.IsNullOrEmpty(name) || !name.StartsWith("Bosun.") || name.Length != 38) return 2;
        using (var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            try { client.Connect(10000); } catch { return 3; }
            uint pid;
            if (!GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out pid)) return 4;
            try
            {
                string server = Process.GetProcessById((int)pid).MainModule.FileName;
                if (!string.Equals(Path.GetFullPath(server), Path.GetFullPath(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase)) return 4;
            }
            catch { return 4; }

            var enc = new UTF8Encoding(false);
            var reader = new StreamReader(client, enc);
            var writer = new StreamWriter(client, enc) { AutoFlush = true, NewLine = "\n" };
            var queue = new System.Collections.Concurrent.BlockingCollection<string>();
            CleanContext current = null;
            // A reader thread, so "cancel" arrives while a job runs. A closed pipe cancels too.
            var listen = new Thread(() =>
            {
                try
                {
                    string l;
                    while ((l = reader.ReadLine()) != null)
                    {
                        if (l == "cancel") { CleanContext c = current; if (c != null) c.Cancel = true; }
                        else queue.Add(l);
                    }
                }
                catch { }
                CleanContext last = current;
                if (last != null) last.Cancel = true;
                queue.CompleteAdding();
            });
            listen.IsBackground = true;
            listen.Start();
            foreach (string line in queue.GetConsumingEnumerable())
            {
                if (line == "exit") break;
                string[] parts = line.Split(' ');
                if (parts.Length < 2 || (parts[0] != "survey" && parts[0] != "clean")) continue;
                var r = new CleanResult { Id = parts[1] };
                Cleaner c = AdminActions.Find(parts[1]);
                if (c == null) r.Error = "Unknown action.";
                else
                {
                    var ctx = new CleanContext { Survey = parts[0] == "survey", User = false, Admin = true };
                    // Only the options this action declares, only on/off.
                    for (int i = 2; i < parts.Length; i++)
                    {
                        int eq = parts[i].IndexOf('=');
                        if (eq <= 0) continue;
                        string key = parts[i].Substring(0, eq), val = parts[i].Substring(eq + 1);
                        if (key == "Keep")
                        {
                            try { ctx.LoadKeep(Encoding.UTF8.GetString(Convert.FromBase64String(val)).Split('\n')); } catch { }
                            continue;
                        }
                        bool known = false;
                        foreach (CleanOption o in c.Options) if (o.Key == key && (val == "0" || val == "1")) { ctx.Options[key] = val == "1"; known = true; }
                        if (!known && c.Accept(key, val)) ctx.Values[key] = val;
                    }
                    ctx.Progress = text => { try { writer.WriteLine("progress " + B64(text)); } catch { } };
                    current = ctx;
                    try { c.Run(ctx, r); }
                    catch (OperationCanceledException) { r.Note("Stopped."); }
                    catch (Exception ex) { r.Error = ex.Message; }
                    current = null;
                }
                try { writer.WriteLine("result " + Serialize(r)); } catch { break; }
            }
        }
        return 0;
    }

    static string B64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
    static string Unb64(string s) { try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); } catch { return ""; } }

    static string Serialize(CleanResult r)
    {
        return r.Items + " " + r.Bytes + " " + r.Skipped + " " + (r.NeedsAdmin ? 1 : 0) + " " + B64(r.Error) + " " + B64(string.Join("\n", r.Notes.ToArray()));
    }

    static CleanResult Parse(string s, string id)
    {
        var r = new CleanResult { Id = id };
        string[] p = s.Split(' ');
        if (p.Length < 6) { r.Error = "Bad reply from the admin helper."; return r; }
        long.TryParse(p[0], out r.Items);
        long.TryParse(p[1], out r.Bytes);
        long.TryParse(p[2], out r.Skipped);
        r.NeedsAdmin = p[3] == "1";
        string err = Unb64(p[4]);
        if (err.Length > 0) r.Error = err;
        foreach (string n in Unb64(p[5]).Split('\n')) if (n.Length > 0) r.Note(n);
        return r;
    }
}
