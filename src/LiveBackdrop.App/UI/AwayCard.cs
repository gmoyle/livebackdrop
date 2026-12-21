using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.App.UI;

/// <summary>Draws the "Be right back" card: a dark rounded panel in the lower third, transparent elsewhere.</summary>
public static class AwayCard
{
    public static Frame Render(int width, int height, string? message)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            float unit = height / 720f;
            using var title = new Font("Segoe UI Semibold", 44 * unit, GraphicsUnit.Pixel);
            using var sub = new Font("Segoe UI", 24 * unit, GraphicsUnit.Pixel);
            const string heading = "Be right back";
            var line = string.IsNullOrWhiteSpace(message) ? null : message.Trim();

            var hs = g.MeasureString(heading, title);
            var ms = line is null ? SizeF.Empty : g.MeasureString(line, sub, (int)(width * 0.8f));
            float pad = 28 * unit, gap = line is null ? 0 : 6 * unit;
            float w = Math.Min(width * 0.9f, Math.Max(hs.Width, ms.Width) + pad * 2);
            float h = hs.Height + gap + ms.Height + pad * 1.4f;
            float x = (width - w) / 2, y = height * 0.7f - h / 2;

            using (var path = Rounded(new RectangleF(x, y, w, h), 18 * unit))
            using (var fill = new SolidBrush(Color.FromArgb(170, 16, 18, 22)))
                g.FillPath(fill, path);

            var center = new StringFormat { Alignment = StringAlignment.Center };
            float ty = y + pad * 0.7f;
            g.DrawString(heading, title, Brushes.White, new RectangleF(x, ty, w, hs.Height), center);
            if (line is not null)
                using (var soft = new SolidBrush(Color.FromArgb(225, 230, 232, 236)))
                    g.DrawString(line, sub, soft, new RectangleF(x + pad, ty + hs.Height + gap, w - pad * 2, ms.Height + 2), center);
        }

        var frame = new Frame(width, height);
        var data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int row = 0; row < height; row++)
                Marshal.Copy(data.Scan0 + row * data.Stride, frame.Data, row * frame.Stride, width * 4);
        }
        finally { bmp.UnlockBits(data); }
        return frame;
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
