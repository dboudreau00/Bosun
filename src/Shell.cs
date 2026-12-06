// The window frame: Home (one tile per deck) and the deck pages it opens.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// A feature set shown as a tile on Home. Adding a deck: write the class, add it to Decks.All.
interface IDeck
{
    string Id { get; }          // stable, used on the command line and in settings
    string Title { get; }
    string Glyph { get; }
    DeckPage CreatePage(MainForm host);
    // A short live line for the tile, or null. warm = something needs attention.
    string Status(out bool warm);
}

static class Decks
{
    public static readonly IDeck[] All = { new DisplayDeck(), new HygieneDeck(), new RiggingDeck(), new AnchorsDeck(), new HullDeck() };

    public static IDeck Find(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (IDeck d in All)
            if (string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) return d;
        return null;
    }
}

// One page of the window. The frame owns the header; a page may add controls to its right side.
abstract class DeckPage : Panel
{
    protected readonly MainForm Host;

    protected DeckPage(MainForm host)
    {
        Host = host;
        Dock = DockStyle.Fill;
    }

    public virtual Control[] HeaderControls { get { return new Control[0]; } }
    public virtual IButtonControl Accept { get { return null; } }
    public virtual void Reload() { }
    public virtual void FocusFirst() { }
    public virtual void ApplyTheme() { BackColor = Theme.Bg; Invalidate(true); }
    // Native parts (scroll bars) that need the dark theme set on their handle.
    public virtual void ApplyChrome() { }
    // Keys the page wants before the frame's own (Esc to go Home, Ctrl+1..9).
    public virtual bool HandleKey(KeyEventArgs e) { return false; }

    // What the page is changing right now, or null. While set, the frame stays on this page.
    public virtual string BusyWith { get { return null; } }
    // The page is about to be left: stop read-only work (its results will be dropped anyway).
    public virtual void Leaving() { }
    public event EventHandler BusyChanged;
    protected void Changed() { if (BusyChanged != null) BusyChanged(this, EventArgs.Empty); }

    // Hands a job's result to the UI thread, or drops it if the page has been closed meanwhile.
    // A job that outlives its page must never take Bosun down with it.
    public void Post(Action a)
    {
        try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); }
        catch (InvalidOperationException) { }   // includes ObjectDisposedException
    }
}

// A deck tile on Home: glyph, name, live status and its Ctrl+N shortcut.
class Tile : Control
{
    public readonly IDeck Deck;
    public readonly int Number;
    public event EventHandler Open;
    string status;
    bool warm, hover;

    public Tile(IDeck deck, int number)
    {
        Deck = deck;
        Number = number;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = deck.Title;
    }

    public bool Warm { get { return warm; } }

    public void ReadStatus()
    {
        try { status = Deck.Status(out warm); }
        catch { status = null; warm = false; }
        AccessibleDescription = status;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float radius = Theme.S(10);
        Theme.FillRound(g, Theme.Surface, card, radius);
        Theme.DrawRound(g, Focused ? Theme.Accent : hover ? Theme.BorderStrong : Theme.Border, card, radius, Focused ? 1.5f : 1f);

        int pad = Theme.S(18);
        int disc = Theme.S(40);
        var discRect = new Rectangle(pad, pad, disc, disc);
        Theme.FillRound(g, Theme.AccentSoft, discRect, disc / 2f);
        TextRenderer.DrawText(g, Deck.Glyph, Theme.TileIcons, discRect, Theme.Accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        string key = Number <= 9 ? "Ctrl+" + Number : "";
        Size ks = TextRenderer.MeasureText(key, Theme.Small);
        TextRenderer.DrawText(g, key, Theme.Small, new Rectangle(Width - pad - ks.Width - Theme.S(8), pad, ks.Width + Theme.S(8), ks.Height), Theme.Muted,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.Right);

        int tx = pad + disc + Theme.S(14);
        TextRenderer.DrawText(g, Deck.Title, Theme.TileTitle, new Rectangle(tx, pad, Width - tx - pad - ks.Width - Theme.S(8), disc),
            Theme.Text, flags | TextFormatFlags.VerticalCenter);

        if (!string.IsNullOrEmpty(status))
        {
            int y = pad + disc + Theme.S(14);
            if (warm)
            {
                Size ts = TextRenderer.MeasureText(g, status, Theme.SmallSemibold, Size.Empty, flags);
                int chipH = Theme.S(24);
                var chip = new Rectangle(pad, y, Math.Min(ts.Width + Theme.S(20), Width - pad * 2), chipH);
                Theme.FillRound(g, Theme.WarmSoft, chip, chipH / 2f);
                TextRenderer.DrawText(g, status, Theme.SmallSemibold, chip, Theme.WarmText,
                    flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else
                TextRenderer.DrawText(g, status, Theme.Ui, new Rectangle(pad, y, Width - pad * 2, Theme.S(24)), Theme.Muted,
                    flags | TextFormatFlags.VerticalCenter);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnMouseClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Fire(); base.OnMouseClick(e); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { Fire(); e.Handled = true; e.SuppressKeyPress = true; }
        base.OnKeyDown(e);
    }

    void Fire() { if (Open != null) Open(this, EventArgs.Empty); }
}

// Home: the deck selector.
class HomePage : DeckPage
{
    readonly List<Tile> tiles = new List<Tile>();
    readonly FlatButton logbook = new FlatButton();
    const int Columns = 2;

    public HomePage(MainForm host) : base(host)
    {
        AutoScroll = true;
        for (int i = 0; i < Decks.All.Length; i++)
        {
            var t = new Tile(Decks.All[i], i + 1);
            IDeck deck = Decks.All[i];
            t.Open += delegate { Host.Open(deck); };
            t.KeyDown += TileKeys;
            tiles.Add(t);
            Controls.Add(t);
        }
        logbook.Text = "Logbook";
        logbook.Font = Theme.Ui;
        logbook.Height = Theme.S(32);
        logbook.Width = TextRenderer.MeasureText(logbook.Text, logbook.Font).Width + Theme.S(28);
        logbook.Click += delegate { Host.Open(new LogbookDeck()); };
        Controls.Add(logbook);
        Resize += delegate { LayoutTiles(); };
    }

    void LayoutTiles()
    {
        int pad = Theme.S(20), gap = Theme.S(14);
        int w = (ClientSize.Width - pad * 2 - gap * (Columns - 1)) / Columns;
        int h = Theme.S(124);
        for (int i = 0; i < tiles.Count; i++)
        {
            int row = i / Columns, col = i % Columns;
            tiles[i].SetBounds(pad + col * (w + gap) + AutoScrollPosition.X, pad + row * (h + gap) + AutoScrollPosition.Y, Math.Max(w, Theme.S(120)), h);
        }
        int rows = (tiles.Count + Columns - 1) / Columns;
        logbook.Location = new Point(pad - Theme.S(8) + AutoScrollPosition.X, pad + rows * (h + gap) + AutoScrollPosition.Y);
    }

    public override void Reload()
    {
        foreach (Tile t in tiles) t.ReadStatus();
    }

    // The urgent job first: the Display tile when a window is off the main display, else the deck used last.
    public override void FocusFirst()
    {
        if (tiles.Count == 0) return;
        Tile pick = null;
        foreach (Tile t in tiles) if (t.Deck.Id == "display" && t.Warm) pick = t;
        if (pick == null)
        {
            IDeck last = Decks.Find(Settings.Get("LastDeck", null));
            foreach (Tile t in tiles) if (last != null && t.Deck == last) pick = t;
        }
        (pick ?? tiles[0]).Focus();
    }

    void TileKeys(object sender, KeyEventArgs e)
    {
        int i = tiles.IndexOf((Tile)sender), to = -1;
        if (e.KeyCode == Keys.Left) to = i - 1;
        if (e.KeyCode == Keys.Right) to = i + 1;
        if (e.KeyCode == Keys.Up) to = i - Columns;
        if (e.KeyCode == Keys.Down) to = i + Columns;
        if (to >= 0 && to < tiles.Count) { tiles[to].Focus(); e.Handled = true; }
    }

    public override void ApplyTheme()
    {
        base.ApplyTheme();
        foreach (Tile t in tiles) t.Invalidate();
    }
}

class MainForm : Form
{
    readonly Panel header = new Panel();
    readonly Panel content = new Panel();
    readonly FlatButton backButton = new FlatButton();
    readonly FlatButton themeButton = new FlatButton();
    readonly ToolTip tips = Theme.Tip();
    readonly Label notice = new Label();
    readonly Timer noticeTimer = new Timer { Interval = 5000 };
    bool closeWhenIdle;
    IDeck deck;          // null on Home
    DeckPage page;

    public MainForm(string startDeck)
    {
        Text = "Bosun";
        AutoScaleMode = AutoScaleMode.None;
        Font = Theme.Ui;
        ClientSize = new Size(Theme.S(760), Theme.S(600));
        MinimumSize = new Size(Theme.S(560), Theme.S(420));
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        header.Dock = DockStyle.Top;
        header.Height = Theme.S(68);
        header.Paint += PaintHeader;
        header.Resize += delegate { LayoutHeader(); };
        backButton.Glyph = Theme.GlyphBack;
        backButton.Size = new Size(Theme.S(36), Theme.S(36));
        backButton.AccessibleName = "Back to Home";
        backButton.Click += delegate { GoHome(); };
        tips.SetToolTip(backButton, "Home (Esc)");
        themeButton.Size = new Size(Theme.S(36), Theme.S(36));
        themeButton.Click += delegate { CycleTheme(); };
        notice.AutoSize = false;
        notice.AutoEllipsis = true;
        notice.Font = Theme.Small;
        notice.TextAlign = ContentAlignment.MiddleRight;
        notice.Visible = false;
        noticeTimer.Tick += delegate { noticeTimer.Stop(); notice.Visible = false; };
        header.Controls.Add(backButton);
        header.Controls.Add(themeButton);
        header.Controls.Add(notice);

        content.Dock = DockStyle.Fill;
        Controls.Add(content);
        Controls.Add(header);

        KeyDown += FormKeys;
        Activated += delegate { if (page != null) page.Reload(); };

        IDeck start = Decks.Find(startDeck);
        if (start == null && string.Equals(startDeck, "logbook", StringComparison.OrdinalIgnoreCase)) start = new LogbookDeck();
        if (start != null) Open(start); else GoHome();
        ApplyTheme();
    }

    public DeckPage Page { get { return page; } }
    public ToolTip Tips { get { return tips; } }

    public void GoHome()
    {
        if (!CanLeave()) return;
        Show(null, new HomePage(this));
    }

    public void Open(IDeck d)
    {
        if (!CanLeave()) return;
        if (Decks.Find(d.Id) != null) Settings.Set("LastDeck", d.Id);
        Show(d, d.CreatePage(this));
    }

    void Show(IDeck d, DeckPage p)
    {
        SuspendLayout();
        if (page != null)
        {
            foreach (Control c in page.HeaderControls) header.Controls.Remove(c);
            content.Controls.Remove(page);
            page.Dispose();
        }
        deck = d;
        page = p;
        page.BusyChanged += delegate { UpdateBack(); };
        foreach (Control c in page.HeaderControls) header.Controls.Add(c);
        content.Controls.Add(page);
        AcceptButton = page.Accept;
        backButton.Visible = d != null;
        Text = d != null ? "Bosun - " + d.Title : "Bosun";
        page.ApplyTheme();
        LayoutHeader();
        ResumeLayout(true);
        header.Invalidate();
        page.Reload();
        if (IsHandleCreated) { page.ApplyChrome(); page.FocusFirst(); }
        UpdateBack();
    }

    // While the page is changing something (a clean, a switch, a restore point...), Bosun stays on it.
    bool CanLeave()
    {
        if (page == null) return true;
        string why = page.BusyWith;
        if (why != null) { Notice(why + " Back works again when it finishes."); return false; }
        page.Leaving();
        return true;
    }

    void Notice(string text)
    {
        notice.Text = text;
        notice.ForeColor = Theme.WarmText;
        notice.BackColor = Theme.Surface;
        notice.Visible = true;
        LayoutHeader();
        notice.BringToFront();
        noticeTimer.Stop();
        noticeTimer.Start();
    }

    void UpdateBack()
    {
        bool busy = page != null && page.BusyWith != null;
        backButton.Enabled = !busy;
        tips.SetToolTip(backButton, busy ? "Available when the current job finishes" : "Home (Esc)");
        if (!busy && closeWhenIdle) BeginInvoke((Action)Close);
    }

    // Closing during a clean asks first; "Stop and close" lets the job stop at a safe point, then closes.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        string why = page != null ? page.BusyWith : null;
        if (why != null && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (closeWhenIdle) return;
            if (ConfirmDialog.Ask(this, "Close Bosun?", new[]
                {
                    why,
                    "Stop and close stops it at the next safe point, then closes. Anything already cleaned stays cleaned, and a free-space wipe removes its own files first.",
                }, "Stop and close"))
            {
                closeWhenIdle = true;
                page.Leaving();
                Notice("Stopping, then closing...");
            }
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyChrome();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Always open on the main display, never on a screen that might be off.
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        int w = Math.Min(Width, wa.Width), h = Math.Min(Height, wa.Height);
        SetBounds(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h);
        page.ApplyChrome();
        page.FocusFirst();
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

    // Recolours the frame and the page; custom-drawn parts read Theme when they repaint.
    void ApplyTheme()
    {
        Theme.Apply(Theme.WantDark());
        BackColor = Theme.Bg;
        header.BackColor = Theme.Surface;
        content.BackColor = Theme.Bg;

        string mode = Theme.Mode == "system" ? "System" : Theme.Mode == "light" ? "Light" : "Dark";
        string next = Theme.Mode == "system" ? "Light" : Theme.Mode == "light" ? "Dark" : "System";
        themeButton.Glyph = Theme.Mode == "system" ? Theme.GlyphSystem : Theme.Mode == "light" ? Theme.GlyphSun : Theme.GlyphMoon;
        themeButton.AccessibleName = "Theme: " + mode;
        tips.SetToolTip(themeButton, "Theme: " + mode + " (click for " + next + ")");

        if (page != null) page.ApplyTheme();
        ApplyChrome();
        Invalidate(true);
    }

    // Title bar colours; the page themes its own scroll bars.
    void ApplyChrome()
    {
        if (!IsHandleCreated) return;
        int dark = Theme.Dark ? 1 : 0;
        if (Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4) != 0)
            Native.DwmSetWindowAttribute(Handle, 19, ref dark, 4); // pre-20H1 attribute number
        int caption = Theme.ColorRef(Theme.Surface), text = Theme.ColorRef(Theme.Text);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_CAPTION_COLOR, ref caption, 4);
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TEXT_COLOR, ref text, 4);
        if (page != null) page.ApplyChrome();
    }

    void PaintHeader(object sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int mark = Theme.S(34);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        if (deck == null)
        {
            Logo.Draw(g, new RectangleF(Theme.S(20), (header.Height - mark) / 2f, mark, mark));
            TextRenderer.DrawText(g, "Bosun", Theme.Wordmark, new Rectangle(Theme.S(20) + mark + Theme.S(12), 0, Theme.S(200), header.Height), Theme.Brand, flags);
        }
        else
        {
            int x = backButton.Right + Theme.S(8);
            TextRenderer.DrawText(g, deck.Title, Theme.Wordmark, new Rectangle(x, 0, Theme.S(240), header.Height), Theme.Brand, flags);
        }
        using (var p = new Pen(Theme.Border)) g.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
    }

    void LayoutHeader()
    {
        int mid = header.Height / 2;
        backButton.Location = new Point(Theme.S(14), mid - backButton.Height / 2);
        notice.SetBounds(Theme.S(200), mid - Theme.S(12), Math.Max(10, header.Width - Theme.S(270)), Theme.S(24));
        int right = header.Width - Theme.S(20);
        themeButton.Location = new Point(right - themeButton.Width, mid - themeButton.Height / 2);
        right = themeButton.Left - Theme.S(4);
        if (page == null) return;
        Control[] extra = page.HeaderControls;
        for (int i = extra.Length - 1; i >= 0; i--)
        {
            extra[i].Location = new Point(right - extra[i].Width, mid - extra[i].Height / 2);
            right = extra[i].Left - Theme.S(i > 0 && extra[i - 1] is SearchBox ? 8 : 4);
        }
    }

    void FormKeys(object sender, KeyEventArgs e)
    {
        if (page != null && page.HandleKey(e)) { e.Handled = true; return; }
        if (e.Control && !e.Alt && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D9)
        {
            int i = e.KeyCode - Keys.D1;
            if (i < Decks.All.Length) { Open(Decks.All[i]); e.Handled = true; e.SuppressKeyPress = true; }
            return;
        }
        if (e.KeyCode == Keys.F5 && page != null) { page.Reload(); e.Handled = true; return; }
        if ((e.KeyCode == Keys.Escape || (e.Alt && e.KeyCode == Keys.Left)) && deck != null)
        {
            GoHome(); e.Handled = true; e.SuppressKeyPress = true;
        }
    }
}
