// Display deck: pick a window and bring it to a chosen monitor.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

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

    // "2560 x 1440, 125%, 144 Hz" from the monitor's current mode and effective DPI.
    public static string Details(Screen s)
    {
        var parts = new List<string>();
        var dm = new Native.DEVMODE();
        dm.dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE));
        bool mode = false;
        try { mode = Native.EnumDisplaySettings(s.DeviceName, -1, ref dm); } catch { }
        parts.Add(mode ? dm.dmPelsWidth + " x " + dm.dmPelsHeight : s.Bounds.Width + " x " + s.Bounds.Height);
        try
        {
            var pt = new Native.POINT { X = s.Bounds.Left + s.Bounds.Width / 2, Y = s.Bounds.Top + s.Bounds.Height / 2 };
            IntPtr hMon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            uint dx, dy;
            if (Native.GetDpiForMonitor(hMon, 0, out dx, out dy) == 0) parts.Add((int)Math.Round(dx * 100 / 96.0) + "%");
        }
        catch { }
        if (mode && dm.dmDisplayFrequency > 1) parts.Add(dm.dmDisplayFrequency + " Hz");
        return string.Join(", ", parts.ToArray());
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
    public bool OffScreen;   // on no monitor at all (a monitor was unplugged, or the app saved a bad position)
    public string Device;    // the monitor it is on, null when off screen
    public string Exe;       // program file name, for saved layouts
    public Bitmap Icon;
}

static class WindowOps
{
    static readonly Dictionary<IntPtr, Bitmap> iconCache = new Dictionary<IntPtr, Bitmap>();

    public static List<WinItem> List(Screen[] screens)
    {
        uint selfPid = (uint)Process.GetCurrentProcess().Id;
        var apps = new Dictionary<uint, string[]>();
        var lost = new List<WinItem>();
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

            bool offScreen = IsOffScreen(hWnd);
            Screen s = offScreen ? null : Monitors.OfWindow(hWnd, screens);
            var it = new WinItem
            {
                Handle = hWnd,
                Title = sb.ToString(),
                App = app[0],
                Where = s != null ? Monitors.Name(s) : "Off screen",
                OffMain = s == null || !s.Primary,
                OffScreen = s == null,
                Device = s != null ? s.DeviceName : null,
                Exe = app[1] != null ? Path.GetFileName(app[1]) : app[0],
                Icon = IconFor(hWnd, app[1]),
            };
            (it.OffScreen ? lost : it.OffMain ? off : on).Add(it);
            seen.Add(hWnd);
            return true;
        }, IntPtr.Zero);

        // Forget icons of windows that are gone.
        var stale = new List<IntPtr>();
        foreach (IntPtr h in iconCache.Keys) if (!seen.Contains(h)) stale.Add(h);
        foreach (IntPtr h in stale) { if (iconCache[h] != null) iconCache[h].Dispose(); iconCache.Remove(h); }

        // Lost windows first, then the ones on other monitors: those are the ones to fetch.
        lost.AddRange(off);
        lost.AddRange(on);
        return lost;
    }

    // How many pickable windows are away from the main display (for the Home tile).
    public static int CountOffMain(Screen[] screens)
    {
        uint selfPid = (uint)Process.GetCurrentProcess().Id;
        int n = 0;
        Native.EnumWindows((hWnd, l) =>
        {
            uint pid;
            if (!IsPickable(hWnd, selfPid, out pid)) return true;
            Screen s = IsOffScreen(hWnd) ? null : Monitors.OfWindow(hWnd, screens);
            if (s == null || !s.Primary) n++;
            return true;
        }, IntPtr.Zero);
        return n;
    }

    // A window that touches no monitor. For a minimized window Windows checks where it will restore to.
    public static bool IsOffScreen(IntPtr hWnd)
    {
        return Native.MonitorFromWindow(hWnd, Native.MONITOR_DEFAULTTONULL) == IntPtr.Zero;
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
    public static string MoveTo(IntPtr hWnd, Rectangle wa) { return MoveTo(hWnd, wa, false); }

    // quiet: used when moving many windows at once. A minimized window goes back to the taskbar
    // after the move and nothing is brought to the front.
    public static string MoveTo(IntPtr hWnd, Rectangle wa, bool quiet)
    {
        bool wasMax = false, wasMin = Native.IsIconic(hWnd);
        if (wasMin) Native.ShowWindow(hWnd, Native.SW_RESTORE);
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
        if (quiet && wasMin) Native.ShowWindow(hWnd, Native.SW_SHOWMINNOACTIVE);
        else if (!quiet) Native.SetForegroundWindow(hWnd);
        return null;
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
        Theme.FillRound(g, it.OffScreen ? Theme.BadSoft : it.OffMain ? Theme.WarmSoft : selected ? Theme.Surface : Theme.ChipBg, chip, chipH / 2f);
        TextRenderer.DrawText(g, it.Where, Theme.SmallSemibold, chip, it.OffScreen ? Theme.BadText : it.OffMain ? Theme.WarmText : Theme.Muted,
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
            tip.SetToolTip(this, i >= 0 ? Monitors.Name(screens[i]) + ": " + Monitors.Details(screens[i]) : null);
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
        public override string Value { get { return map.Selected != null ? Monitors.Name(map.Selected) + ", " + Monitors.Details(map.Selected) : ""; } set { } }
    }
}

class DisplayDeck : IDeck
{
    public string Id { get { return "display"; } }
    public string Title { get { return "Display"; } }
    public string Glyph { get { return Theme.GlyphDisplay; } }
    public DeckPage CreatePage(MainForm host) { return new DisplayPage(host); }

    public string Status(out bool warm)
    {
        int n = WindowOps.CountOffMain(Monitors.Ordered());
        warm = n > 0;
        if (n == 0) return "All windows on the main display";
        return n == 1 ? "1 window off the main display" : n + " windows off the main display";
    }
}

class DisplayPage : DeckPage
{
    readonly Panel body = new Panel();
    readonly Panel footer = new Panel();
    readonly SearchBox search = new SearchBox();
    readonly FlatButton refresh = new FlatButton();
    readonly FlatButton move = new FlatButton();
    readonly FlatButton gather = new FlatButton();
    readonly FlatButton identify = new FlatButton();
    readonly FlatButton layouts = new FlatButton();
    readonly WindowList list = new WindowList();
    readonly MonitorMap map = new MonitorMap();
    readonly Label moveLabel = new Label();
    readonly Label status = new Label();
    List<WinItem> all = new List<WinItem>();
    Screen[] screens = new Screen[0];
    IntPtr keepHandle = IntPtr.Zero;
    bool statusError;

    public DisplayPage(MainForm host) : base(host)
    {
        search.Size = new Size(Theme.S(260), Theme.S(36));
        search.Box.TextChanged += delegate { Fill(); };
        search.Box.KeyDown += SearchKeys;
        refresh.Glyph = Theme.GlyphRefresh;
        refresh.Size = new Size(Theme.S(36), Theme.S(36));
        refresh.AccessibleName = "Refresh";
        refresh.Click += delegate { Reload(); };
        host.Tips.SetToolTip(refresh, "Refresh (F5)");

        // Body: the window list and a one-line result.
        body.Dock = DockStyle.Fill;
        body.Padding = new Padding(0, Theme.S(10), 0, Theme.S(4));
        list.Dock = DockStyle.Fill;
        list.DoubleClick += delegate { MoveSelected(); };
        list.SelectedIndexChanged += delegate { UpdateMoveButton(); };
        list.HandleCreated += delegate { ApplyChrome(); };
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
        footer.Paint += (s, e) => { using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
        footer.Resize += delegate { LayoutFooter(); };
        moveLabel.Text = "Move to";
        moveLabel.Font = Theme.Small;
        moveLabel.AutoSize = true;
        map.Size = new Size(Theme.S(230), Theme.S(52));
        map.SelectedChanged += delegate { UpdateMoveButton(); };
        move.Primary = true;
        move.Height = Theme.S(40);
        move.Click += delegate { MoveSelected(); };
        gather.Outline = true;
        gather.Height = Theme.S(40);
        gather.Click += delegate { GatherAll(); };
        host.Tips.SetToolTip(gather, "Moves every window on another monitor, or off screen, to this one");
        identify.Outline = true;
        identify.Text = "Identify";
        identify.Font = Theme.Small;
        identify.Click += delegate { IdentifyForm.ShowAll(); };
        host.Tips.SetToolTip(identify, "Show each monitor's name on it for a moment (Ctrl+I)");
        layouts.Outline = true;
        layouts.Text = "Layouts";
        layouts.Font = Theme.Small;
        // Identify and Layouts sit stacked beside the map, so Bring all keeps its room in the footer.
        int side = Math.Max(TextRenderer.MeasureText(identify.Text, Theme.Small).Width, TextRenderer.MeasureText(layouts.Text, Theme.Small).Width) + Theme.S(22);
        identify.Size = new Size(side, Theme.S(24));
        layouts.Size = new Size(side, Theme.S(24));
        layouts.Click += delegate { LayoutMenu(); };
        host.Tips.SetToolTip(layouts, "Save where every window is, and put them back later");
        footer.Controls.Add(moveLabel);
        footer.Controls.Add(identify);
        footer.Controls.Add(layouts);
        footer.Controls.Add(gather);
        footer.Controls.Add(map);
        footer.Controls.Add(move);

        Controls.Add(body);
        Controls.Add(footer);
    }

    public override Control[] HeaderControls { get { return new Control[] { search, refresh }; } }
    public override IButtonControl Accept { get { return move; } }
    public override void FocusFirst() { list.Select(); }

    public override void ApplyTheme()
    {
        base.ApplyTheme();
        body.BackColor = Theme.Bg;
        footer.BackColor = Theme.Surface;
        list.BackColor = Theme.Bg;
        search.Box.BackColor = Theme.Field;
        search.Box.ForeColor = Theme.Text;
        moveLabel.ForeColor = Theme.Muted;
        status.ForeColor = statusError ? Theme.Error : Theme.Muted;
    }

    public override void ApplyChrome()
    {
        if (list.IsHandleCreated) Native.SetWindowTheme(list.Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
    }

    public override bool HandleKey(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && search.Box.TextLength > 0)
        {
            search.Box.Clear(); e.SuppressKeyPress = true; return true;
        }
        if (e.Control && e.KeyCode == Keys.F) { search.Box.Focus(); search.Box.SelectAll(); return true; }
        if (e.Control && e.KeyCode == Keys.I) { IdentifyForm.ShowAll(); return true; }
        return false;
    }

    void LayoutFooter()
    {
        moveLabel.Location = new Point(Theme.S(20), Theme.S(12));
        map.Location = new Point(Theme.S(17), Theme.S(32));
        identify.Location = new Point(map.Right + Theme.S(12), map.Top);
        layouts.Location = new Point(identify.Left, map.Bottom - layouts.Height);
        move.Location = new Point(footer.Width - Theme.S(20) - move.Width, (footer.Height - move.Height) / 2);
        gather.Location = new Point(move.Left - Theme.S(10) - gather.Width, move.Top);
        gather.Visible = gather.Left > layouts.Right + Theme.S(10);
    }

    void UpdateMoveButton()
    {
        Screen target = map.Selected;
        move.Text = target != null ? "Move to " + Monitors.Name(target) : "Move";
        Size ts = TextRenderer.MeasureText(move.Text, move.Font);
        move.Width = Math.Max(Theme.S(150), ts.Width + Theme.S(40));
        move.Enabled = list.SelectedIndex >= 0 && target != null;

        int away = Away(target).Count;
        gather.Text = away > 0 ? "Bring all " + away + " here" : "Bring all here";
        gather.Width = TextRenderer.MeasureText(gather.Text, gather.Font).Width + Theme.S(32);
        gather.Enabled = away > 0;
        LayoutFooter();
    }

    void SetStatus(string text, bool error)
    {
        status.Text = text;
        statusError = error;
        status.ForeColor = error ? Theme.Error : Theme.Muted;
        status.Visible = !string.IsNullOrEmpty(text);
    }

    public override void Reload()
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
        Logbook.Write("display.move", error == null ? "ok to " + Monitors.Name(target) : "failed");
        if (error != null) { SetStatus(error, true); return; }
        SetStatus("Moved " + it.Title + " to " + Monitors.Name(target) + ".", false);
        keepHandle = it.Handle;
        Reload();
    }

    // Windows that are not on the target monitor, including lost ones.
    List<WinItem> Away(Screen target)
    {
        var list = new List<WinItem>();
        if (target == null) return list;
        foreach (WinItem it in all)
            if (it.OffScreen || !string.Equals(it.Device, target.DeviceName, StringComparison.OrdinalIgnoreCase)) list.Add(it);
        return list;
    }

    void GatherAll()
    {
        Screen target = map.Selected;
        List<WinItem> away = Away(target);
        if (away.Count == 0) return;
        int moved = 0, admin = 0, failed = 0;
        foreach (WinItem it in away)
        {
            if (!Native.IsWindow(it.Handle)) continue;
            string error = WindowOps.MoveTo(it.Handle, target.WorkingArea, true);
            if (error == null) moved++;
            else if (error.Contains("administrator")) admin++;
            else failed++;
        }
        string text = "Moved " + moved + (moved == 1 ? " window" : " windows") + " to " + Monitors.Name(target) + ".";
        if (admin > 0) text += " " + admin + " run" + (admin == 1 ? "s" : "") + " as administrator and stayed put.";
        if (failed > 0) text += " " + failed + " could not be moved.";
        Logbook.Write("display.gather", "moved " + moved + " to " + Monitors.Name(target) + (admin > 0 ? " admin " + admin : "") + (failed > 0 ? " failed " + failed : ""));
        SetStatus(text, admin + failed > 0 && moved == 0);
        Reload();
    }

    // Save the current layout, restore a saved one, or delete one.
    void LayoutMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new ThemedRenderer(), Font = Theme.Ui, ShowImageMargin = false };
        menu.Items.Add("Save the current layout...", null, delegate
        {
            string name = AskText.Ask(Host, "Save layout", "A name for where the windows are now, e.g. Docked or Laptop only.", "");
            if (string.IsNullOrEmpty(name)) return;
            try
            {
                int n = Layouts.Save(name, all);
                SetStatus("Saved \"" + name + "\": " + Format.Count(n, "window", "windows") + ".", false);
                Logbook.Write("display.layout", "saved " + n + " windows");
            }
            catch (Exception ex) { SetStatus("The layout could not be saved: " + ex.Message, true); }
        });
        List<SavedLayout> saved = Layouts.Load();
        if (saved.Count > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
            foreach (SavedLayout l in saved)
            {
                SavedLayout layout = l;
                menu.Items.Add("Restore \"" + l.Name + "\"  (" + Format.Count(l.Windows != null ? l.Windows.Count : 0, "window", "windows") + ", " + l.Saved + ")", null, delegate { RestoreLayout(layout); });
            }
            var del = new ToolStripMenuItem("Delete");
            foreach (SavedLayout l in saved)
            {
                string name = l.Name;
                del.DropDownItems.Add(name, null, delegate { Layouts.Delete(name); SetStatus("Deleted \"" + name + "\".", false); });
            }
            del.DropDown.Renderer = new ThemedRenderer();
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(del);
        }
        menu.Closed += delegate { BeginInvoke((Action)(() => menu.Dispose())); };
        menu.Show(layouts, new Point(0, layouts.Height));
    }

    void RestoreLayout(SavedLayout layout)
    {
        Reload();
        int admin;
        string done = Layouts.Restore(layout, all, out admin);
        SetStatus("Restored \"" + layout.Name + "\": " + done + " windows." + (admin > 0 ? " " + admin + " run as administrator and stayed put." : ""), false);
        Logbook.Write("display.layout", "restored " + done);
        Reload();
    }

    void SearchKeys(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Down && list.Items.Count > 0) { list.Focus(); e.Handled = true; }
    }
}

// A big label shown on each monitor for a moment, matching the map ("Main", "2", "3").
class IdentifyForm : Form
{
    static readonly List<IdentifyForm> open = new List<IdentifyForm>();
    readonly string label, name;
    readonly Timer timer = new Timer();

    public static void ShowAll()
    {
        foreach (IdentifyForm f in open.ToArray()) f.Close();
        foreach (Screen s in Monitors.Ordered())
        {
            var f = new IdentifyForm(s);
            open.Add(f);
            f.Show();
        }
    }

    IdentifyForm(Screen s)
    {
        label = s.Primary ? "Main" : Monitors.Number(s);
        name = Monitors.Name(s);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Accent;
        int w = Theme.S(260), h = Theme.S(170);
        Rectangle b = s.Bounds;
        Bounds = new Rectangle(b.Left + (b.Width - w) / 2, b.Top + (b.Height - h) / 2, w, h);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        timer.Interval = 2500;
        timer.Tick += delegate { Close(); };
        Click += delegate { Close(); };
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        int round = 2; // DWMWA_WINDOW_CORNER_PREFERENCE: round (Windows 11)
        Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
        timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Theme.Accent);
        var top = new Rectangle(0, 0, Width, Height - Theme.S(44));
        TextRenderer.DrawText(g, label, Theme.Huge, top, Theme.OnAccent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, name, Theme.UiSemibold, new Rectangle(0, Height - Theme.S(44), Width, Theme.S(30)), Theme.OnAccent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Dispose();
        open.Remove(this);
        base.OnFormClosed(e);
    }
}

// Saved window layouts: where each window was, so a set-up can be put back after docking or a monitor
// change. Kept in %LOCALAPPDATA%\Bosun\layouts.json, which exists only once a layout is saved.
class LayoutWindow
{
    public string App { get; set; }      // program file name, e.g. "Code.exe"
    public string Title { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    public string State { get; set; }    // "normal", "max" or "min"
}

class SavedLayout
{
    public string Name { get; set; }
    public string Saved { get; set; }
    public List<LayoutWindow> Windows { get; set; }
}

static class Layouts
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool GetWindowPlacement(IntPtr h, ref Placement p);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPlacement(IntPtr h, ref Placement p);

    [StructLayout(LayoutKind.Sequential)]
    struct Placement
    {
        public int length, flags, showCmd;
        public Native.POINT min, max;
        public Native.RECT normal;
    }

    public static string FilePath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bosun", "layouts.json"); }
    }

    public static List<SavedLayout> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<SavedLayout>();
            var list = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<List<SavedLayout>>(File.ReadAllText(FilePath));
            return list ?? new List<SavedLayout>();
        }
        catch { return new List<SavedLayout>(); }
    }

    static void Store(List<SavedLayout> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(all));
        if (File.Exists(FilePath)) File.Delete(FilePath);
        File.Move(tmp, FilePath);
    }

    // Saves every pickable window under a name (replacing a layout of the same name). Returns the count.
    public static int Save(string name, List<WinItem> windows)
    {
        var saved = new SavedLayout { Name = name, Saved = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), Windows = new List<LayoutWindow>() };
        foreach (WinItem it in windows)
        {
            var p = new Placement { length = Marshal.SizeOf(typeof(Placement)) };
            if (!GetWindowPlacement(it.Handle, ref p)) continue;
            saved.Windows.Add(new LayoutWindow
            {
                App = it.Exe, Title = it.Title,
                X = p.normal.Left, Y = p.normal.Top, W = p.normal.Right - p.normal.Left, H = p.normal.Bottom - p.normal.Top,
                State = p.showCmd == 3 ? "max" : p.showCmd == 2 ? "min" : "normal",
            });
        }
        List<SavedLayout> all = Load();
        all.RemoveAll(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
        all.Add(saved);
        Store(all);
        return saved.Windows.Count;
    }

    public static void Delete(string name)
    {
        List<SavedLayout> all = Load();
        all.RemoveAll(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
        if (all.Count == 0) { try { File.Delete(FilePath); } catch { } }
        else Store(all);
    }

    // Puts windows back: same program and title first, then the same program. Returns "restored of saved".
    public static string Restore(SavedLayout layout, List<WinItem> open, out int admin)
    {
        admin = 0;
        var used = new HashSet<IntPtr>();
        int done = 0;
        var pending = new List<LayoutWindow>(layout.Windows ?? new List<LayoutWindow>());
        var order = new List<LayoutWindow>();
        foreach (LayoutWindow w in pending) if (open.Exists(o => o.Exe == w.App && o.Title == w.Title)) order.Add(w);
        foreach (LayoutWindow w in pending) if (!order.Contains(w)) order.Add(w);
        foreach (LayoutWindow w in order)
        {
            WinItem match = open.Find(o => !used.Contains(o.Handle) && string.Equals(o.Exe, w.App, StringComparison.OrdinalIgnoreCase) && o.Title == w.Title)
                         ?? open.Find(o => !used.Contains(o.Handle) && string.Equals(o.Exe, w.App, StringComparison.OrdinalIgnoreCase));
            if (match == null || w.W <= 0 || w.H <= 0) continue;
            used.Add(match.Handle);
            var p = new Placement { length = Marshal.SizeOf(typeof(Placement)) };
            if (!GetWindowPlacement(match.Handle, ref p)) continue;
            p.normal = new Native.RECT { Left = w.X, Top = w.Y, Right = w.X + w.W, Bottom = w.Y + w.H };
            p.showCmd = w.State == "max" ? 3 : w.State == "min" ? 7 : 1;
            p.flags = 0;
            if (SetWindowPlacement(match.Handle, ref p)) done++;
            else if (Marshal.GetLastWin32Error() == 5) admin++;
        }
        return done + " of " + layout.Windows.Count;
    }
}

// A one-line text prompt in the palette (used to name a layout).
class AskText : Form
{
    readonly TextBox box = new TextBox();

    public static string Ask(IWin32Window owner, string title, string label, string initial)
    {
        using (var f = new AskText(title, label, initial)) return f.ShowDialog(owner) == DialogResult.OK ? f.box.Text.Trim() : null;
    }

    AskText(string title, string label, string initial)
    {
        Text = "Bosun";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Surface;
        Font = Theme.Ui;
        int w = Theme.S(420), pad = Theme.S(22), y = pad;
        Controls.Add(new Label { Text = title, Font = Theme.TileTitle, ForeColor = Theme.Text, AutoSize = false, Location = new Point(pad, y), Size = new Size(w - pad * 2, Theme.S(28)) });
        y += Theme.S(36);
        Controls.Add(new Label { Text = label, ForeColor = Theme.Muted, AutoSize = false, Location = new Point(pad, y), Size = new Size(w - pad * 2, Theme.S(20)) });
        y += Theme.S(24);
        box.Text = initial ?? "";
        box.BorderStyle = BorderStyle.FixedSingle;
        box.BackColor = Theme.Field;
        box.ForeColor = Theme.Text;
        box.MaxLength = 60;
        box.SetBounds(pad, y, w - pad * 2, Theme.S(26));
        Controls.Add(box);
        y += Theme.S(44);
        var ok = new FlatButton { Primary = true, Text = "Save", Height = Theme.S(36), Width = Theme.S(96), DialogResult = DialogResult.OK };
        var no = new FlatButton { Outline = true, Text = "Cancel", Height = Theme.S(36), Width = Theme.S(96), DialogResult = DialogResult.Cancel };
        ok.Location = new Point(w - pad - ok.Width, y);
        no.Location = new Point(ok.Left - Theme.S(10) - no.Width, y);
        Controls.Add(ok); Controls.Add(no);
        AcceptButton = ok;
        CancelButton = no;
        box.TextChanged += delegate { ok.Enabled = box.Text.Trim().Length > 0; };
        ok.Enabled = box.Text.Trim().Length > 0;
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

    protected override void OnShown(EventArgs e) { base.OnShown(e); box.Focus(); box.SelectAll(); }
}

// Menu colours from the palette (the stock menu stays light in dark mode).
class ThemedColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
    public override Color ImageMarginGradientBegin { get { return Theme.Surface; } }
    public override Color ImageMarginGradientMiddle { get { return Theme.Surface; } }
    public override Color ImageMarginGradientEnd { get { return Theme.Surface; } }
    public override Color MenuItemSelected { get { return Theme.HoverSoft; } }
    public override Color MenuItemSelectedGradientBegin { get { return Theme.HoverSoft; } }
    public override Color MenuItemSelectedGradientEnd { get { return Theme.HoverSoft; } }
    public override Color MenuItemBorder { get { return Theme.BorderStrong; } }
    public override Color MenuBorder { get { return Theme.BorderStrong; } }
    public override Color SeparatorDark { get { return Theme.Border; } }
    public override Color SeparatorLight { get { return Theme.Border; } }
}

class ThemedRenderer : ToolStripProfessionalRenderer
{
    public ThemedRenderer() : base(new ThemedColors()) { RoundedEdges = false; }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Muted;
        base.OnRenderItemText(e);
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Theme.Text; base.OnRenderArrow(e); }
}
