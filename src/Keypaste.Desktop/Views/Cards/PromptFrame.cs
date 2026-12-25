using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views.Cards;

/// <summary>
/// Scales a prompt as a whole, until it opens: at the interface's zoom, or smaller where that would not fit its screen,
/// so its layout stays fixed and no part of it, Deny and the agent's reason included, starts past a screen's edge.
/// </summary>
/// <remarks>The prompt's security rules win over the 200% zoom the other screens follow: a scrolling prompt could hide what the person is answering. Zooming while it is open moves nothing under the pointer.</remarks>
internal sealed class PromptFrame : LayoutTransformControl
{
    private readonly Func<ScreenArea?> _screen;
    private readonly StackPanel _content = new();
    private double? _held;

    internal PromptFrame(Control card, Func<ScreenArea?> screen)
    {
        _screen = screen;
        LayoutTransform = new ScaleTransform(1, 1);

        // A plain parent, because the transform turns about its child's own corner and would leave that child's margin, the card's shadow band, unscaled.
        _content.Children.Add(card);
        Child = _content;
    }

    /// <summary>Include a visible notice in the screen fit, after the card and its keyboard stops.</summary>
    internal void AddNotice(Control notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        notice.Width = _content.Children[0].Width;
        _content.Children.Add(notice);
    }

    /// <summary>
    /// Keeps the scale from here on: the prompt has opened, and nothing may move under the pointer. The scale is measured once more
    /// first, once the layout pass the opening queued has run, since a line whose words arrive by binding can wrap only then. Only a
    /// card that grows past its screen, as Details can on a small one, is drawn smaller, so its answers stay on it.
    /// </summary>
    internal void Hold()
    {
        InvalidateMeasure();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _held = Scale, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The card's margin, its shadow band, as it is drawn at the card's scale.</summary>
    internal Thickness Band => _content.Children[0].Margin * Scale;

    private double Scale => LayoutTransform is ScaleTransform { ScaleX: var scale } ? scale : 1;

    /// <summary>The scale that shows a card of <paramref name="natural"/> size at <paramref name="zoom"/>, or whole in <paramref name="room"/> when that is too small for it.</summary>
    internal static double ScaleFor(double zoom, Size natural, Size room) =>
        natural.Width <= 0 || natural.Height <= 0
            ? zoom
            : Math.Min(zoom, Math.Min(room.Width / natural.Width, room.Height / natural.Height));

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is { } panel)
        {
            panel.Measure(Size.Infinity);

            // What the window offers is as far as the platform will size it, which can stop short of the screen.
            var screen = _screen()?.Size ?? Size.Infinity;
            var room = new Size(Math.Min(screen.Width, availableSize.Width), Math.Min(screen.Height, availableSize.Height));
            var scale = ScaleFor(_held ?? InterfaceZoom.Factor, panel.DesiredSize, room);

            if (Scale != scale)
            {
                LayoutTransform = new ScaleTransform(scale, scale);
            }
        }

        return base.MeasureOverride(availableSize);
    }
}
