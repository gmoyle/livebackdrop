using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LiveBackdrop.App.UI;

/// <summary>Draws the tray icons at runtime (no binary assets to maintain).</summary>
public static class AppIcons
{
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

    public static Icon Idle { get; } = Draw(Color.FromArgb(90, 100, 120), live: false);
    public static Icon Live { get; } = Draw(Color.FromArgb(0, 140, 255), live: true);
    public static Icon Warning { get; } = Draw(Color.FromArgb(230, 150, 0), live: true);

    private static GraphicsPath RoundedRect(Rectangle r, int d)
    {
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static Icon Draw(Color accent, bool live)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            // Backdrop "landscape" frame
            using var frame = new SolidBrush(accent);
            using (var path = RoundedRect(new Rectangle(1, 5, 30, 22), 6)) g.FillPath(frame, path);
            using var hill = new SolidBrush(Color.FromArgb(160, 255, 255, 255));
            g.FillPolygon(hill, new[] { new Point(3, 25), new Point(12, 14), new Point(19, 21), new Point(23, 17), new Point(29, 25) });
            // Person silhouette in front
            using var person = new SolidBrush(Color.FromArgb(30, 30, 40));
            g.FillEllipse(person, 11, 9, 10, 10);
            g.FillPie(person, 6, 18, 20, 18, 180, 180);
            if (live)
            {
                using var dot = new SolidBrush(Color.FromArgb(230, 40, 40));
                g.FillEllipse(dot, 22, 1, 9, 9);
            }
        }
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }
}
