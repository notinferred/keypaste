using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The text a drawn frame shows, one run a line with its font size, in the order of the visual tree, for <c>scripts/visual-diff.py</c>
/// to compare word by word and size by size with the runs its drawing writes: what pixels can't tell from a heavier stroke, such as a
/// changed digit or a label one size off, the words and sizes can. A hidden value is its dots, never its characters, and a secret being
/// edited is as many dots as it holds, whatever it shows while it has the caret.
/// </summary>
internal static class ShownText
{
    /// <summary>Every run of text the window paints inside its frame, its masked values as the dots it draws.</summary>
    /// <param name="window">The drawn window.</param>
    /// <returns>The runs, each trimmed and none empty.</returns>
    internal static IReadOnlyList<string> Runs(TopLevel window) => [.. Sized(window).Select(run => run.Text)];

    /// <summary>The frame's text file: each run, then after tabs its font size and where it starts in the window, in pixels.</summary>
    /// <param name="window">The drawn window.</param>
    /// <param name="over">Menus open over the window, each in a window of its own, whose runs are placed where the menu stands.</param>
    internal static IEnumerable<string> Lines(TopLevel window, IReadOnlyList<TopLevel>? over = null) =>
        Sized(window)
            .Concat((over ?? []).SelectMany(menu => Sized(menu).Select(run => (run.Text, run.Size, At: run.At + ScreenDrawing.OffsetIn(window, menu)))))
            .Select(run => string.Join('\t', run.Text, Number(run.Size), Number(Math.Round(run.At.X)), Number(Math.Round(run.At.Y))));

    private static string Number(double value) => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    private static List<(string Text, double Size, Point At)> Sized(TopLevel window)
    {
        var runs = new List<(string Text, double Size, Point At)>();
        Collect(window, window, runs);
        return runs;
    }

    private static void Collect(Visual visual, TopLevel window, List<(string Text, double Size, Point At)> runs)
    {
        if (!visual.IsVisible || visual.Opacity <= 0 || visual is Control { Bounds: { Width: <= 0 } or { Height: <= 0 } } || Clipped(visual, window))
        {
            return;
        }

        var at = visual.TranslatePoint(default, window) ?? default;

        // A line built of runs, as a search's marks split it, is each run as it paints it, as a drawing writes each span apart; each is
        // placed where its line starts.
        if (visual is TextBlock { Text: null, Inlines: { Count: > 0 } inlines })
        {
            runs.AddRange(inlines.OfType<Avalonia.Controls.Documents.Run>().Where(inline => inline.Text?.Trim() is { Length: > 0 }).Select(inline => (inline.Text!.Trim(), inline.FontSize, at)));
        }

        var run = visual switch
        {
            // An empty secret field shows its placeholder, words the app wrote and never a value.
            MaskedInput { MaskedLength: 0 } input => input.PlaceholderText,
            MaskedInput input => new string('•', input.MaskedLength),
            RevealedValue { IsRevealed: false } value => value.Rendered,
            RevealedValue => null,
            SecretEditor { Sink: null or { Length: 0 } } editor => editor.PlaceholderText,
            // Its dots as drawn, a dot per character or a stored value's 12, and its length in dots while the value shows, never its characters.
            SecretEditor { ShowsValue: true } editor => new string('•', editor.Sink.Length),
            SecretEditor editor => editor.Drawn,
            TextBlock { Text: null } => null,
            TextBlock block => block.Text,
            TextPresenter { PasswordChar: not '\0' } presenter => new string(presenter.PasswordChar, presenter.Text?.Length ?? 0),
            TextPresenter presenter => presenter.Text,
            _ => null,
        };

        if (run?.Trim() is { Length: > 0 } shown)
        {
            // A value and a secret being edited draw at their own size; every other text control takes the one inherited property.
            var size = visual switch
            {
                RevealedValue value => value.FontSize,
                MaskedInput { MaskedLength: 0, Editor.PlaceholderFontSize: var placeholder } when !double.IsNaN(placeholder) => placeholder,
                SecretEditor { Sink: null or { Length: 0 }, PlaceholderFontSize: var placeholder } when !double.IsNaN(placeholder) => placeholder,
                SecretEditor editor => editor.FontSize,
                _ => visual.GetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty),
            };
            runs.Add((shown, size, at));
        }

        // A masked field, a value and a secret being edited draw their text themselves; nothing inside them is read.
        if (visual is MaskedInput or RevealedValue or SecretEditor)
        {
            return;
        }

        foreach (var child in visual.GetVisualChildren())
        {
            Collect(child, window, runs);
        }
    }

    // Outside the window, or scrolled or clipped out of a parent that cuts what it holds.
    private static bool Clipped(Visual visual, TopLevel window)
    {
        if (visual == window || visual.TransformToVisual(window) is not { } transform)
        {
            return visual != window;
        }

        var rect = new Rect(visual.Bounds.Size).TransformToAABB(transform);
        return !rect.Intersects(new Rect(window.ClientSize))
            || visual.GetVisualAncestors().OfType<Control>().TakeWhile(ancestor => ancestor != window)
                .Any(ancestor => ancestor.ClipToBounds && ancestor.TransformToVisual(window) is { } edge && !rect.Intersects(new Rect(ancestor.Bounds.Size).TransformToAABB(edge)));
    }
}
