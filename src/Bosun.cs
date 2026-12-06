// Bosun: pick a running program's window and bring it to a chosen monitor.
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
[assembly: AssemblyVersion("0.0.2.0")]
[assembly: AssemblyFileVersion("0.0.2.0")]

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
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr hWnd, string app, string idList);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr hProc, uint flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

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
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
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

    public const string GlyphRefresh = "\uE72C";
    public const string GlyphSearch = "\uE721";
    public const string GlyphSun = "\uE706";
    public const string GlyphMoon = "\uE708";
    public const string GlyphSystem = "\uE770";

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

static class Monitors
{
    // Screens ordered left to right, as they sit on the desk.
    public static Screen[] Ordered()
    {
        var all = new List<Screen>(Screen.AllScreens);
        all.Sort((a, b) => a.Bounds.Left != b.Bounds.Left ? a.Bounds.Left.CompareTo(b.Bounds.Left) : a.Bounds.Top.CompareTo(b.Bounds.Top));
        return all.ToArray();
    }

    public static string Number(Screen s)
    {
        string dev = s.DeviceName;
        int i = dev.Length;
        while (i > 0 && char.IsDigit(dev[i - 1])) i--;
        return i < dev.Length ? dev.Substring(i) : "?";
    }

    public static string Name(Screen s)
    {
        if (s.Primary) return "Main display";
        Rectangle p = Screen.PrimaryScreen.Bounds;
        string side = s.Bounds.Right <= p.Left ? "left" : s.Bounds.Left >= p.Right ? "right"
                    : s.Bounds.Bottom <= p.Top ? "above" : s.Bounds.Top >= p.Bottom ? "below" : "";
        return "Display " + Number(s) + (side.Length > 0 ? " (" + side + ")" : "");
    }

    public static Screen OfWindow(IntPtr hWnd, Screen[] screens)
    {
        IntPtr hMon = Native.MonitorFromWindow(hWnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFOEX();
        mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
        if (!Native.GetMonitorInfo(hMon, ref mi)) return null;
        foreach (Screen s in screens)
            if (string.Equals(s.DeviceName, mi.szDevice, StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }
}

class WinItem
{
    public IntPtr Handle;
    public string Title;
    public string App;
    public string Where;
    public bool OffMain;
    public Bitmap Icon;
}

static class WindowOps
{
    static readonly Dictionary<IntPtr, Bitmap> iconCache = new Dictionary<IntPtr, Bitmap>();

    public static List<WinItem> List(Screen[] screens)
    {
        uint selfPid = (uint)Process.GetCurrentProcess().Id;
        var apps = new Dictionary<uint, string[]>();
        var off = new List<WinItem>();
        var on = new List<WinItem>();
        var seen = new HashSet<IntPtr>();

        Native.EnumWindows((hWnd, l) =>
        {
            uint pid;
            if (!IsPickable(hWnd, selfPid, out pid)) return true;
            var sb = new StringBuilder(512);
            Native.GetWindowText(hWnd, sb, sb.Capacity);

            string[] app;
            if (!apps.TryGetValue(pid, out app)) { app = AppInfo(pid); apps[pid] = app; }

            Screen s = Monitors.OfWindow(hWnd, screens);
            var it = new WinItem
            {
                Handle = hWnd,
                Title = sb.ToString(),
                App = app[0],
                Where = s != null ? Monitors.Name(s) : "Off screen",
                OffMain = s == null || !s.Primary,
                Icon = IconFor(hWnd, app[1]),
            };
            (it.OffMain ? off : on).Add(it);
            seen.Add(hWnd);
            return true;
        }, IntPtr.Zero);

        // Forget icons of windows that are gone.
        var stale = new List<IntPtr>();
        foreach (IntPtr h in iconCache.Keys) if (!seen.Contains(h)) stale.Add(h);
        foreach (IntPtr h in stale) { if (iconCache[h] != null) iconCache[h].Dispose(); iconCache.Remove(h); }

        // Windows away from the main display first: those are the ones to fetch.
        off.AddRange(on);
        return off;
    }

    static bool IsPickable(IntPtr hWnd, uint selfPid, out uint pid)
    {
        pid = 0;
        if (!Native.IsWindowVisible(hWnd)) return false;
        if (Native.GetWindowTextLength(hWnd) == 0) return false;
        long ex = Native.GetWindowLongPtr(hWnd, Native.GWL_EXSTYLE).ToInt64();
        bool appWindow = (ex & Native.WS_EX_APPWINDOW) != 0;
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && !appWindow) return false;
        if (Native.GetWindow(hWnd, Native.GW_OWNER) != IntPtr.Zero && !appWindow) return false;
        int cloaked;
        if (Native.DwmGetWindowAttribute(hWnd, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return false;
        Native.GetWindowThreadProcessId(hWnd, out pid);
        return pid != selfPid;
    }

    // [display name, exe path or null]
    static string[] AppInfo(uint pid)
    {
        string path = null;
        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h != IntPtr.Zero)
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (Native.QueryFullProcessImageName(h, 0, sb, ref size)) path = sb.ToString();
            Native.CloseHandle(h);
        }

        string name = null;
        if (path != null)
        {
            try
            {
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(path);
                name = !string.IsNullOrWhiteSpace(v.FileDescription) ? v.FileDescription.Trim()
                     : !string.IsNullOrWhiteSpace(v.ProductName) ? v.ProductName.Trim() : null;
            }
            catch { }
            if (name == null) name = System.IO.Path.GetFileNameWithoutExtension(path);
        }
        if (name == null)
        {
            try { name = Process.GetProcessById((int)pid).ProcessName; } catch { name = "Unknown program"; }
        }
        return new[] { name, path };
    }

    static Bitmap IconFor(IntPtr hWnd, string exePath)
    {
        Bitmap cached;
        if (iconCache.TryGetValue(hWnd, out cached)) return cached;

        Bitmap bmp = null;
        IntPtr hIcon = IntPtr.Zero;
        // Ask the window, but never wait on a hung app.
        foreach (int kind in new[] { 1, 2, 0 })
        {
            IntPtr res;
            if (Native.SendMessageTimeout(hWnd, Native.WM_GETICON, new IntPtr(kind), IntPtr.Zero, Native.SMTO_ABORTIFHUNG, 60, out res) != IntPtr.Zero && res != IntPtr.Zero)
            { hIcon = res; break; }
        }
        if (hIcon == IntPtr.Zero) hIcon = Native.GetClassLongPtr(hWnd, Native.GCLP_HICON);
        if (hIcon == IntPtr.Zero) hIcon = Native.GetClassLongPtr(hWnd, Native.GCLP_HICONSM);

        try
        {
            if (hIcon != IntPtr.Zero)
                using (Icon ic = Icon.FromHandle(hIcon)) bmp = ic.ToBitmap();
            else if (exePath != null)
                using (Icon ic = Icon.ExtractAssociatedIcon(exePath)) bmp = ic.ToBitmap();
        }
        catch { bmp = null; }

        iconCache[hWnd] = bmp;
        return bmp;
    }

    // Restores the window, centres it on the work area (shrunk to fit if needed),
    // then maximizes it again if it was maximized. Returns an error message or null.
    public static string MoveTo(IntPtr hWnd, Rectangle wa)
    {
        bool wasMax = false;
        if (Native.IsIconic(hWnd)) Native.ShowWindow(hWnd, Native.SW_RESTORE);
        if (Native.IsZoomed(hWnd)) { wasMax = true; Native.ShowWindow(hWnd, Native.SW_RESTORE); }

        Native.RECT r;
        if (!Native.GetWindowRect(hWnd, out r)) return "Could not read that window's position.";
        int w = Math.Min(r.Right - r.Left, wa.Width);
        int h = Math.Min(r.Bottom - r.Top, wa.Height);
        if (w < 200) w = Math.Min(800, wa.Width);
        if (h < 150) h = Math.Min(600, wa.Height);
        int x = wa.Left + (wa.Width - w) / 2;
        int y = wa.Top + (wa.Height - h) / 2;

        if (!Native.SetWindowPos(hWnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE))
        {
            int code = Marshal.GetLastWin32Error();
            if (code == 5)
                return "That program runs as administrator. Run Bosun as administrator to move it.";
            return "The move failed (Windows error " + code + ").";
        }

        // Crossing monitors with different scaling can make an app resize itself; re-place it once.
        if (Native.GetWindowRect(hWnd, out r) && !wa.IntersectsWith(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)))
            Native.SetWindowPos(hWnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

        if (wasMax) Native.ShowWindow(hWnd, Native.SW_MAXIMIZE);
        Native.SetForegroundWindow(hWnd);
        return null;
    }
}

// Rounded button: filled accent (Primary) or a quiet icon button.
class FlatButton : Button
{
    public bool Primary;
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
            if (down || hover) Theme.FillRound(g, down ? Theme.PressSoft : Theme.HoverSoft, r, radius);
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

// The window list: one card per window, drawn by hand on a double-buffered list box.
class WindowList : ListBox
{
    int hover = -1;
    public string EmptyText = "";

    public WindowList()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = Theme.S(60);
        BorderStyle = BorderStyle.None;
        IntegralHeight = false;
        BackColor = Theme.Bg;
        AccessibleName = "Windows";
    }

    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = IndexFromPoint(e.Location);
        if (i != hover) { hover = i; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x0115 || m.Msg == 0x020A) Invalidate(); // WM_VSCROLL, WM_MOUSEWHEEL
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        if (Items.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Theme.Ui, new Rectangle(0, Theme.S(24), Width, Theme.S(30)), Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            return;
        }
        for (int i = Math.Max(0, TopIndex); i < Items.Count; i++)
        {
            Rectangle r = GetItemRectangle(i);
            if (r.Top > Height) break;
            DrawRow(g, (WinItem)Items[i], r, i == SelectedIndex, i == hover);
        }
    }

    void DrawRow(Graphics g, WinItem it, Rectangle r, bool selected, bool hot)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new RectangleF(r.X + Theme.S(14) + 0.5f, r.Y + Theme.S(3) + 0.5f, r.Width - Theme.S(28) - 1, r.Height - Theme.S(6) - 1);
        float radius = Theme.S(8);
        Theme.FillRound(g, selected ? Theme.AccentSoft : Theme.Surface, card, radius);
        Theme.DrawRound(g, selected ? Theme.Accent : hot ? Theme.BorderStrong : Theme.Border, card, radius, selected ? 1.5f : 1f);

        int iconSize = Theme.S(24);
        var iconRect = new Rectangle((int)card.X + Theme.S(16), (int)(card.Y + (card.Height - iconSize) / 2), iconSize, iconSize);
        if (it.Icon != null)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(it.Icon, iconRect);
        }
        else
            Theme.FillRound(g, Theme.Border, iconRect, Theme.S(5));

        // Where the window is now.
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        Size ts = TextRenderer.MeasureText(g, it.Where, Theme.SmallSemibold, Size.Empty, flags);
        int chipH = Theme.S(24), chipW = ts.Width + Theme.S(20);
        var chip = new Rectangle((int)card.Right - Theme.S(16) - chipW, (int)(card.Y + (card.Height - chipH) / 2), chipW, chipH);
        Theme.FillRound(g, it.OffMain ? Theme.WarmSoft : selected ? Theme.Surface : Theme.ChipBg, chip, chipH / 2f);
        TextRenderer.DrawText(g, it.Where, Theme.SmallSemibold, chip, it.OffMain ? Theme.WarmText : Theme.Muted,
            flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        int tx = iconRect.Right + Theme.S(14);
        int tw = Math.Max(10, chip.Left - Theme.S(14) - tx);
        var tf = flags | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(g, it.Title, Theme.UiSemibold, new Rectangle(tx, (int)card.Y + Theme.S(9), tw, Theme.S(20)), Theme.Text, tf);
        TextRenderer.DrawText(g, it.App, Theme.Small, new Rectangle(tx, (int)card.Y + Theme.S(29), tw, Theme.S(17)), Theme.Muted, tf);
    }
}

// A small map of the monitors as they are arranged; click one to pick where windows go.
class MonitorMap : Control
{
    Screen[] screens = new Screen[0];
    int selected = -1, hover = -1;
    readonly ToolTip tip = Theme.Tip();
    public event EventHandler SelectedChanged;

    public MonitorMap()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleName = "Target monitor";
        AccessibleRole = AccessibleRole.List;
    }

    public Screen Selected { get { return selected >= 0 && selected < screens.Length ? screens[selected] : null; } }

    public void SetScreens(Screen[] list, string keepDevice)
    {
        screens = list;
        selected = -1;
        for (int i = 0; i < list.Length; i++)
            if (keepDevice != null && list[i].DeviceName == keepDevice) selected = i;
        if (selected < 0)
            for (int i = 0; i < list.Length; i++) if (list[i].Primary) selected = i;
        if (selected < 0 && list.Length > 0) selected = 0;
        hover = -1;
        Invalidate();
    }

    void Select(int i)
    {
        if (i < 0 || i >= screens.Length || i == selected) return;
        selected = i;
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
    }

    RectangleF[] MapRects()
    {
        var rects = new RectangleF[screens.Length];
        if (screens.Length == 0) return rects;
        Rectangle u = screens[0].Bounds;
        foreach (Screen s in screens) u = Rectangle.Union(u, s.Bounds);
        float pad = Theme.S(3);
        float sc = Math.Min((Width - pad * 2) / u.Width, (Height - pad * 2) / u.Height);
        float ox = pad, oy = (Height - u.Height * sc) / 2;
        float gap = Theme.S(2);
        for (int i = 0; i < screens.Length; i++)
        {
            Rectangle b = screens[i].Bounds;
            rects[i] = new RectangleF(ox + (b.X - u.X) * sc + gap, oy + (b.Y - u.Y) * sc + gap, b.Width * sc - gap * 2, b.Height * sc - gap * 2);
        }
        return rects;
    }

    int HitTest(Point p)
    {
        RectangleF[] rects = MapRects();
        for (int i = 0; i < rects.Length; i++) if (rects[i].Contains(p)) return i;
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF[] rects = MapRects();
        float radius = Theme.S(4);
        for (int i = 0; i < rects.Length; i++)
        {
            RectangleF r = rects[i];
            bool sel = i == selected, hot = i == hover && !sel;
            Theme.FillRound(g, sel ? Theme.Accent : hot ? Theme.AccentSoft : Theme.Surface, r, radius);
            Theme.DrawRound(g, sel ? Theme.Accent : hot ? Theme.Accent : Theme.BorderStrong, r, radius, 1f);
            string label = screens[i].Primary ? "Main" : Monitors.Number(screens[i]);
            TextRenderer.DrawText(g, label, Theme.SmallSemibold, Rectangle.Round(r), sel ? Theme.OnAccent : hot ? Theme.Accent : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            if (sel && Focused && ShowFocusCues)
            {
                float o = Theme.S(2);
                Theme.DrawRound(g, Theme.Accent, new RectangleF(r.X - o, r.Y - o, r.Width + o * 2, r.Height + o * 2), radius + o, 1f);
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = HitTest(e.Location);
        if (i != hover)
        {
            hover = i;
            tip.SetToolTip(this, i >= 0 ? Monitors.Name(screens[i]) + "  " + screens[i].Bounds.Width + "x" + screens[i].Bounds.Height : null);
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        Focus();
        int i = HitTest(e.Location);
        if (i >= 0) Select(i);
        base.OnMouseClick(e);
    }

    protected override bool IsInputKey(Keys k)
    {
        return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up) { Select(selected - 1); e.Handled = true; }
        if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down) { Select(selected + 1); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override AccessibleObject CreateAccessibilityInstance() { return new MapAccessible(this); }

    class MapAccessible : ControlAccessibleObject
    {
        readonly MonitorMap map;
        public MapAccessible(MonitorMap m) : base(m) { map = m; }
        public override string Value { get { return map.Selected != null ? Monitors.Name(map.Selected) : ""; } set { } }
    }
}

class MainForm : Form
{
    readonly Panel header = new Panel();
    readonly Panel body = new Panel();
    readonly Panel footer = new Panel();
    readonly SearchBox search = new SearchBox();
    readonly FlatButton refresh = new FlatButton();
    readonly FlatButton themeButton = new FlatButton();
    readonly FlatButton move = new FlatButton();
    readonly ToolTip tips = Theme.Tip();
    bool statusError;
    readonly WindowList list = new WindowList();
    readonly MonitorMap map = new MonitorMap();
    readonly Label moveLabel = new Label();
    readonly Label status = new Label();
    List<WinItem> all = new List<WinItem>();
    Screen[] screens = new Screen[0];
    IntPtr keepHandle = IntPtr.Zero;

    public MainForm()
    {
        Text = "Bosun";
        AutoScaleMode = AutoScaleMode.None;
        Font = Theme.Ui;
        BackColor = Theme.Bg;
        ClientSize = new Size(Theme.S(760), Theme.S(600));
        MinimumSize = new Size(Theme.S(560), Theme.S(420));
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        // Header: mark, wordmark, search, refresh.
        header.Dock = DockStyle.Top;
        header.Height = Theme.S(68);
        header.BackColor = Theme.Surface;
        header.Paint += PaintHeader;
        header.Resize += delegate { LayoutHeader(); };
        search.Size = new Size(Theme.S(260), Theme.S(36));
        search.Box.TextChanged += delegate { Fill(); };
        search.Box.KeyDown += SearchKeys;
        refresh.Glyph = Theme.GlyphRefresh;
        refresh.Size = new Size(Theme.S(36), Theme.S(36));
        refresh.AccessibleName = "Refresh";
        refresh.Click += delegate { Reload(); };
        tips.SetToolTip(refresh, "Refresh (F5)");
        themeButton.Size = new Size(Theme.S(36), Theme.S(36));
        themeButton.Click += delegate { CycleTheme(); };
        header.Controls.Add(search);
        header.Controls.Add(refresh);
        header.Controls.Add(themeButton);

        // Body: the window list and a one-line result.
        body.Dock = DockStyle.Fill;
        body.BackColor = Theme.Bg;
        body.Padding = new Padding(0, Theme.S(10), 0, Theme.S(4));
        list.Dock = DockStyle.Fill;
        list.DoubleClick += delegate { MoveSelected(); };
        list.SelectedIndexChanged += delegate { UpdateMoveButton(); };
        status.Dock = DockStyle.Bottom;
        status.Height = Theme.S(26);
        status.Padding = new Padding(Theme.S(16), 0, Theme.S(16), 0);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.AutoEllipsis = true;
        status.Visible = false;
        body.Controls.Add(list);
        body.Controls.Add(status);

        // Footer: target monitor and the action.
        footer.Dock = DockStyle.Bottom;
        footer.Height = Theme.S(96);
        footer.BackColor = Theme.Surface;
        footer.Paint += (s, e) => { using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
        footer.Resize += delegate { LayoutFooter(); };
        moveLabel.Text = "Move to";
        moveLabel.Font = Theme.Small;
        moveLabel.ForeColor = Theme.Muted;
        moveLabel.AutoSize = true;
        map.Size = new Size(Theme.S(280), Theme.S(52));
        map.SelectedChanged += delegate { UpdateMoveButton(); };
        move.Primary = true;
        move.Height = Theme.S(40);
        move.Click += delegate { MoveSelected(); };
        footer.Controls.Add(moveLabel);
        footer.Controls.Add(map);
        footer.Controls.Add(move);

        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(header);

        AcceptButton = move;
        KeyDown += FormKeys;
        Activated += delegate { Reload(); };
        list.HandleCreated += delegate { ApplyChrome(); };
        ApplyTheme();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyChrome();
    }

    // Follows Windows when the theme is "system": Settings sends this when apps switch light/dark.
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == Native.WM_SETTINGCHANGE && m.LParam != IntPtr.Zero && Theme.Mode == "system"
            && Marshal.PtrToStringUni(m.LParam) == "ImmersiveColorSet" && Theme.WantDark() != Theme.Dark)
            ApplyTheme();
    }

    void CycleTheme()
    {
        Theme.Mode = Theme.Mode == "system" ? "light" : Theme.Mode == "light" ? "dark" : "system";
        Settings.Set("Theme", Theme.Mode);
        ApplyTheme();
    }

    // Recolours every control from the palette; custom-drawn parts read Theme when they repaint.
    void ApplyTheme()
    {
        Theme.Apply(Theme.WantDark());
        BackColor = Theme.Bg;
        header.BackColor = Theme.Surface;
        footer.BackColor = Theme.Surface;
        body.BackColor = Theme.Bg;
        list.BackColor = Theme.Bg;
        search.Box.BackColor = Theme.Field;
        search.Box.ForeColor = Theme.Text;
        moveLabel.ForeColor = Theme.Muted;
        status.ForeColor = statusError ? Theme.Error : Theme.Muted;

        string mode = Theme.Mode == "system" ? "System" : Theme.Mode == "light" ? "Light" : "Dark";
        string next = Theme.Mode == "system" ? "Light" : Theme.Mode == "light" ? "Dark" : "System";
        themeButton.Glyph = Theme.Mode == "system" ? Theme.GlyphSystem : Theme.Mode == "light" ? Theme.GlyphSun : Theme.GlyphMoon;
        themeButton.AccessibleName = "Theme: " + mode;
        tips.SetToolTip(themeButton, "Theme: " + mode + " (click for " + next + ")");

        ApplyChrome();
        Invalidate(true);
    }

    // Title bar and scroll bar follow the palette too.
    void ApplyChrome()
    {
        if (!IsHandleCreated) return;
        int dark = Theme.Dark ? 1 : 0;
        if (Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4) != 0)
            Native.DwmSetWindowAttribute(Handle, 19, ref dark, 4); // pre-20H1 attribute number
        int caption = Theme.ColorRef(Theme.Surface), text = Theme.ColorRef(Theme.Text);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_CAPTION_COLOR, ref caption, 4);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TEXT_COLOR, ref text, 4);
        if (list.IsHandleCreated) Native.SetWindowTheme(list.Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Always open on the main display, never on a screen that might be off.
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        int w = Math.Min(Width, wa.Width), h = Math.Min(Height, wa.Height);
        SetBounds(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h);
        list.Select();
    }

    void PaintHeader(object sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int mark = Theme.S(34);
        Logo.Draw(g, new RectangleF(Theme.S(20), (header.Height - mark) / 2f, mark, mark));
        TextRenderer.DrawText(g, "Bosun", Theme.Wordmark, new Rectangle(Theme.S(20) + mark + Theme.S(12), 0, Theme.S(200), header.Height),
            Theme.Brand, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        using (var p = new Pen(Theme.Border)) g.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
    }

    void LayoutHeader()
    {
        int right = header.Width - Theme.S(20);
        themeButton.Location = new Point(right - themeButton.Width, (header.Height - themeButton.Height) / 2);
        refresh.Location = new Point(themeButton.Left - Theme.S(4) - refresh.Width, (header.Height - refresh.Height) / 2);
        search.Location = new Point(refresh.Left - Theme.S(8) - search.Width, (header.Height - search.Height) / 2);
    }

    void LayoutFooter()
    {
        moveLabel.Location = new Point(Theme.S(20), Theme.S(12));
        map.Location = new Point(Theme.S(17), Theme.S(32));
        move.Location = new Point(footer.Width - Theme.S(20) - move.Width, (footer.Height - move.Height) / 2);
    }

    void UpdateMoveButton()
    {
        Screen target = map.Selected;
        move.Text = target != null ? "Move to " + Monitors.Name(target) : "Move";
        Size ts = TextRenderer.MeasureText(move.Text, move.Font);
        move.Width = Math.Max(Theme.S(150), ts.Width + Theme.S(40));
        move.Enabled = list.SelectedIndex >= 0 && target != null;
        LayoutFooter();
    }

    void SetStatus(string text, bool error)
    {
        status.Text = text;
        statusError = error;
        status.ForeColor = error ? Theme.Error : Theme.Muted;
        status.Visible = !string.IsNullOrEmpty(text);
    }

    void Reload()
    {
        if (list.SelectedIndex >= 0) keepHandle = ((WinItem)list.SelectedItem).Handle;
        string keepDevice = map.Selected != null ? map.Selected.DeviceName : null;
        screens = Monitors.Ordered();
        map.SetScreens(screens, keepDevice);
        all = WindowOps.List(screens);
        Fill();
    }

    // Shows the windows that match the search, keeping the selection where possible.
    void Fill()
    {
        if (list.SelectedIndex >= 0) keepHandle = ((WinItem)list.SelectedItem).Handle;
        string q = search.Box.Text.Trim();
        int top = list.TopIndex;

        list.BeginUpdate();
        list.Items.Clear();
        int sel = -1;
        foreach (WinItem it in all)
        {
            if (q.Length > 0 && it.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                             && it.App.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
            int i = list.Items.Add(it);
            if (it.Handle == keepHandle) sel = i;
        }
        if (sel < 0 && list.Items.Count > 0) sel = 0;
        list.SelectedIndex = sel;
        if (top < list.Items.Count) list.TopIndex = top;
        list.EmptyText = all.Count == 0 ? "No windows open" : "No windows match";
        list.EndUpdate();
        list.Invalidate();
        UpdateMoveButton();
    }

    void MoveSelected()
    {
        var it = list.SelectedItem as WinItem;
        Screen target = map.Selected;
        if (it == null || target == null) return;
        if (!Native.IsWindow(it.Handle)) { SetStatus("That window has closed.", true); Reload(); return; }

        string error = WindowOps.MoveTo(it.Handle, target.WorkingArea);
        if (error != null) { SetStatus(error, true); return; }
        SetStatus("Moved " + it.Title + " to " + Monitors.Name(target) + ".", false);
        keepHandle = it.Handle;
        Reload();
    }

    void SearchKeys(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Down && list.Items.Count > 0) { list.Focus(); e.Handled = true; }
        if (e.KeyCode == Keys.Escape && search.Box.TextLength > 0) { search.Box.Clear(); e.Handled = true; e.SuppressKeyPress = true; }
    }

    void FormKeys(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F5) { Reload(); e.Handled = true; }
        if (e.Control && e.KeyCode == Keys.F) { search.Box.Focus(); search.Box.SelectAll(); e.Handled = true; }
    }
}

static class Program
{
    [STAThread]
    static void Main()
    {
        // Per-monitor DPI awareness so window and monitor coordinates are real pixels.
        try { if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware(); }
        catch (EntryPointNotFoundException) { Native.SetProcessDPIAware(); }

        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;
        Theme.LoadMode();

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}
