// Event Viewer logs, cleared through the Windows event log service (the same call as "Clear Log..."):
// the Windows logs, the Applications and Services logs, and the Security log only when asked.

using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;

class EventLogsCleaner : Cleaner
{
    public override string Id { get { return "hygiene.event-logs"; } }
    public override string Name { get { return "Event logs"; } }
    public override string Group { get { return "Usage traces"; } }
    public override string Touches { get { return "The logs in Event Viewer: what ran, failed, signed in and changed"; } }
    public override Risk Risk { get { return Risk.High; } }
    public override AdminNeed Admin { get { return AdminNeed.All; } }
    public override string Warning { get { return "Troubleshooting and security tools read these; once cleared they are gone."; } }

    public static readonly CleanOption Windows = new CleanOption("EvtWindows", "Windows logs: Application, System, Setup and Forwarded Events", true);
    public static readonly CleanOption Services = new CleanOption("EvtServices", "Applications and Services logs (Administrative and Operational)", true);
    public static readonly CleanOption Security = new CleanOption("EvtSecurity", "Security log (sign-ins and audit records)", false);
    public override CleanOption[] Options { get { return new[] { Windows, Services, Security }; } }

    public override string[] Details
    {
        get
        {
            return new[]
            {
                "Windows Logs: Application, System, Setup, Forwarded Events, and Security with its option",
                "Applications and Services Logs: every Administrative and Operational log (Analytic and Debug logs are left)",
                "Cleared with the event log service; each cleared log gets one new event saying it was cleared",
            };
        }
    }

    static readonly string[] WindowsLogs = { "Application", "System", "Setup", "ForwardedEvents" };

    public override void Run(CleanContext ctx, CleanResult r)
    {
        if (!ctx.Admin) { r.NeedsAdmin = true; return; }
        bool win = ctx.Option(Windows.Key, Windows.Default);
        bool svc = ctx.Option(Services.Key, Services.Default);
        bool sec = ctx.Option(Security.Key, Security.Default);
        EventLogSession session = EventLogSession.GlobalSession;
        List<string> names;
        try { names = session.GetLogNames().ToList(); }
        catch (Exception ex) { r.Error = "The event log service could not be read: " + ex.Message; return; }

        int logs = 0, denied = 0;
        foreach (string name in names)
        {
            ctx.Check();
            bool isSecurity = name.Equals("Security", StringComparison.OrdinalIgnoreCase);
            bool isWindows = WindowsLogs.Any(w => w.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (isSecurity ? !sec : isWindows ? !win : !svc) continue;
            if (!isSecurity && !isWindows)
            {
                // Analytic and Debug logs cannot be cleared while they are on, and hold tracing, not history.
                try
                {
                    using (var cfg = new EventLogConfiguration(name, session))
                        if (cfg.LogType != EventLogType.Administrative && cfg.LogType != EventLogType.Operational) continue;
                }
                catch { continue; }
            }
            EventLogInformation info;
            try { info = session.GetLogInformation(name, PathType.LogName); }
            catch (UnauthorizedAccessException) { denied++; continue; }
            catch { continue; }
            long events = info.RecordCount ?? 0;
            if (events <= 0) continue;
            long size = info.FileSize ?? 0;
            ctx.Report("Event logs: " + name);
            if (ctx.Survey) { r.Items += events; r.Bytes += size; logs++; continue; }
            try { session.ClearLog(name); r.Items += events; r.Bytes += size; logs++; }
            catch (UnauthorizedAccessException) { denied++; }
            catch { r.Skipped++; }
        }
        if (logs > 0) r.Note(Format.Count(logs, "log", "logs") + (ctx.Survey ? " with events to clear." : " cleared. Each now holds one event saying it was cleared."));
        if (denied > 0) r.Note(Format.Count(denied, "log", "logs") + " refused access and " + (denied == 1 ? "was" : "were") + " left.");
        if (r.Skipped > 0) r.Note(Format.Count(r.Skipped, "log", "logs") + " could not be cleared and " + (r.Skipped == 1 ? "was" : "were") + " left.");
    }
}
