using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Each drawn button whose face, what its fill, hover and outline cover, shows more room at one side of its content than at the other, so the
/// fill touches or crowds the words at that side.
/// </summary>
internal static class ButtonRoom
{
    // Content set in the middle of a face lands on a whole pixel, up to one nearer one side.
    private const double _slack = 1;

    /// <summary>The class of each button, or of its content, whose two sides differ, and why.</summary>
    private static readonly Dictionary<string, string> _exceptions = new(StringComparer.Ordinal)
    {
        ["chip-remove"] = "A tag's × paints no fill, and its outline stops 4 short of its target, at the tag's own end, where the room is equal.",
        ["projects-start"] = "A row of a boxed table is 14 in and 12 from its end, as every such row is, and this one is a button as wide as its table.",
        ["with-action"] = "A recent search's row keeps the room at its end for Forget, the button that stands there.",
    };

    internal static IEnumerable<string> Problems(TopLevel window) =>
        from button in window.GetVisualDescendants().OfType<Button>()
        where button.IsEffectivelyVisible && button.Bounds is { Width: > 0, Height: > 0 }
        let room = Around(button)
        where room is { } sides && Math.Abs(sides.Start - sides.End) > _slack + 0.01
        where !button.Classes.Concat((button.Content as Control)?.Classes ?? []).Any(_exceptions.ContainsKey)
        select $"{button.GetType().Name} {button.Name} ({string.Join(' ', button.Classes.Where(name => name[0] != ':'))}) has {room.Value.Start:0.#} before its content and {room.Value.End:0.#} after";

    /// <summary>The room between the face's shown edges and the content, in reading order; null for a button whose face isn't what holds its content, such as a check box.</summary>
    internal static (double Start, double End)? Around(Button button)
    {
        var face = button.GetVisualDescendants().OfType<ContentPresenter>().FirstOrDefault(part => part.TemplatedParent == button);

        if (face is not { Child: { IsVisible: true } content } || face.Bounds.Width < button.Bounds.Width - _slack)
        {
            return null;
        }

        var (left, right) = Shown(face);
        var (start, end) = (content.Bounds.Left - left, right - content.Bounds.Right);

        // A row as wide as its place keeps what its words leave over, which is not room it was given.
        return button.HorizontalAlignment == HorizontalAlignment.Stretch && double.IsNaN(button.Width)
            ? (Math.Min(start, face.Padding.Left + content.Margin.Left), Math.Min(end, face.Padding.Right + content.Margin.Right))
            : (start, end);
    }

    // A face that reaches past its button can be cut by what holds the button, such as a sheet's scroller.
    private static (double Left, double Right) Shown(ContentPresenter face)
    {
        var (left, right) = (0d, face.Bounds.Width);

        foreach (var around in face.GetVisualAncestors().OfType<Control>())
        {
            // What scrolls sideways shows the rest when scrolled.
            if (around is ScrollContentPresenter { CanHorizontallyScroll: true })
            {
                break;
            }

            if (around.ClipToBounds && around.TransformToVisual(face) is { } transform)
            {
                var edge = new Rect(around.Bounds.Size).TransformToAABB(transform);
                (left, right) = (Math.Max(left, edge.Left), Math.Min(right, edge.Right));
            }
        }

        return (left, right);
    }
}
