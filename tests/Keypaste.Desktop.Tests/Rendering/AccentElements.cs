using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The filled accent buttons in a frame the app drew: which a form or dialog shows at most once.
/// </summary>
/// <remarks>
/// <para>
/// <b>An accent pixel</b> is within 15° of the hue of the window's <c>KpAccent</c>, in the variant drawn, and has
/// at least half the chroma of the fainter of <c>KpAccent</c> and <c>KpAccentText</c>. That takes in the fill and its hover and
/// press shades and the accent as text, and leaves out a selected row's tint and a focused field's glow, which the eye reads as a
/// surface, and every status colour, whose hues are kept apart from system blue.
/// </para>
/// <para>
/// <b>An element</b> is a connected region of accent pixels, joined across a word's space along a
/// line (ten pixels) and three pixels between lines, so a label and its fill, or a line of accent text,
/// are one; and at least eight pixels large, so an anti-aliased fleck is none. Only the topmost surface counts: with a dialog up, what the backdrop dims is not in view.
/// </para>
/// <para>
/// <b>Counted</b> is an element that fills at least <see cref="_filledShare"/> of its bounds, at least <see cref="_leastButtonSide"/> pixels each way, and lies in a button: the one filled
/// accent the rule allows. The accent as text or an icon, a switch's track, a checkbox, a badge and a waiting dot take the accent
/// as macOS does and are not counted.
/// </para>
/// <para>
/// <b>Not counted</b> either, because they take the accent as a state rather than as a signal:
/// the keyboard's focus ring, a focused field's border and glow and the lock field's caret. The search's scope pill marks the current scope.
/// The title bar's New is the window's own main button, the same over every place, so it belongs to no form or place in view. The marks' dot is a fixed system blue that never follows the accent, and no button holds a mark.
/// </para>
/// </remarks>
internal static class AccentElements
{
    private const double _hueWithin = 15;
    private const double _chromaShare = 0.5;
    private const int _joinAcross = 10;
    private const int _joinDown = 3;
    private const int _minimumPixels = 8;
    private const double _filledShare = 0.4;
    private const int _leastButtonSide = 12;

    /// <summary>The bounds of each filled accent button in the frame the window draws now.</summary>
    internal static IReadOnlyList<PixelRect> In(TopLevel window)
    {
        DrawTextInGrayscale(window);
        WindowInput.Drain();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
        WindowInput.Drain();

        using var bitmap = window.CaptureRenderedFrame();
        Assert.True(bitmap is not null, "the session drew no frame; it must render with Skia");
        return In(window, bitmap);
    }

    /// <summary>Subpixel text puts coloured fringes on white glyphs; grayscale text draws the accent only where it is.</summary>
    /// <remarks>What was drawn before the switch is redrawn, since a visual's drawing is kept until invalidated.</remarks>
    internal static void DrawTextInGrayscale(TopLevel window)
    {
        if (DrawsTextInGrayscale(window))
        {
            return;
        }

        TextOptions.SetTextRenderingMode(window, TextRenderingMode.Antialias);

        foreach (var visual in window.GetVisualDescendants())
        {
            visual.InvalidateVisual();
        }
    }

    internal static bool DrawsTextInGrayscale(TopLevel window) => TextOptions.GetTextRenderingMode(window) == TextRenderingMode.Antialias;

    /// <summary>The bounds of each filled accent button in <paramref name="frame"/>, which the window has just drawn with grayscale text.</summary>
    internal static IReadOnlyList<PixelRect> In(TopLevel window, Bitmap frame)
    {
        Assert.True(DrawsTextInGrayscale(window), "the frame was drawn with subpixel text, whose fringes read as accent");

        // The banner behind the panes glows in the accent's blue and is no button, so the frame is read again without it.
        var backdrops = window.GetVisualDescendants().OfType<WindowBackdrop>().Where(backdrop => backdrop.IsVisible).ToList();

        if (backdrops.Count > 0)
        {
            backdrops.ForEach(backdrop => backdrop.IsVisible = false);

            try
            {
                WindowInput.Drain();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
                WindowInput.Drain();
                using var bare = window.CaptureRenderedFrame();
                Assert.True(bare is not null, "the session drew no frame without the backdrop");
                return In(window, bare);
            }
            finally
            {
                backdrops.ForEach(backdrop => backdrop.IsVisible = true);
                WindowInput.Drain();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
                WindowInput.Drain();
            }
        }

        var accent = Accent(window);
        var width = frame.PixelSize.Width;
        var height = frame.PixelSize.Height;
        var scaling = window.RenderScaling;
        var zoom = Keypaste.Desktop.Platform.InterfaceZoom.Factor;
        var surface = Surface(window, scaling, width, height);
        var mask = FramePixels.Read(frame, pixels =>
        {
            var matches = new bool[width * height];
            for (var y = surface.Y; y < surface.Bottom; y++)
            {
                var row = pixels.Row(y);
                for (var x = surface.X; x < surface.Right; x++)
                {
                    matches[(y * width) + x] = accent.Matches(row[(x * 4) + 2], row[(x * 4) + 1], row[x * 4]);
                }
            }

            return matches;
        });

        foreach (var excluded in Excluded(window, scaling))
        {
            Clear(mask, width, height, excluded);
        }

        return [.. Components(mask, width, height, zoom)
            .Where(found => found.Pixels >= _filledShare * found.Box.Width * found.Box.Height
                && Math.Min(found.Box.Width, found.Box.Height) >= _leastButtonSide * scaling * zoom
                && InAButton(window, found.Box))
            .Select(found => found.Box)];
    }

    // A checkbox, a radio button and a switch are toggle buttons too, but what they fill marks a state; the nearest of them or a button decides.
    // A fill covers most of its button, where an accent icon on a larger tile, such as New item's templates, does not.
    private static bool InAButton(TopLevel window, PixelRect box)
    {
        var scaling = window.RenderScaling;
        var centre = new Point((box.X + (box.Width / 2d)) / scaling, (box.Y + (box.Height / 2d)) / scaling);

        var nearest = window.GetVisualAt(centre)?.GetSelfAndVisualAncestors().FirstOrDefault(ancestor => ancestor is Button or Avalonia.Controls.Primitives.ToggleButton);

        if (nearest is null or CheckBox or RadioButton or ToggleSwitch)
        {
            return false;
        }

        var button = Bounds(nearest, window, scaling, inflate: 0);
        return (double)box.Width * box.Height >= 0.5 * button.Width * button.Height;
    }

    /// <summary>
    /// Asserts the frame holds at most one accent element and, when the view has a primary action or
    /// live signal, that the one element is it.
    /// </summary>
    /// <param name="window">The window.</param>
    /// <param name="expected">The control that should be the one accent element, or null for none.</param>
    /// <param name="at">Which frame, for the message.</param>
    internal static void AssertOne(TopLevel window, Control? expected, string at)
    {
        var found = In(window);

        if (expected is null)
        {
            Assert.True(found.Count == 0, $"{at}: expected no accent element, found {Describe(window, found)}");
            return;
        }

        Assert.True(found.Count == 1, $"{at}: expected one accent element, {expected.Name}, found {Describe(window, found)}");

        var bounds = Bounds(expected, window, window.RenderScaling, inflate: 3);
        Assert.True(bounds.Contains(found[0]), $"{at}: the accent element {found[0]} is not {expected.Name} at {bounds}");
    }

    /// <summary>Each form or dialog that holds more than one filled accent button in the frame the window draws now, described; empty when the rule holds.</summary>
    internal static IReadOnlyList<string> CrowdedForms(TopLevel window) => CrowdedForms(window, In(window));

    /// <summary>Asserts no form or dialog in <paramref name="frame"/>, which the window has just drawn, holds more than one filled accent button. A frame with subpixel text is drawn again in grayscale.</summary>
    internal static void AssertOnePerForm(TopLevel window, Bitmap frame, string at)
    {
        var crowded = CrowdedForms(window, DrawsTextInGrayscale(window) ? In(window, frame) : In(window));
        Assert.True(crowded.Count == 0, $"{at}: a form or dialog holds more than one filled accent button: {string.Join("; ", crowded)}");
    }

    private static List<string> CrowdedForms(TopLevel window, IReadOnlyList<PixelRect> found) =>
    [
        .. found.GroupBy(box => FormOf(window, box))
            .Where(form => form.Count() > 1)
            .Select(form => $"{form.Key.Name ?? form.Key.GetType().Name}: {Describe(window, [.. form])}"),
    ];

    /// <summary>The form or dialog a filled button belongs to: the nearest dialog, form, or control holding a form's keys, else the window, which counts as one view.</summary>
    private static Visual FormOf(TopLevel window, PixelRect box)
    {
        var scaling = window.RenderScaling;
        var centre = new Point((box.X + (box.Width / 2d)) / scaling, (box.Y + (box.Height / 2d)) / scaling);

        return window.GetVisualAt(centre)?.GetSelfAndVisualAncestors().FirstOrDefault(ancestor =>
                ancestor is SheetBox or Card
                || ancestor is Control control && (FormKeys.GetConfirm(control) is not null || FormKeys.GetCancel(control) is not null)
                || ancestor is TopLevel)
            ?? window;
    }

    /// <summary>Asserts the frame holds at most one accent element, for a frame whose one is not named.</summary>
    internal static void AssertAtMostOne(TopLevel window, string at) => AssertAtMostOne(window, In(window), at);

    private static void AssertAtMostOne(TopLevel window, IReadOnlyList<PixelRect> found, string at) =>
        Assert.True(found.Count <= 1, $"{at}: expected at most one accent element, found {Describe(window, found)}");

    /// <summary>What counts as the accent in the window's palette now.</summary>
    internal static AccentMatch Accent(TopLevel window)
    {
        Color Resolve(string key) =>
            window.TryFindResource(key, window.ActualThemeVariant, out var value) && value is ISolidColorBrush brush
                ? brush.Color
                : throw new InvalidOperationException($"{key} does not resolve in {window.ActualThemeVariant}");

        var (fill, text) = (Resolve("KpAccent"), Resolve("KpAccentText"));
        var (hue, chroma) = HueAndChroma(fill.R, fill.G, fill.B);
        return new AccentMatch(hue, Math.Min(chroma, Chroma(text.R, text.G, text.B, out _)) * _chromaShare);
    }

    /// <summary>A pixel within <see cref="_hueWithin"/> of the accent's hue and at least <paramref name="MinimumChroma"/> from grey.</summary>
    internal readonly record struct AccentMatch(double Hue, double MinimumChroma)
    {
        internal bool Matches(byte r, byte g, byte b)
        {
            var chroma = Chroma(r, g, b, out var max);
            if (!(chroma >= MinimumChroma))
            {
                return false;
            }

            var apart = Math.Abs(HueOf(r, g, b, max, chroma) - Hue) % 360;
            return Math.Min(apart, 360 - apart) <= _hueWithin;
        }
    }

    internal static (double Hue, double Chroma) HueAndChroma(byte r, byte g, byte b)
    {
        var chroma = Chroma(r, g, b, out var max);
        return (HueOf(r, g, b, max, chroma), chroma);
    }

    private static double Chroma(byte r, byte g, byte b, out int max)
    {
        max = Math.Max(r, Math.Max(g, b));
        return max - Math.Min(r, Math.Min(g, b));
    }

    private static double HueOf(byte r, byte g, byte b, int max, double chroma)
    {
        if (chroma == 0)
        {
            return 0;
        }

        var hue = max == r ? 60d * ((g - b) / chroma % 6)
            : max == g ? 60d * (((b - r) / chroma) + 2)
            : 60d * (((r - g) / chroma) + 4);

        return hue < 0 ? hue + 360 : hue;
    }

    private static PixelRect Surface(TopLevel window, double scaling, int width, int height)
    {
        var everything = new PixelRect(0, 0, width, height);
        var dialog = window.GetVisualDescendants()
            .OfType<Border>()
            .Where(border => border.Classes.Contains("backdrop") && border.IsEffectivelyVisible)
            .SelectMany(backdrop => backdrop.GetVisualDescendants().OfType<SheetBox>())
            .FirstOrDefault(border => border.IsEffectivelyVisible);

        return dialog is null ? everything : Bounds(dialog, window, scaling, inflate: 0).Intersect(everything);
    }

    private static IEnumerable<PixelRect> Excluded(TopLevel window, double scaling)
    {
        foreach (var mark in window.GetVisualDescendants().OfType<BrandOutline>().Where(mark => mark.IsEffectivelyVisible))
        {
            yield return Bounds(mark, window, scaling, inflate: 1);
        }

        // The accent pill inside the search field identifies its scope.
        foreach (var scope in window.GetVisualDescendants().OfType<Button>().Where(button => button is { Name: "Scope", IsEffectivelyVisible: true } && button.FindAncestorOfType<Keypaste.Desktop.Views.Search.SearchBarView>() is not null))
        {
            yield return Bounds(scope, window, scaling, inflate: 1);
        }

        foreach (var add in window.GetVisualDescendants().OfType<Button>().Where(button => button is { Name: "NewButton", Parent: StackPanel { Name: "TitleActions" }, IsEffectivelyVisible: true }))
        {
            yield return Bounds(add, window, scaling, inflate: 1);
        }

        if (window.FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true } focused)
        {
            var inner = Bounds(focused, window, scaling, inflate: 0);
            var outer = Bounds(focused, window, scaling, inflate: 5);

            // A field shows focus with its own border and glow; anything else with a ring outside it.
            if (focused is TextBox or MaskedInput)
            {
                yield return outer;
            }
            else
            {
                yield return new PixelRect(outer.X, outer.Y, outer.Width, inner.Y - outer.Y);
                yield return new PixelRect(outer.X, inner.Bottom, outer.Width, outer.Bottom - inner.Bottom);
                yield return new PixelRect(outer.X, outer.Y, inner.X - outer.X, outer.Height);
                yield return new PixelRect(inner.Right, outer.Y, outer.Right - inner.Right, outer.Height);
            }
        }
    }

    private static PixelRect Bounds(Visual control, TopLevel window, double scaling, int inflate)
    {
        var transform = control.TransformToVisual(window) ?? Matrix.Identity;
        var pixels = PixelRect.FromRect(new Rect(control.Bounds.Size).TransformToAABB(transform), scaling);
        var grow = (int)Math.Ceiling(inflate * scaling * Math.Abs(transform.M11));
        return new PixelRect(pixels.X - grow, pixels.Y - grow, pixels.Width + (2 * grow), pixels.Height + (2 * grow));
    }

    private static void Clear(bool[] mask, int width, int height, PixelRect area)
    {
        var clipped = area.Intersect(new PixelRect(0, 0, width, height));

        for (var y = clipped.Y; y < clipped.Bottom; y++)
        {
            Array.Clear(mask, (y * width) + clipped.X, clipped.Width);
        }
    }

    /// <summary>Each connected region, joined across a word's space, of at least <see cref="_minimumPixels"/> pixels; all three measures grow with the zoom, so an element is the same element at any size.</summary>
    internal static List<(PixelRect Box, int Pixels)> Components(bool[] mask, int width, int height, double zoom)
    {
        var joinAcross = (int)Math.Ceiling(_joinAcross * zoom);
        var joinDown = (int)Math.Ceiling(_joinDown * zoom);
        var minimumPixels = (int)Math.Ceiling(_minimumPixels * zoom * zoom);
        var found = new List<(PixelRect Box, int Pixels)>();
        var queue = new Queue<(int Y, int Start, int End)>();

        // Adjacent pixels always belong together. Claim the entire run, even beyond the current search rectangle.
        int ClaimRun(int x, int y)
        {
            var row = mask.AsSpan(y * width, width);
            var start = row[..x].LastIndexOf(false) + 1;
            var length = row[x..].IndexOf(false);
            var end = length < 0 ? width : x + length;
            row[start..end].Clear();
            queue.Enqueue((y, start, end));
            return end;
        }

        for (var start = 0; start < mask.Length; start++)
        {
            if (!mask[start])
            {
                continue;
            }

            int left = width, top = height, right = 0, bottom = 0, count = 0;
            ClaimRun(start % width, start / width);

            while (queue.TryDequeue(out var run))
            {
                count += run.End - run.Start;
                left = Math.Min(left, run.Start);
                top = Math.Min(top, run.Y);
                right = Math.Max(right, run.End);
                bottom = Math.Max(bottom, run.Y);

                // The union of all the neighbourhoods of a run is a single rectangle, including its own row.
                var from = Math.Max(0, run.Start - joinAcross);
                var until = Math.Min(width, run.End + joinAcross);
                var lastRow = Math.Min(height - 1, run.Y + joinDown);
                for (var y = Math.Max(0, run.Y - joinDown); y <= lastRow; y++)
                {
                    var x = from;
                    while (x < until)
                    {
                        var offset = mask.AsSpan((y * width) + x, until - x).IndexOf(true);
                        if (offset < 0)
                        {
                            break;
                        }

                        x = ClaimRun(x + offset, y);
                    }
                }
            }

            if (count >= minimumPixels)
            {
                found.Add((new PixelRect(left, top, right - left, bottom - top + 1), count));
            }
        }

        return found;
    }

    private static string Describe(TopLevel window, IReadOnlyList<PixelRect> found)
    {
        if (found.Count == 0)
        {
            return "none";
        }

        var scaling = window.RenderScaling;
        return string.Join("; ", found.Select(box =>
        {
            var centre = new Point((box.X + (box.Width / 2d)) / scaling, (box.Y + (box.Height / 2d)) / scaling);
            var named = window.GetVisualsAt(centre).OfType<Control>().Select(visual => visual.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(control => !string.IsNullOrEmpty(control.Name))).FirstOrDefault(control => control is not null);
            return $"{box} ({named?.Name ?? named?.GetType().Name ?? "unnamed"})";
        }));
    }

    internal static (byte[] Pixels, int Width, int Height) Read(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        return FramePixels.Read(bitmap, pixels =>
        {
            var bytes = new byte[size.Width * size.Height * 4];
            for (var y = 0; y < size.Height; y++)
            {
                pixels.CopyRow(y, bytes, y * size.Width * 4);
            }

            return (bytes, size.Width, size.Height);
        });
    }
}
