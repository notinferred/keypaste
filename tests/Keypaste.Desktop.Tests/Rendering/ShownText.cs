using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The text a drawn frame shows, one run a line with its font size, in the order of the visual tree, for <c>scripts/visual-diff.py</c>
/// to compare word by word and size by size with the runs its drawing writes: what pixels can't tell from a heavier stroke, such as a
/// changed digit or a label one size off, the words and sizes can. A hidden value is its dots, never its characters.
/// </summary>
internal static class ShownText
{
    /// <summary>Every run of text the window paints inside its frame, its masked values as the dots it draws.</summary>
    /// <param name="window">The drawn window.</param>
    /// <returns>The runs, each trimmed and none empty.</returns>
    internal static IReadOnlyList<string> Runs(TopLevel window) => [.. Sized(window).Select(run => run.Text)];

    /// <summary>The frame's text file: each run, a tab and its font size in pixels.</summary>
    /// <param name="window">The drawn window.</param>
    internal static IEnumerable<string> Lines(TopLevel window) =>
        Sized(window).Select(run => run.Text + "\t" + run.Size.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));

    private static List<(string Text, double Size)> Sized(TopLevel window)
    {
        var runs = new List<(string Text, double Size)>();
        Collect(window, window, runs);
        return runs;
    }

    private static void Collect(Visual visual, TopLevel window, List<(string Text, double Size)> runs)
    {
        if (!visual.IsVisible || visual.Opacity <= 0 || visual is Control { Bounds: { Width: <= 0 } or { Height: <= 0 } } || Clipped(visual, window))
        {
            return;
        }

        // A line built of runs, as a search's marks split it, is each run as it paints it, as a drawing writes each span apart.
        if (visual is TextBlock { Text: null, Inlines: { Count: > 0 } inlines })
        {
            runs.AddRange(inlines.OfType<Avalonia.Controls.Documents.Run>().Where(inline => inline.Text?.Trim() is { Length: > 0 }).Select(inline => (inline.Text!.Trim(), inline.FontSize)));
        }

        var run = visual switch
        {
            MaskedInput input => new string('•', input.MaskedLength),
            RevealedValue { IsRevealed: false } value => value.Rendered,
            RevealedValue => null,
            TextBlock { Text: null } => null,
            TextBlock block => block.Text,
            TextPresenter { PasswordChar: not '\0' } presenter => new string(presenter.PasswordChar, presenter.Text?.Length ?? 0),
            TextPresenter presenter => presenter.Text,
            _ => null,
        };

        if (run?.Trim() is { Length: > 0 } shown)
        {
            // The font size every text control takes, a value's own included, as the one inherited property they share.
            runs.Add((shown, visual.GetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty)));
        }

        // A masked field draws its dots itself; nothing inside it is read.
        if (visual is MaskedInput or RevealedValue)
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
