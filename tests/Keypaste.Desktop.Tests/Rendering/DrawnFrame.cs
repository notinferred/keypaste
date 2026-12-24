using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>How a control draws text: what a reference rendering has to match.</summary>
/// <param name="Typeface">The face.</param>
/// <param name="Size">The size.</param>
/// <param name="LetterSpacing">The tracking.</param>
/// <param name="Shades">How strongly a shown value's letters, digits and symbols stand off their ground, where they take colours of their own; null for one ink.</param>
/// <param name="MaskSpacing">The tracking of a mask's dots, which a value's letters don't take.</param>
/// <param name="MaskTypeface">The face of a mask's dots, where a shown value takes another; null for the same.</param>
/// <param name="MaskSize">The size of a mask's dots, where a shown value takes another; null for the same.</param>
internal readonly record struct TextStyle(Typeface Typeface, double Size, double LetterSpacing = 0, RunShades? Shades = null, double MaskSpacing = 0, Typeface? MaskTypeface = null, double? MaskSize = null)
{
    /// <summary>The style <see cref="RevealedValue"/> draws its value and its dots in, with how far each of its value's runs stands off the ground under it.</summary>
    internal static TextStyle Of(RevealedValue cell) => new(new Typeface(cell.ShownFontFamily ?? cell.FontFamily), cell.ShownFontSize ?? cell.FontSize, Shades: RunShades.Of(cell), MaskSpacing: cell.MaskSpacing, MaskTypeface: new Typeface(cell.FontFamily), MaskSize: cell.FontSize);

    /// <summary>The style <see cref="SecretEditor"/> draws what is typed in: its value with how far each of its runs stands off the ground under it, or its dots the mask's spacing apart.</summary>
    internal static TextStyle Of(SecretEditor editor) => new(new Typeface(editor.FontFamily), editor.FontSize, Shades: RunShades.Of(editor), MaskSpacing: editor.MaskSpacing);

    internal static TextStyle Of(TextBlock block) =>
        new(new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch), block.FontSize, block.LetterSpacing);
}

/// <summary>
/// A shown value's letters, digits and symbols as grey levels on white, each as far from white as its colour is from the ground it is drawn on,
/// so a reference drawn in them has the frame's picture: correlation ignores one scale and offset, not a run that is fainter than the rest.
/// </summary>
internal sealed record RunShades(IBrush Letters, IBrush Digits, IBrush Symbols)
{
    /// <summary>The shades <paramref name="cell"/> draws a shown value in, or null where its digits and symbols take the letters' colour.</summary>
    internal static RunShades? Of(RevealedValue cell) => Of(cell.Foreground, cell.DigitBrush, cell.SymbolBrush, Ground(cell, cell.RevealBackground));

    /// <summary>The shades <paramref name="editor"/> draws the value being edited in, or null where its digits and symbols take the letters' colour.</summary>
    internal static RunShades? Of(SecretEditor editor) => Of(editor.Foreground, editor.DigitBrush, editor.SymbolBrush, Ground(editor, face: null));

    private static RunShades? Of(IBrush? foreground, IBrush? digits, IBrush? symbols, Color? under)
    {
        if (foreground is not ISolidColorBrush letters || (digits is null && symbols is null) || under is not { } ground)
        {
            return null;
        }

        var contrasts = new[] { letters, digits as ISolidColorBrush ?? letters, symbols as ISolidColorBrush ?? letters }
            .Select(brush => Math.Abs(Level(brush.Color) - Level(ground)))
            .ToArray();
        var strongest = contrasts.Max();

        if (strongest <= 0)
        {
            return null;
        }

        IBrush Shade(double contrast)
        {
            var level = (byte)Math.Round(255 * (1 - (contrast / strongest)));
            return new ImmutableSolidColorBrush(Color.FromRgb(level, level, level));
        }

        return new RunShades(Shade(contrasts[0]), Shade(contrasts[1]), Shade(contrasts[2]));
    }

    /// <summary>What the frame measures a colour as: the mean of its channels, as <see cref="DrawnFrame"/> reads a pixel.</summary>
    private static double Level(Color color) => (color.R + color.G + color.B) / (3 * 255d);

    /// <summary>The colour a value is drawn on: the control's own face while it has an opaque one, else the nearest opaque ground under it.</summary>
    private static Color? Ground(Visual drawing, IBrush? face)
    {
        if (face is ISolidColorBrush { Color.A: 255 } own)
        {
            return own.Color;
        }

        foreach (var visual in drawing.GetVisualAncestors())
        {
            var background = visual switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                Avalonia.Controls.Presenters.ContentPresenter presenter => presenter.Background,
                Avalonia.Controls.Primitives.TemplatedControl control => control.Background,
                _ => null,
            };

            if (background is ISolidColorBrush { Color.A: 255, Opacity: 1 } solid)
            {
                return solid.Color;
            }
        }

        return null;
    }
}

/// <summary>
/// One frame Skia drew for a window, and the question of whether some text is in it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read from pixels, not from the control.</b> <see cref="RevealedValue.Rendered"/> says what the
/// control meant to draw; this says what the frame holds. A text is found by drawing it alone in the
/// drawing control's own typeface and size, then searching the frame for that picture by normalized
/// cross-correlation, which ignores the colours of the theme and of either polarity.
/// </para>
/// <para>
/// The reference is cropped to its ink, so what is matched is the glyphs and their spacing. A
/// score of 1 is the same picture; <see cref="Threshold"/> was set from measured scores: a drawn
/// value scores near 1, and dots, or another value of the same length sharing no
/// character with it, drawn in the same cell, score far below it.
/// </para>
/// </remarks>
internal sealed class DrawnFrame
{
    internal const double Threshold = 0.9;

    private const int _sampleCount = 96;
    private const double _coarseThreshold = 0.6;

    private readonly float[] _luminance;

    private DrawnFrame(float[] luminance, int width, int height, double scaling)
    {
        _luminance = luminance;
        Width = width;
        Height = height;
        Scaling = scaling;
    }

    internal int Width { get; }

    internal int Height { get; }

    internal double Scaling { get; }

    /// <summary>The whole frame.</summary>
    internal PixelRect Everywhere => new(0, 0, Width, Height);

    /// <summary>Renders <paramref name="window"/> now and keeps a copy of what was drawn.</summary>
    /// <remarks>
    /// Fails rather than returning an empty frame: a session drawing with the headless stub
    /// produces none, and every claim below would then be vacuously true.
    /// </remarks>
    internal static DrawnFrame Capture(TopLevel window)
    {
        using var bitmap = Render(window);
        var (luminance, width, height) = ReadLuminance(bitmap);
        var first = luminance[0];
        Assert.True(luminance.Any(value => Different(value, first)), "the captured frame is one flat colour");
        return new DrawnFrame(luminance, width, height, window.RenderScaling);
    }

    /// <summary>Checks the same frame when the caller needs no pixels for later comparisons.</summary>
    internal static void AssertDrawn(TopLevel window)
    {
        using var bitmap = Render(window);
        Assert.True(HasContrast(bitmap), "the captured frame is one flat colour");
    }

    private static WriteableBitmap Render(TopLevel window)
    {
        var bitmap = window.CaptureRenderedFrame();
        Assert.True(bitmap is not null, "the session drew no frame; it must render with Skia");
        return bitmap;
    }

    internal static bool HasContrast(Bitmap bitmap) => FramePixels.Read(bitmap, pixels =>
    {
        var first = 0f;
        var height = bitmap.PixelSize.Height;
        for (var y = 0; y < height; y++)
        {
            var row = pixels.Row(y);
            if (y == 0)
            {
                first = Luminance(row, 0);
            }

            for (var at = 0; at < row.Length; at += 4)
            {
                if (Different(Luminance(row, at), first))
                {
                    return true;
                }
            }
        }

        return false;
    });

    private static bool Different(float value, float first) => Math.Abs(value - first) > 0.05f;

    /// <summary>The pixels <paramref name="control"/> occupies in this frame, with a small margin.</summary>
    /// <remarks>Asserts the control is on screen, since a check of an off-screen control proves nothing.</remarks>
    internal PixelRect Of(Visual control, TopLevel window)
    {
        Assert.True(control.IsEffectivelyVisible, $"{control.GetType().Name} is not visible");

        var origin = control.TranslatePoint(default, window)
            ?? throw new InvalidOperationException($"{control.GetType().Name} is not in the window");
        var bounds = new Rect(origin, control.Bounds.Size);
        var pixels = PixelRect.FromRect(bounds, Scaling);

        Assert.True(
            pixels.Width > 0 && pixels.Height > 0 && Everywhere.Contains(pixels),
            $"{control.GetType().Name} at {pixels} is not inside the {Width}x{Height} frame");

        return new PixelRect(pixels.X - 4, pixels.Y - 4, pixels.Width + 8, pixels.Height + 8).Intersect(Everywhere);
    }

    /// <summary>How light the pixel under a point of the window is, from 0 to 1.</summary>
    internal float LightAt(Point point) => _luminance[((int)(point.Y * Scaling) * Width) + (int)(point.X * Scaling)];

    /// <summary>Which pixels of <paramref name="within"/> are more than halfway from its top-left corner's ground to its strongest ink: what is drawn there as a silhouette, whatever its colour or contrast.</summary>
    internal bool[] Shape(PixelRect within)
    {
        var ground = _luminance[(within.Y * Width) + within.X];
        var ink = new float[within.Width * within.Height];

        for (var y = 0; y < within.Height; y++)
        {
            for (var x = 0; x < within.Width; x++)
            {
                ink[(y * within.Width) + x] = Math.Abs(_luminance[((within.Y + y) * Width) + within.X + x] - ground);
            }
        }

        var halfway = ink.Max() / 2;
        return [.. ink.Select(value => value > halfway)];
    }

    /// <summary>Whether <paramref name="text"/>, drawn in <paramref name="style"/>, is in <paramref name="within"/>.</summary>
    internal bool Shows(string text, TextStyle style, PixelRect within) => Score(text, style, within) >= Threshold;

    /// <summary>The best match for <paramref name="text"/> anywhere in <paramref name="within"/>, from -1 to 1.</summary>
    internal double Score(string text, TextStyle style, PixelRect within)
    {
        var reference = Reference.Of(text, style, Scaling);

        if (reference.Width > within.Width || reference.Height > within.Height)
        {
            return 0;
        }

        // The coarse pass on a sample of pixels rules out most offsets; only a candidate gets the
        // full correlation. With no candidate the best coarse score is reported, which is below
        // the cut and so below the threshold.
        var best = 0d;
        var bestCoarse = 0d;

        for (var y = within.Y; y + reference.Height <= within.Bottom; y++)
        {
            for (var x = within.X; x + reference.Width <= within.Right; x++)
            {
                var coarse = Correlate(reference, x, y, reference.Samples);
                bestCoarse = Math.Max(bestCoarse, coarse);

                if (coarse >= _coarseThreshold)
                {
                    best = Math.Max(best, Correlate(reference, x, y, reference.All));
                }
            }
        }

        return bestCoarse < _coarseThreshold ? bestCoarse : best;
    }

    /// <summary>Absolute normalized cross-correlation of the reference against the frame at one offset.</summary>
    private double Correlate(Reference reference, int left, int top, int[] indices)
    {
        double sumF = 0, sumFF = 0, sumRF = 0, sumR = 0, sumRR = 0;

        foreach (var i in indices)
        {
            var r = reference.Luminance[i];
            var f = _luminance[((top + (i / reference.Width)) * Width) + left + (i % reference.Width)];

            sumR += r;
            sumRR += r * r;
            sumF += f;
            sumFF += f * f;
            sumRF += r * f;
        }

        var n = indices.Length;
        var covariance = sumRF - (sumR * sumF / n);
        var varianceR = sumRR - (sumR * sumR / n);
        var varianceF = sumFF - (sumF * sumF / n);

        if (varianceR <= 1e-9 || varianceF <= 1e-9)
        {
            return 0;
        }

        return Math.Abs(covariance / Math.Sqrt(varianceR * varianceF));
    }

    private static (float[] Luminance, int Width, int Height) ReadLuminance(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        return FramePixels.Read(bitmap, pixels =>
        {
            var luminance = new float[size.Width * size.Height];

            for (var y = 0; y < size.Height; y++)
            {
                var row = pixels.Row(y);
                for (var x = 0; x < size.Width; x++)
                {
                    luminance[(y * size.Width) + x] = Luminance(row, x * 4);
                }
            }

            return (luminance, size.Width, size.Height);
        });
    }

    // Composited over white, so a transparent pixel reads as background rather than ink.
    private static float Luminance(ReadOnlySpan<byte> row, int at)
    {
        var alpha = row[at + 3] / 255f;
        var average = (row[at] + row[at + 1] + row[at + 2]) / (3 * 255f);
        return average + (1 - alpha);
    }

    /// <summary>A text drawn alone, black on white, cropped to its ink.</summary>
    private sealed class Reference
    {
        private Reference(float[] luminance, int width, int height)
        {
            Luminance = luminance;
            Width = width;
            Height = height;
            All = Enumerable.Range(0, luminance.Length).ToArray();

            // The coarse pass looks at an even spread of the ink and of the background around it.
            var ink = All.Where(i => luminance[i] < 0.5f).ToArray();
            var paper = All.Where(i => luminance[i] >= 0.5f).ToArray();
            Samples = Spread(ink, _sampleCount / 2).Concat(Spread(paper, _sampleCount / 2)).ToArray();
        }

        internal float[] Luminance { get; }

        internal int Width { get; }

        internal int Height { get; }

        internal int[] All { get; }

        internal int[] Samples { get; }

        internal static Reference Of(string text, TextStyle style, double scaling)
        {
            // FormattedText has no letter spacing, so a tracked heading, and a mask's tracked dots, are laid out as a TextBlock lays them out.
            var (spacing, typeface, fontSize) = text.Length > 0 && text.All(character => character == '•')
                ? (style.MaskSpacing, style.MaskTypeface ?? style.Typeface, style.MaskSize ?? style.Size)
                : (style.LetterSpacing, style.Typeface, style.Size);
            using var tracked = spacing == 0 ? null : new TextLayout(text, typeface, fontSize, Brushes.Black, letterSpacing: spacing);
            var layout = new FormattedText(
                text,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize,
                style.Shades?.Letters ?? Brushes.Black);

            // A shown value's runs are coloured as the cell colours them; its dots never are.
            if (style.Shades is { } shades && text.Any(character => character != '•'))
            {
                RevealedValue.Colour(layout, text, shades.Digits, shades.Symbols);
            }

            var size = new PixelSize(
                (int)Math.Ceiling((tracked?.WidthIncludingTrailingWhitespace ?? layout.WidthIncludingTrailingWhitespace) * scaling) + 2,
                (int)Math.Ceiling((tracked?.Height ?? layout.Height) * scaling) + 2);

            using var target = new RenderTargetBitmap(size, new Vector(96 * scaling, 96 * scaling));
            using (var context = target.CreateDrawingContext())
            {
                context.FillRectangle(Brushes.White, new Rect(0, 0, size.Width / scaling, size.Height / scaling));

                if (tracked is null)
                {
                    context.DrawText(layout, new Point(1, 1));
                }
                else
                {
                    tracked.Draw(context, new Point(1, 1));
                }
            }

            var (luminance, width, height) = ReadLuminance(target);
            return CroppedToInk(text, luminance, width, height);
        }

        private static Reference CroppedToInk(string text, float[] luminance, int width, int height)
        {
            int left = width, right = -1, top = height, bottom = -1;

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    if (luminance[(y * width) + x] < 0.9f)
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                        top = Math.Min(top, y);
                        bottom = Math.Max(bottom, y);
                    }
                }
            }

            Assert.True(right >= 0, $"a reference rendering of {text.Length} characters drew no ink");

            var inkWidth = right - left + 1;
            var inkHeight = bottom - top + 1;
            var cropped = new float[inkWidth * inkHeight];

            for (var y = 0; y < inkHeight; y++)
            {
                Array.Copy(luminance, ((top + y) * width) + left, cropped, y * inkWidth, inkWidth);
            }

            return new Reference(cropped, inkWidth, inkHeight);
        }

        private static IEnumerable<int> Spread(int[] indices, int count) =>
            indices.Length <= count
                ? indices
                : Enumerable.Range(0, count).Select(k => indices[(int)((long)k * indices.Length / count)]);
    }
}

/// <summary>Where on screen a control's drawn text is.</summary>
internal static class DrawnText
{
    /// <summary>The text block inside <paramref name="control"/>'s template that shows <paramref name="text"/>.</summary>
    internal static TextBlock Showing(Control control, string text) =>
        control.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == text);
}
