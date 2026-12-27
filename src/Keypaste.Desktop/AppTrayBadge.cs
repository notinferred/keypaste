using System.Buffers.Binary;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop;

/// <summary>The tray's mark with a number in its corner, in the mark's one ink, since a menu bar inks its icon itself and keeps no colour.</summary>
internal static class AppTrayBadge
{
    /// <summary>The most a badge says; past it the number is said as more, as two digits don't read at an icon's size.</summary>
    internal const int Most = 9;

    // The bundled tray images' sizes, which Windows picks from by the screen's scale; the others scale the largest.
    private static readonly int[] _sizes = [16, 20, 24, 32, 40, 48, 64];

    /// <summary>What the badge says of a count: "2", or "9+" past nine.</summary>
    internal static string Text(int count) => count > Most ? string.Create(CultureInfo.CurrentCulture, $"{Most}+") : count.ToString(CultureInfo.CurrentCulture);

    /// <summary>The image as the system's tray takes it: an ICO of each size on Windows, one PNG elsewhere.</summary>
    /// <param name="darkInk">Whether the ink is dark.</param>
    /// <param name="count">How many wait.</param>
    internal static Stream Image(bool darkInk, int count) =>
        OperatingSystem.IsWindows() ? Ico([.. _sizes.Select(size => (size, Png(darkInk, count, size)))]) : new MemoryStream(Png(darkInk, count, _sizes[^1]));

    /// <summary>The image at one size: the mark as the bundled image shows it, its corner cut away for a disc with the number cut out of it.</summary>
    internal static byte[] Png(bool darkInk, int count, int size)
    {
        var box = Token.Of<Rect>("KpTrayMarkBox");
        var scale = size / box.Width;

        // The bundled images' own inks: the mark's light one, and the window's colour as the dark one.
        var ink = Token.Of<ISolidColorBrush>(darkInk ? "KpWindow" : "KpMarkInk");
        var mark = Token.Of<Geometry>("KpIrisInkGeometry").Clone();
        mark.Transform = new MatrixTransform(Matrix.CreateTranslation(-box.X, -box.Y) * Matrix.CreateScale(scale, scale));

        var radius = Math.Round(2 * Token.Of<double>("KpTrayDiscRadius") * scale) / 2;
        var middle = new Point(size - radius, size - radius);
        var number = Number(Text(count), middle, scale, ink);

        using var bitmap = new RenderTargetBitmap(new PixelSize(size, size));

        using (var context = bitmap.CreateDrawingContext())
        {
            // Cut out, not drawn over, so the menu bar or taskbar shows through between them and in the number.
            context.DrawGeometry(ink, null, new CombinedGeometry(GeometryCombineMode.Exclude, mark, Disc(middle, radius + (Token.Of<double>("KpTrayDiscGap") * scale))));
            context.DrawGeometry(ink, null, new CombinedGeometry(GeometryCombineMode.Exclude, Disc(middle, radius), number));
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    /// <summary>The number's outline, its height, width and place each rounded to whole pixels, without which a 3 and an 8 blur into each other at 16.</summary>
    private static Geometry Number(string text, Point middle, double scale, ISolidColorBrush ink)
    {
        var outline = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(Token.Of<FontFamily>("KpSans"), weight: FontWeight.SemiBold),
            Token.Of<double>(text.Length > 1 ? "KpTrayMoreText" : "KpTrayDigitText") * scale,
            ink).BuildGeometry(default)!;
        var drawn = outline.Bounds;
        var height = Math.Round(drawn.Height);
        var width = Math.Round(drawn.Width * height / drawn.Height);
        outline.Transform = new MatrixTransform(
            Matrix.CreateTranslation(-drawn.X, -drawn.Y)
            * Matrix.CreateScale(width / drawn.Width, height / drawn.Height)
            * Matrix.CreateTranslation(Math.Round(middle.X - (width / 2)), Math.Round(middle.Y - (height / 2))));
        return outline;
    }

    private static EllipseGeometry Disc(Point middle, double radius) => new() { Center = middle, RadiusX = radius, RadiusY = radius };

    /// <summary>An ICO whose images are PNGs, which Windows reads since Vista: a header, an entry for each, then the images.</summary>
    internal static MemoryStream Ico(IReadOnlyList<(int Size, byte[] Png)> images)
    {
        const int header = 6;
        const int entry = 16;
        var directory = new byte[header + (entry * images.Count)];
        BinaryPrimitives.WriteUInt16LittleEndian(directory.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(directory.AsSpan(4), (ushort)images.Count);
        var at = directory.Length;

        foreach (var (index, (size, png)) in images.Index())
        {
            var each = directory.AsSpan(header + (index * entry), entry);
            each[0] = (byte)size;
            each[1] = (byte)size;
            BinaryPrimitives.WriteUInt16LittleEndian(each[4..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(each[6..], 32);
            BinaryPrimitives.WriteInt32LittleEndian(each[8..], png.Length);
            BinaryPrimitives.WriteInt32LittleEndian(each[12..], at);
            at += png.Length;
        }

        var ico = new MemoryStream(at);
        ico.Write(directory);

        foreach (var (_, png) in images)
        {
            ico.Write(png);
        }

        ico.Position = 0;
        return ico;
    }
}
