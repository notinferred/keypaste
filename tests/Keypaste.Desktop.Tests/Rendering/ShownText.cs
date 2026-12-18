using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The text a drawn frame shows, one run a line, in the order of the visual tree, for <c>scripts/visual-diff.py</c> to compare word by
/// word with the runs its drawing writes: what pixels can't tell from a heavier stroke, such as a changed digit, the words can.
/// A hidden value is its dots, never its characters.
/// </summary>
internal static class ShownText
{
    /// <summary>Every run of text the window paints inside its frame, its masked values as the dots it draws.</summary>
    /// <param name="window">The drawn window.</param>
    /// <returns>The runs, each trimmed and none empty.</returns>
    internal static IReadOnlyList<string> Runs(TopLevel window)
    {
        var runs = new List<string>();
        Collect(window, window, runs);
        return runs;
    }

    private static void Collect(Visual visual, TopLevel window, List<string> runs)
    {
        if (!visual.IsVisible || visual.Opacity <= 0 || visual is Control { Bounds: { Width: <= 0 } or { Height: <= 0 } } || Clipped(visual, window))
        {
            return;
        }

        // A line built of runs, as a search's marks split it, is each run as it paints it, as a drawing writes each span apart.
        if (visual is TextBlock { Text: null, Inlines: { Count: > 0 } inlines })
        {
            runs.AddRange(inlines.OfType<Avalonia.Controls.Documents.Run>().Select(inline => inline.Text?.Trim()).OfType<string>().Where(text => text.Length > 0));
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
            runs.Add(shown);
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
