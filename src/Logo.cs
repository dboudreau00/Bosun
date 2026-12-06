// The Bosun mark: a facade of window panes with a bosun chair hanging in front on two ropes.
// Shared by the app (header) and MakeIcon (the .ico baked into Bosun.exe).

using System.Drawing;
using System.Drawing.Drawing2D;

static class Logo
{
    public static readonly Color Navy = Color.FromArgb(0x1F, 0x3B, 0x5C);
    public static readonly Color Pane = Color.FromArgb(0x4C, 0x79, 0xA8);
    public static readonly Color Rope = Color.FromArgb(0xF5, 0x9E, 0x3B);

    // Draws the mark into r (square). Design units are 0..100.
    public static void Draw(Graphics g, RectangleF r)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float u = r.Width / 100f;
        bool small = r.Width < 28;

        using (var b = new SolidBrush(Navy))
        using (var p = Rounded(U(r, u, 0, 0, 100, 100), 22 * u))
            g.FillPath(b, p);

        // Four window panes.
        float gap = small ? 9 : 6;
        float pw = (64 - gap) / 2, ph = (50 - gap) / 2;
        using (var b = new SolidBrush(Pane))
            for (int row = 0; row < 2; row++)
                for (int col = 0; col < 2; col++)
                    using (var p = Rounded(U(r, u, 18 + col * (pw + gap), 16 + row * (ph + gap), pw, ph), (small ? 1 : 3) * u))
                        g.FillPath(b, p);

        // Two ropes from the roof down to the seat.
        float rw = small ? 9 : 5;
        using (var b = new SolidBrush(Rope))
        {
            g.FillRectangle(b, U(r, u, 33 - rw / 2, 0, rw, 78));
            g.FillRectangle(b, U(r, u, 67 - rw / 2, 0, rw, 78));
            using (var p = Rounded(U(r, u, 22, 73, 56, small ? 15 : 11), 3 * u))
                g.FillPath(b, p);
        }
    }

    static RectangleF U(RectangleF r, float u, float x, float y, float w, float h)
    {
        return new RectangleF(r.X + x * u, r.Y + y * u, w * u, h * u);
    }

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = System.Math.Min(radius * 2, System.Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
