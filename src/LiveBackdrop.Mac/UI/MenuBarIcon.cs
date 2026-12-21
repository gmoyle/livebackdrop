using Avalonia.Controls;
using SkiaSharp;

namespace LiveBackdrop.Mac.UI;

/// <summary>
/// Menu bar icons, drawn as template images (black with transparency; macOS
/// recolours them for light and dark menu bars): a frame with a person in it,
/// filled while the camera is on, with a "!" while the live background is down.
/// </summary>
internal static class MenuBarIcon
{
    public enum State { Idle, Live, Warning }

    public static WindowIcon Create(State state)
    {
        const int size = 36; // 18 pt at 2×
        using var bmp = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.Transparent);
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            var frame = new SKRect(3, 7, 33, 29);
            if (state == State.Live)
            {
                ink.Style = SKPaintStyle.Fill;
                c.DrawRoundRect(frame, 5, 5, ink);
                // Cut the person out of the filled frame.
                using var clear = new SKPaint { BlendMode = SKBlendMode.Clear, IsAntialias = true };
                DrawPerson(c, clear);
            }
            else
            {
                ink.Style = SKPaintStyle.Stroke;
                ink.StrokeWidth = 2.6f;
                c.DrawRoundRect(frame, 5, 5, ink);
                ink.Style = SKPaintStyle.Fill;
                DrawPerson(c, ink);
            }
            if (state == State.Warning)
            {
                using var clear = new SKPaint { BlendMode = SKBlendMode.Clear, IsAntialias = true };
                c.DrawCircle(29, 9, 8, clear);
                using var dot = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                c.DrawRect(27.6f, 3, 2.8f, 7, dot);
                c.DrawCircle(29, 13.4f, 1.6f, dot);
            }
        }
        using var image = SKImage.FromBitmap(bmp);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return new WindowIcon(new MemoryStream(png.ToArray()));
    }

    private static void DrawPerson(SKCanvas c, SKPaint paint)
    {
        c.DrawCircle(18, 15, 4.2f, paint);
        using var body = new SKPath();
        body.MoveTo(9.5f, 29);
        body.CubicTo(10, 22.5f, 13.5f, 20.5f, 18, 20.5f);
        body.CubicTo(22.5f, 20.5f, 26, 22.5f, 26.5f, 29);
        body.Close();
        c.DrawPath(body, paint);
    }
}
