using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A menu that enters fading in and growing from its top-left corner, under its button, in 150 ms, and leaves fading out in 100 ms, eased with no
/// bounce; where the system asks to reduce motion, it only fades. Opening is signalled as usual, before any of this, so what listens to a menu
/// opening, such as a shown value hiding, acts at once.
/// </summary>
internal static class MenuMotion
{
    internal static readonly TimeSpan Entering = TimeSpan.FromMilliseconds(150);
    internal static readonly TimeSpan Leaving = TimeSpan.FromMilliseconds(100);

    private const double _grownFrom = 0.97;

    private static readonly string[] _offColours = ["MenuFlyoutItemForegroundDisabled", "MenuFlyoutItemKeyboardAcceleratorTextForegroundDisabled"];

    /// <summary>Asks for the next frame of a window: the window's own, which a test replaces with frames it hands out itself.</summary>
    internal static Action<TopLevel, Action<TimeSpan>> RequestFrame { get; set; } = (window, frame) => window.RequestAnimationFrame(frame);

    /// <summary>Whether the system asks to reduce motion, read as each menu opens; a test stands in for the system here.</summary>
    internal static Func<bool> ReducesMotion { get; set; } = () => ReducedMotion.IsAsked;

    /// <summary>The entrance: from faded out, and a little smaller unless motion is reduced, to whole in <see cref="Entering"/>, easing out.</summary>
    internal static Motion Entrance(bool reduced) => new(Entering, new SplineEasing(0, 0, 0, 1), 0, 1, reduced ? 1 : _grownFrom, 1);

    /// <summary>The exit: from whole to faded out in <see cref="Leaving"/>, easing in.</summary>
    internal static Motion Exit() => new(Leaving, new SplineEasing(0.3, 0, 1, 1), 1, 0, 1, 1);

    /// <summary>Gives <paramref name="menu"/> its entrance and its exit.</summary>
    internal static void Attach(MenuFlyout menu)
    {
        var leaving = false;
        CancellationTokenSource? entering = null;

        menu.Opened += (_, _) =>
        {
            leaving = false;

            if (Presenter(menu) is { } presenter)
            {
                presenter.IsEnabled = true;
                var reduced = ReducesMotion();
                presenter.RenderTransformOrigin = RelativePoint.TopLeft;
                presenter.RenderTransform = reduced ? null : new ScaleTransform();
                entering = new CancellationTokenSource();
                _ = Run(presenter, Entrance(reduced), entering.Token);
            }
        };

        // Closing stops the entrance, waits out the fade, then closes for real; a second close while it fades goes through.
        menu.Closing += (_, closing) =>
        {
            if (leaving || Presenter(menu) is not { } presenter)
            {
                return;
            }

            closing.Cancel = true;
            leaving = true;
            Stop(presenter);

            entering?.Cancel();
            entering?.Dispose();
            entering = null;
            _ = Leave(menu, presenter);
        };
    }

    // A menu on its way out takes no key or click, so Return after Escape cannot choose the row it leaves behind; its rows keep their colours
    // as it fades rather than greying as off rows do.
    private static void Stop(MenuFlyoutPresenter presenter)
    {
        foreach (var key in _offColours)
        {
            if (presenter.TryFindResource(key.Replace("Disabled", string.Empty, StringComparison.Ordinal), presenter.ActualThemeVariant, out var on))
            {
                presenter.Resources[key] = on;
            }
        }

        presenter.IsEnabled = false;
    }

    private static async Task Leave(MenuFlyout menu, MenuFlyoutPresenter presenter)
    {
        // A popup its platform takes off the screen meanwhile shows no fade, and is sent no frames, so the menu closes with it.
        using var gone = new CancellationTokenSource();
        void OnGone(object? sender, EventArgs e) => gone.Cancel();
        var popup = presenter.Parent as Popup;

        if (popup is not null)
        {
            popup.Closed += OnGone;
        }

        try
        {
            await Run(presenter, Exit(), gone.Token);
        }
        finally
        {
            if (popup is not null)
            {
                popup.Closed -= OnGone;
            }
        }

        menu.Hide();
    }

    // Draws the motion's start at once, then each frame the window draws until its end; stopping, or leaving the window, ends it where it is.
    private static Task Run(MenuFlyoutPresenter presenter, Motion motion, CancellationToken stop)
    {
        var done = new TaskCompletionSource();
        var scale = presenter.RenderTransform as ScaleTransform;
        TimeSpan? start = null;

        void Show(double progress)
        {
            var eased = motion.Easing.Ease(progress);
            presenter.Opacity = motion.FromOpacity + ((motion.ToOpacity - motion.FromOpacity) * eased);

            if (scale is not null)
            {
                scale.ScaleX = scale.ScaleY = motion.FromScale + ((motion.ToScale - motion.FromScale) * eased);
            }
        }

        void Frame(TimeSpan now)
        {
            if (stop.IsCancellationRequested || TopLevel.GetTopLevel(presenter) is not { } window)
            {
                done.TrySetResult();
                return;
            }

            start ??= now;
            var progress = Math.Clamp((now - start.Value) / motion.Duration, 0, 1);
            Show(progress);

            if (progress < 1)
            {
                RequestFrame(window, Frame);
            }
            else
            {
                done.TrySetResult();
            }
        }

        Show(0);
        stop.Register(() => done.TrySetResult());

        if (TopLevel.GetTopLevel(presenter) is { } window)
        {
            RequestFrame(window, Frame);
        }
        else
        {
            Show(1);
            done.TrySetResult();
        }

        return done.Task;
    }

    // Avalonia keeps a flyout's presenter to itself; its rows are inside it.
    private static MenuFlyoutPresenter? Presenter(MenuFlyout menu) =>
        menu.Items.OfType<Control>().FirstOrDefault()?.FindAncestorOfType<MenuFlyoutPresenter>();
}

/// <summary>A menu's motion as declared: how long it runs, on what curve, and the opacity and scale it runs from and to.</summary>
internal sealed record Motion(TimeSpan Duration, SplineEasing Easing, double FromOpacity, double ToOpacity, double FromScale, double ToScale);
