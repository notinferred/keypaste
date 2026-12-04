using Keypaste.App.ViewModels;
using Keypaste.Core.Browser;

namespace Keypaste.App.Session;

/// <summary>
/// The app's side of a paired browser's request held while every vault is locked (THREATS.md T-69): the unlock screen says what it
/// would finish; Not now, a cancelled Windows Hello or Touch ID and closing the window refuse it at once; and once it is refused,
/// expires or the app locks, its line comes down and keypaste no longer hands back to the browser, so a later unlock finishes nothing.
/// </summary>
internal sealed class BrowserUnlockPrompt : IDisposable
{
    private readonly BrowserUnlocks _unlocks;
    private readonly Action<Action> _post;
    private UnlockViewModel? _screen;
    private BrowserUnlockHeld? _held;

    /// <summary>Follows <paramref name="unlocks"/> until disposed.</summary>
    /// <param name="unlocks">What holds the one request at a time.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    internal BrowserUnlockPrompt(BrowserUnlocks unlocks, Action<Action> post)
    {
        _unlocks = unlocks ?? throw new ArgumentNullException(nameof(unlocks));
        _post = post ?? throw new ArgumentNullException(nameof(post));
        _unlocks.Ended += OnEnded;
    }

    /// <summary>The vault whose opening hands keypaste back to the browser, or null.</summary>
    internal string? HandsBackTo { get; private set; }

    /// <summary>Raised on the UI thread once a request is let go, so the app stops handing back.</summary>
    internal event EventHandler? LetGo;

    /// <summary>Puts the request's line on the unlock screen of <paramref name="vault"/>, and hands back once it opens.</summary>
    internal void Ask(UnlockViewModel screen, string vault, BrowserUnlockHeld held)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(held);

        _screen = screen;
        _held = held;
        HandsBackTo = vault;
        screen.ShowBrowserAsk(held.Said, _unlocks.Refused);
    }

    /// <summary>The window was closed: a request still held is refused.</summary>
    internal void WindowClosed()
    {
        if (_held is not null && _unlocks.Held is { } held && held.Token == _held.Token)
        {
            _unlocks.Refused();
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _unlocks.Ended -= OnEnded;

    private void OnEnded(object? sender, BrowserUnlockHeld ended) => _post(() =>
    {
        if (_held is null || _held.Token != ended.Token)
        {
            return;
        }

        _held = null;
        HandsBackTo = null;
        _screen?.ClearBrowserAsk();
        _screen = null;
        LetGo?.Invoke(this, EventArgs.Empty);
    });
}
