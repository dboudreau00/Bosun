// Bosun: housekeeping for a Windows PC. Shared parts: Win32 calls, settings, theme, controls, entry point.
// Build: build.cmd (C# compiler that ships with Windows, C# 5, no dependencies).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Bosun")]
[assembly: AssemblyProduct("Bosun")]

static class Native
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] public static extern IntPtr GetClassLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFOEX mi);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out int value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr hMon, int type, out uint dpiX, out uint dpiY);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr hWnd, string app, string idList);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr hProc, uint flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    public const uint GW_OWNER = 4;
    public const int GWL_EXSTYLE = -20;
    public const int GCLP_HICON = -14;
    public const int GCLP_HICONSM = -34;
    public const long WS_EX_TOOLWINDOW = 0x80;
    public const long WS_EX_APPWINDOW = 0x40000;
    public const int DWMWA_CLOAKED = 14;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_CAPTION_COLOR = 35;
    public const int DWMWA_TEXT_COLOR = 36;
    public const int WM_SETTINGCHANGE = 0x001A;
    public const uint EM_GETMARGINS = 0x00D4;
    public const int SW_RESTORE = 9;
    public const int SW_MAXIMIZE = 3;
    public const int SW_SHOWMINNOACTIVE = 7;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint MONITOR_DEFAULTTONULL = 0;
    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const uint WM_GETICON = 0x007F;
    public const uint SMTO_ABORTIFHUNG = 0x0002;
    public const uint EM_SETCUEBANNER = 0x1501;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
}

// Bosun's few saved values, all under HKCU\Software\Bosun.
static class Settings
{
    public const string Key = @"Software\Bosun";

    public static string Get(string name, string fallback)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key))
            {
                object v = k != null ? k.GetValue(name) : null;
                return v as string ?? fallback;
            }
        }
        catch { return fallback; }
    }

    public static void Set(string name, string value)
    {
        try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(name, value, RegistryValueKind.String); }
        catch { }
    }
}

static class Theme
{
    public static float Scale = 1f;
    public static int S(float v) { return (int)Math.Round(v * Scale); }

    // "system", "light" or "dark". Saved in HKCU\Software\Bosun\Theme.
    public static string Mode = "system";
    public static bool Dark;

    public static Color Bg, Surface, Border, BorderStrong, Text, Muted, Brand;
    public static Color Accent, AccentHover, AccentDown, AccentSoft, OnAccent;
    public static Color Field, HoverSoft, PressSoft, ChipBg, WarmSoft, WarmText;
    public static Color OkSoft, OkText, BadSoft, BadText;
    public static Color Disabled, OnDisabled, Error;

    static Theme() { Apply(false); }

    public static void Apply(bool dark)
    {
        Dark = dark;
        if (!dark)
        {
            Bg = Hex(0xF3F5F8); Surface = Color.White; Border = Hex(0xE2E6EC); BorderStrong = Hex(0xC9D1DC);
            Text = Hex(0x1B2733); Muted = Hex(0x667385); Brand = Logo.Navy;
            Accent = Hex(0x2B64A8); AccentHover = Hex(0x245894); AccentDown = Hex(0x1E4A7D); AccentSoft = Hex(0xEAF1FA); OnAccent = Color.White;
            Field = Hex(0xF3F5F8); HoverSoft = Hex(0xEEF1F5); PressSoft = Hex(0xE3E8EF); ChipBg = Hex(0xEEF1F5);
            WarmSoft = Hex(0xFDEEDC); WarmText = Hex(0xA9531A);
            OkSoft = Hex(0xE3F2E7); OkText = Hex(0x2F7A45); BadSoft = Hex(0xFBE3DF); BadText = Hex(0xB83A26);
            Disabled = Hex(0xA9B4C2); OnDisabled = Color.White; Error = Hex(0xB83A26);
        }
        else
        {
            Bg = Hex(0x16191D); Surface = Hex(0x1F2328); Border = Hex(0x2E343B); BorderStrong = Hex(0x3E4650);
            Text = Hex(0xE6EAEF); Muted = Hex(0x98A3B1); Brand = Hex(0xDCE6F2);
            Accent = Hex(0x3A78C2); AccentHover = Hex(0x4584CE); AccentDown = Hex(0x326AAD); AccentSoft = Hex(0x22344A); OnAccent = Color.White;
            Field = Hex(0x262B31); HoverSoft = Hex(0x2A3037); PressSoft = Hex(0x323840); ChipBg = Hex(0x2A3037);
            WarmSoft = Hex(0x3A2A18); WarmText = Hex(0xF2A65A);
            OkSoft = Hex(0x1D3324); OkText = Hex(0x7FCB97); BadSoft = Hex(0x3B1F1B); BadText = Hex(0xF07A66);
            Disabled = Hex(0x3A414A); OnDisabled = Hex(0x7D8794); Error = Hex(0xF07A66);
        }
    }

    // True when Windows apps are set to dark (Settings > Personalization > Colors).
    public static bool SystemDark()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                object v = k != null ? k.GetValue("AppsUseLightTheme") : null;
                return v is int && (int)v == 0;
            }
        }
        catch { return false; }
    }

    public static bool WantDark() { return Mode == "dark" || (Mode == "system" && SystemDark()); }

    public static void LoadMode()
    {
        string m = Settings.Get("Theme", "system");
        Mode = m == "light" || m == "dark" ? m : "system";
    }

    public static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

    // A tooltip drawn in the current palette (the standard one stays light in dark mode).
    public static ToolTip Tip()
    {
        var t = new ToolTip();
        t.OwnerDraw = true;
        t.Popup += (s, e) =>
        {
            string text = ((ToolTip)s).GetToolTip(e.AssociatedControl);
            Size sz = TextRenderer.MeasureText(text ?? "", Small, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            e.ToolTipSize = new Size(sz.Width + S(16), sz.Height + S(10));
        };
        t.Draw += (s, e) =>
        {
            e.Graphics.Clear(Surface);
            using (var p = new Pen(BorderStrong)) e.Graphics.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, Small, e.Bounds, Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        };
        return t;
    }

    public static readonly Font Ui = new Font("Segoe UI", 9.5f);
    public static readonly Font UiSemibold = new Font("Segoe UI Semibold", 10f);
    public static readonly Font Small = new Font("Segoe UI", 8.5f);
    public static readonly Font SmallSemibold = new Font("Segoe UI Semibold", 8.5f);
    public static readonly Font Wordmark = new Font("Segoe UI Semibold", 15f);
    public static readonly Font Icons = IconFont(11f);
    public static readonly Font TileIcons = IconFont(15f);
    public static readonly Font IconsSmall = IconFont(8f);
    public static readonly Font Huge = new Font("Segoe UI Semibold", 54f);
    public static readonly Font TileTitle = new Font("Segoe UI Semibold", 12.5f);

    public const string GlyphRefresh = "\uE72C";
    public const string GlyphSearch = "\uE721";
    public const string GlyphSun = "\uE706";
    public const string GlyphMoon = "\uE708";
    public const string GlyphSystem = "\uE770";
    public const string GlyphBack = "\uE72B";
    public const string GlyphDisplay = "\uE7F4";
    public const string GlyphHygiene = "\uEA99";
    public const string GlyphRigging = "\uE713";
    public const string GlyphAnchors = "\uE81C";
    public const string GlyphHull = "\uEDA2";
    public const string GlyphLog = "\uE7C3";
    public const string GlyphShield = "\uEA18";
    public const string GlyphCheck = "\uE73E";
    public const string GlyphUp = "\uE70E";
    public const string GlyphDown = "\uE70D";

    static Color Hex(int rgb) { return Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

    static Font IconFont(float size)
    {
        foreach (string name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            var f = new Font(name, size);
            if (f.Name == name) return f;
            f.Dispose();
        }
        return new Font("Segoe UI Symbol", size);
    }

    public static void FillRound(Graphics g, Color c, RectangleF r, float radius)
    {
        using (var b = new SolidBrush(c))
        using (var p = Logo.Rounded(r, radius)) g.FillPath(b, p);
    }

    public static void DrawRound(Graphics g, Color c, RectangleF r, float radius, float width)
    {
        using (var pen = new Pen(c, width))
        using (var p = Logo.Rounded(r, radius)) g.DrawPath(pen, p);
    }
}

// Rounded button: filled accent (Primary) or a quiet icon button.
class FlatButton : Button
{
    public bool Primary;
    public bool Outline;     // secondary action: bordered, not filled
    public string Glyph;
    bool hover, down;

    public FlatButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        Cursor = Cursors.Hand;
        Font = Theme.UiSemibold;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Color parentBg = Parent != null ? Parent.BackColor : Theme.Surface;
        g.Clear(parentBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float radius = Theme.S(8);

        Color fg;
        if (Primary)
        {
            Color fill = !Enabled ? Theme.Disabled : down ? Theme.AccentDown : hover ? Theme.AccentHover : Theme.Accent;
            Theme.FillRound(g, fill, r, radius);
            fg = Enabled ? Theme.OnAccent : Theme.OnDisabled;
        }
        else
        {
            if (Outline) Theme.FillRound(g, Theme.Surface, r, radius);
            if (down || hover) Theme.FillRound(g, down ? Theme.PressSoft : Theme.HoverSoft, r, radius);
            if (Outline) Theme.DrawRound(g, Enabled && hover ? Theme.Accent : Theme.BorderStrong, r, radius, 1f);
            fg = Enabled ? Theme.Text : Theme.Disabled;
        }

        if (Focused && ShowFocusCues)
        {
            float inset = Theme.S(3);
            Theme.DrawRound(g, Primary ? Color.FromArgb(200, Theme.OnAccent) : Theme.Accent,
                new RectangleF(r.X + inset, r.Y + inset, r.Width - inset * 2, r.Height - inset * 2), radius - inset, 1f);
        }

        if (Glyph != null)
            TextRenderer.DrawText(g, Glyph, Theme.Icons, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        else
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

// A text box that draws its placeholder in the palette's muted colour (the system cue stays grey on dark).
class CueTextBox : TextBox
{
    public string Cue = "";

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x000F && TextLength == 0 && Cue.Length > 0) // WM_PAINT
        {
            int left = Native.SendMessage(Handle, Native.EM_GETMARGINS, IntPtr.Zero, IntPtr.Zero).ToInt32() & 0xFFFF;
            using (Graphics g = Graphics.FromHwnd(Handle))
                TextRenderer.DrawText(g, Cue, Font, new Rectangle(left, 0, ClientSize.Width - left, ClientSize.Height), Theme.Muted, BackColor,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
    }

    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
}

// Rounded search field with a magnifier glyph and placeholder text.
class SearchBox : Control
{
    public readonly CueTextBox Box = new CueTextBox();

    public SearchBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Box.BorderStyle = BorderStyle.None;
        Box.Font = Theme.Ui;
        Box.BackColor = Theme.Field;
        Box.ForeColor = Theme.Text;
        Box.AccessibleName = "Search windows";
        Box.Cue = "Search windows";
        Box.GotFocus += delegate { Invalidate(); };
        Box.LostFocus += delegate { Invalidate(); };
        Controls.Add(Box);
        Cursor = Cursors.IBeam;
    }

    protected override void OnClick(EventArgs e) { Box.Focus(); base.OnClick(e); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        Box.Left = Theme.S(34);
        Box.Width = Math.Max(10, Width - Theme.S(34) - Theme.S(12));
        Box.Top = (Height - Box.Height) / 2;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Theme.FillRound(g, Theme.Field, r, Theme.S(8));
        Theme.DrawRound(g, Box.Focused ? Theme.Accent : Theme.Border, r, Theme.S(8), Box.Focused ? 1.5f : 1f);
        TextRenderer.DrawText(g, Theme.GlyphSearch, Theme.Icons, new Rectangle(Theme.S(10), 0, Theme.S(20), Height), Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}

static class Program
{
    [STAThread]
    // Bosun.exe [deck]   e.g. "Bosun.exe display" opens straight on that deck.
    static int Main(string[] args)
    {
        // The elevated helper: no window, serves admin jobs to the Bosun that started it.
        if (args.Length == 2 && args[0] == "--elevated") return Helper.Serve(args[1]);
        if (args.Length == 2 && args[0] == "--survey") { Cli.Attach(); return Runner.SurveyCli(args[1]); }
        // A saved plan: Bosun.exe --execute1 [--dry-run], and the list of plans.
        int planNumber; bool dryRun;
        if (Plans.ParseExecute(args, out planNumber, out dryRun)) { Cli.Attach(); return Plans.Execute(planNumber, dryRun); }
        if (args.Length == 1 && args[0] == "--plans") { Cli.Attach(); return Plans.List(); }
        // A plan on a schedule: Bosun.exe --schedule1 23:00 [--daily | --weekly Mon,Fri | --once [date]] [--shutdown].
        // Exact names only: "--scheduled" is how every schedule runs, below.
        if (Plans.IsScheduleCommand(args)) { Cli.Attach(); return Plans.ScheduleCli(args); }

        // Per-monitor DPI awareness so window and monitor coordinates are real pixels.
        try { if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware(); }
        catch (EntryPointNotFoundException) { Native.SetProcessDPIAware(); }

        // A scheduled run: no window; the steps come from the task's own arguments.
        if (args.Length == 3 && args[0] == "--scheduled") return Schedules.RunScheduled(args[1], args[2]);

        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;
        Theme.LoadMode();

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
        Helper.Stop();
        return 0;
    }
}
