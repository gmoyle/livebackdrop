using LiveBackdrop.Core.Imaging;
using SkiaSharp;

namespace LiveBackdrop.Mac.Platform;

/// <summary>Draws the "Be right back" card (as the Windows app does): a dark rounded panel in the lower third, transparent elsewhere.</summary>
public static class AwayCardRenderer
{
    public static unsafe Frame Render(int width, int height, string? message)
    {
        var frame = new Frame(width, height);
        fixed (byte* p = frame.Data)
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            using var surface = SKSurface.Create(info, (IntPtr)p, frame.Stride) ?? throw new InvalidOperationException("Couldn't draw the card.");
            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);

            float unit = height / 720f;
            using var title = new SKPaint
            {
                IsAntialias = true, Color = SKColors.White, TextSize = 44 * unit, TextAlign = SKTextAlign.Center,
                Typeface = SKTypeface.FromFamilyName("Helvetica Neue", SKFontStyle.Bold),
            };
            using var sub = new SKPaint
            {
                IsAntialias = true, Color = new SKColor(230, 232, 236, 225), TextSize = 24 * unit, TextAlign = SKTextAlign.Center,
                Typeface = SKTypeface.FromFamilyName("Helvetica Neue"),
            };
            const string heading = "Be right back";
            var lines = string.IsNullOrWhiteSpace(message) ? new List<string>() : Wrap(message.Trim(), sub, width * 0.8f);

            float pad = 28 * unit, gap = lines.Count == 0 ? 0 : 6 * unit;
            float titleH = title.TextSize * 1.25f, lineH = sub.TextSize * 1.3f;
            float textW = Math.Max(title.MeasureText(heading), lines.Count == 0 ? 0 : lines.Max(l => sub.MeasureText(l)));
            float w = Math.Min(width * 0.9f, textW + pad * 2);
            float h = titleH + gap + lines.Count * lineH + pad * 1.4f;
            float x = (width - w) / 2, y = height * 0.7f - h / 2;

            using (var fill = new SKPaint { IsAntialias = true, Color = new SKColor(16, 18, 22, 170) })
                c.DrawRoundRect(new SKRect(x, y, x + w, y + h), 18 * unit, 18 * unit, fill);
            float ty = y + pad * 0.7f;
            c.DrawText(heading, width / 2f, ty + title.TextSize, title);
            for (int i = 0; i < lines.Count; i++)
                c.DrawText(lines[i], width / 2f, ty + titleH + gap + i * lineH + sub.TextSize, sub);
            c.Flush();
        }
        return frame;
    }

    private static List<string> Wrap(string text, SKPaint paint, float maxWidth)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = line.Length == 0 ? word : line + " " + word;
            if (paint.MeasureText(next) <= maxWidth || line.Length == 0) line = next;
            else { lines.Add(line); line = word; }
        }
        if (line.Length > 0) lines.Add(line);
        return lines.Take(3).ToList();
    }
}
