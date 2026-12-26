using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Keeps every keypaste window from showing, once it is out of sight, what it last drew. Avalonia draws nothing for a hidden or minimized
/// window, so its last picture, with any value on it, would stay in memory, come back on the screen for a moment with the window, and
/// stay in the taskbar's or the Dock's preview.
/// </summary>
/// <remarks>
/// <para>
/// A window is drawn again as it goes and at every lock. A minimized window's preview is the system's own and takes no new picture, so there
/// the system is asked for keypaste's icon instead: at a lock, and as the window goes while a value is on it.
/// </para>
/// <para>
/// A window minimized on Windows has no size, so no picture is drawn for it until it returns. Being asked for one still has Avalonia let go of
/// what it drew the last one in.
/// </para>
/// <para>
/// With a vault open and no value on it, a minimized window's preview is the ordinary one: it shows what was left on the screen, as any
/// app's does.
/// </para>
/// <para>
/// A Mac can put a hidden window back with an older picture although three newer ones were drawn while it was away, so there a plain cover
/// lies over what the window holds until three were drawn since the system says the window is in sight. The older picture can show from just
/// before that until shortly after, so a cover lifted earlier can uncover it. A minimized window gets none, as it would be in the preview.
/// </para>
/// <para>
/// Nothing here waits on the window's thread for a picture, as with the display asleep none comes until it wakes. The one exception is a covered
/// window in sight that got no picture in time: it is drawn on that thread, now and then, until a picture comes. While none can be drawn at all the
/// cover stays, since what lies under it is the older picture.
/// </para>
/// </remarks>
internal sealed class WindowPictures : IDisposable
{
    // A system can hold more than one picture of a window, so one new picture is not taken to replace them all.
    private const int _turns = 3;

    // A system can take the focus, which hides a value, just before it minimizes the window, and picture it as it was.
    private static readonly TimeSpan _justBefore = TimeSpan.FromSeconds(1);

    // How many times in a row a window out of sight is asked for a picture it does not draw.
    private const int _tries = 10;

    // How long a picture is waited for on the screen; a covered window in sight is then drawn on its own thread, and its cover lifted with it.
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(1);

    // Drawing on the window's thread can hold the app up for a second or two, so a failed try is not repeated at once.
    private static readonly TimeSpan _betweenPaints = TimeSpan.FromSeconds(5);

    private readonly Action<Window, bool> _showIcon;
    private readonly IWindowCover? _cover;
    private readonly TimeProvider _clock;
    private readonly Dictionary<Window, Followed> _windows = [];
    private readonly IDisposable[] _watches;
    private bool _appIsHidden;

    /// <summary>Follows every window keypaste shows from now on.</summary>
    /// <param name="showIcon">Asks the system to show the app's icon for a minimized window, or its own picture again.</param>
    /// <param name="cover">Covers what a window holds while it is hidden, where the system needs it, or null.</param>
    /// <param name="clock">Tells how long ago a window showed a value, and how long a picture is waited for.</param>
    internal WindowPictures(Action<Window, bool> showIcon, IWindowCover? cover, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(showIcon);
        ArgumentNullException.ThrowIfNull(clock);

        _showIcon = showIcon;
        _cover = cover;
        _clock = clock;

        if (_cover is not null)
        {
            _cover.AppHiding += OnAppHiding;
            _cover.AppReturned += OnAppReturned;
            _cover.SightChanged += OnSightChanged;
        }

        _watches =
        [
            Visual.IsVisibleProperty.Changed.AddClassHandler<Window>(OnVisibleChanged),
            Window.WindowStateProperty.Changed.AddClassHandler<Window>(OnStateChanged),
            WindowBase.IsActiveProperty.Changed.AddClassHandler<Window>(OnActiveChanged),
        ];
    }

    /// <summary>Replaces every window's picture after a vault locked, once its screens have answered the lock.</summary>
    internal void VaultLocked()
    {
        foreach (var (window, followed) in _windows.ToArray())
        {
            followed.ShownAt = _clock.GetTimestamp();

            if (window.WindowState == WindowState.Minimized)
            {
                ShowIcon(window, followed);
            }

            _ = DrawAgainAsync(window, followed, ++followed.Asked);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var watch in _watches)
        {
            watch.Dispose();
        }

        if (_cover is not null)
        {
            _cover.AppHiding -= OnAppHiding;
            _cover.AppReturned -= OnAppReturned;
            _cover.SightChanged -= OnSightChanged;
        }

        foreach (var window in _windows.Keys)
        {
            window.Closed -= OnClosed;
            _cover?.Cover(window, false);
        }

        _windows.Clear();
    }

    private static bool IsAway(Window window) => !window.IsVisible || window.WindowState == WindowState.Minimized;

    private static bool ShowsAValue(Window window) =>
        window.GetVisualDescendants().Any(part => part is RevealedValue { IsRevealed: true, IsEffectivelyVisible: true } or SecretEditor { ShowsValue: true, MaskedLength: > 0, IsEffectivelyVisible: true });

    private void OnVisibleChanged(Window window, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.NewValue is true)
        {
            if (_windows.TryAdd(window, new Followed()))
            {
                window.Closed += OnClosed;
            }
            else
            {
                LaterDrawAgain(window, _windows[window]);
            }
        }
        else if (_windows.TryGetValue(window, out var followed))
        {
            Cover(window, followed);
            LaterDrawAgain(window, followed);
        }
    }

    // Hide keypaste and its like, which leave each window saying it shows.
    private void OnAppHiding()
    {
        _appIsHidden = true;

        foreach (var (window, followed) in _windows)
        {
            Cover(window, followed);
            LaterDrawAgain(window, followed);
        }
    }

    private void OnAppReturned()
    {
        _appIsHidden = false;

        foreach (var (window, followed) in _windows)
        {
            LaterDrawAgain(window, followed);
        }
    }

    private void OnSightChanged()
    {
        foreach (var (window, followed) in _windows)
        {
            if (followed.IsCovered && !_appIsHidden && !IsAway(window) && _cover!.IsInSight(window))
            {
                LaterDrawAgain(window, followed);
            }
        }
    }

    // Before the window's own controls hear of either change, so a value it is about to hide still counts.
    private void OnActiveChanged(Window window, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.NewValue is false && _windows.TryGetValue(window, out var followed) && ShowsAValue(window))
        {
            followed.ShownAt = _clock.GetTimestamp();
        }
    }

    private void OnStateChanged(Window window, AvaloniaPropertyChangedEventArgs change)
    {
        if (!_windows.TryGetValue(window, out var followed))
        {
            return;
        }

        if (change.NewValue is WindowState.Minimized)
        {
            if (ShowsAValue(window) || (followed.ShownAt is { } shown && _clock.GetElapsedTime(shown) < _justBefore))
            {
                ShowIcon(window, followed);
            }

            LaterDrawAgain(window, followed);
        }
        else if (change.OldValue is WindowState.Minimized)
        {
            LaterDrawAgain(window, followed);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (sender is Window window && _windows.Remove(window))
        {
            window.Closed -= OnClosed;
            _cover?.Cover(window, false);
        }
    }

    private void Cover(Window window, Followed followed)
    {
        if (_cover is not null)
        {
            followed.IsCovered = true;
            _cover.Cover(window, true);
        }
    }

    private void ShowIcon(Window window, Followed followed)
    {
        if (!followed.HasIcon)
        {
            followed.HasIcon = true;
            _showIcon(window, true);
        }
    }

    // Avalonia stops drawing a window only after it tells of the change. Counted at once, so pictures asked for before it never count as new.
    private void LaterDrawAgain(Window window, Followed followed)
    {
        var asked = ++followed.Asked;
        UiThread.Post(() => _ = DrawAgainAsync(window, followed, asked));
    }

    private async Task DrawAgainAsync(Window window, Followed followed, int asked)
    {
        bool IsCurrent() => asked == followed.Asked && _windows.ContainsKey(window);

        // Pictures drawn before it came into sight do not count, and it is asked again once it does.
        bool IsInSight() => !followed.IsCovered || _cover!.IsInSight(window);
        var isInSight = IsInSight();
        var waitedFrom = _clock.GetTimestamp();
        var paintsAfter = _limit;

        for (int drawn = 0, missed = 0; drawn < _turns;)
        {
            if (!IsCurrent() || ElementComposition.GetElementVisual(window) is not { } visual)
            {
                return;
            }

            // Nothing may be able to draw it before it returns, when it is asked again.
            if (missed == _tries && (_appIsHidden || IsAway(window)))
            {
                break;
            }

            if (IsAway(window))
            {
                window.UpdateLayout();
            }

            // Turning drawing off and on within one request has Avalonia draw all of the window, changed or not.
            var renderer = Renderer(window);
            Stop(renderer);
            Start(renderer);
            var answered = visual.Compositor.RequestCompositionBatchCommitAsync().Rendered;

            // With the display asleep the answer comes once it wakes, however long that takes.
            if (_appIsHidden || IsAway(window))
            {
                await answered.ConfigureAwait(true);
            }
            else
            {
                await answered.WaitAsync(_limit, _clock).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            }

            // An answer says only that the request was read: the window may have had nothing ready to draw in.
            if (answered.IsCompleted && !AwaitsDrawing(Drawing(Target(renderer))))
            {
                drawn++;
                missed = 0;
                continue;
            }

            missed = Math.Min(missed + 1, _tries);

            // No picture on time, as with the display's clock stopped. One drawn here goes to the screen in one step with the cover's going.
            if (followed.IsCovered && isInSight && IsCurrent() && !_appIsHidden && !IsAway(window) && _clock.GetElapsedTime(waitedFrom) >= paintsAfter)
            {
                if (IsPainted(window, renderer))
                {
                    break;
                }

                waitedFrom = _clock.GetTimestamp();
                paintsAfter = _betweenPaints;
            }

            if (answered.IsCompleted)
            {
                await Task.Delay(_limit * missed / _tries, _clock).ConfigureAwait(true);
            }
        }

        if (!IsCurrent())
        {
            return;
        }

        if (IsAway(window))
        {
            Stop(Renderer(window));
            return;
        }

        if (_appIsHidden)
        {
            return;
        }

        if (!isInSight || !IsInSight())
        {
            return;
        }

        followed.IsCovered = false;
        _cover?.Cover(window, false);

        if (followed.HasIcon)
        {
            followed.HasIcon = false;
            _showIcon(window, false);
        }
    }

    // Avalonia lets most of what goes wrong while it draws out to whoever asked; it is one more try without a picture.
    private static bool IsPainted(Window window, object renderer)
    {
        try
        {
            Paint(renderer, new Rect(window.ClientSize));
        }
        catch (Exception failed) when (failed is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"keypaste: a returning window could not be drawn: {failed.GetType().Name}");
            return false;
        }

        return !AwaitsDrawing(Drawing(Target(renderer)));
    }

    private const string _renderer = "Avalonia.Rendering.Composition.CompositingRenderer, Avalonia.Base";
    private const string _target = "Avalonia.Rendering.Composition.CompositionTarget, Avalonia.Base";
    private const string _drawing = "Avalonia.Rendering.Composition.Server.ServerCompositionTarget, Avalonia.Base";

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Renderer")]
    [return: UnsafeAccessorType(_renderer)]
    private static extern object Renderer(TopLevel window);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Start")]
    private static extern void Start([UnsafeAccessorType(_renderer)] object renderer);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Stop")]
    private static extern void Stop([UnsafeAccessorType(_renderer)] object renderer);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Paint")]
    private static extern void Paint([UnsafeAccessorType(_renderer)] object renderer, Rect all);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_CompositionTarget")]
    [return: UnsafeAccessorType(_target)]
    private static extern object Target([UnsafeAccessorType(_renderer)] object renderer);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Server")]
    [return: UnsafeAccessorType(_drawing)]
    private static extern object Drawing([UnsafeAccessorType(_target)] object target);

    // Set by every request and cleared only at the end of a picture that was drawn.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_redrawRequested")]
    private static extern ref bool AwaitsDrawing([UnsafeAccessorType(_drawing)] object drawing);

    private sealed class Followed
    {
        internal int Asked { get; set; }

        internal bool HasIcon { get; set; }

        internal bool IsCovered { get; set; }

        internal long? ShownAt { get; set; }
    }
}
