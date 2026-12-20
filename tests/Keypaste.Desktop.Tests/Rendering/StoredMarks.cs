using SkiaSharp;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The neutral marks the drawings give fictional sites' stored icons, made here as PNGs on the drawings' 24-unit grid, never a real
/// brand's logo: a teal tile with an N, a violet tile with a triangle and an orange disc with an F.
/// </summary>
internal static class StoredMarks
{
    private const int _size = 64;

    private static readonly (uint Ground, bool Disc, string Mark, bool Filled)[] _marks =
    [
        (0xFF1F8A7A, false, "M7 16.5V7.5l10 9V7.5", false),
        (0xFF6A5ACD, false, "M12 6.5 17.5 17h-11z", true),
        (0xFFD9822B, true, "M8.5 17V7.5h7M8.5 12.2h5.5", false),
    ];

    /// <summary>The mark at <paramref name="index"/>, the three in turn, as a 64 px PNG.</summary>
    internal static byte[] Png(int index)
    {
        var (ground, disc, mark, filled) = _marks[index % _marks.Length];
        using var bitmap = new SKBitmap(_size, _size);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(_size / 24f);
            using var fill = new SKPaint { IsAntialias = true, Color = new SKColor(ground) };

            if (disc)
            {
                canvas.DrawCircle(12, 12, 10, fill);
            }
            else
            {
                canvas.DrawRoundRect(2, 2, 20, 20, 5, 5, fill);
            }

            using var path = SKPath.ParseSvgPathData(mark);
            using var white = new SKPaint
            {
                IsAntialias = true,
                Color = SKColors.White,
                Style = filled ? SKPaintStyle.Fill : SKPaintStyle.Stroke,
                StrokeWidth = 2.2f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
            };
            canvas.DrawPath(path, white);
        }

        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
