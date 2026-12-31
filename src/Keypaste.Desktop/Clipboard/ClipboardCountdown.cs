using Keypaste.Core;
using Keypaste.Core.Clipboard;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.Clipboard;

/// <summary>
/// Puts a secret on the clipboard, counts down in front of the user, and takes it back.
/// </summary>
/// <remarks>
/// <para>
/// <b>It names no Avalonia type, and must not.</b> The clipboard arrives as
/// <see cref="IAppClipboard"/>, the tick arrives on a <see cref="TimeProvider"/> timer, and the hop
/// to the UI thread arrives as an injected <c>Action&lt;Action&gt;</c> — the same shape
/// <c>ShellViewModel</c> takes <c>post</c> in, and for the same reason. The whole
/// countdown is then assertable with a fake clock and no display, which is where the security
/// assertions live (docs/development.md requires tests on the secret path).
/// </para>
/// <para>
/// <b>It clears only what is still keypaste's.</b> <see cref="IAppClipboard.IsStillOursAsync"/>
/// says whether anything has been copied since, and each system answers in its own way. A system
/// that can't say gets the clear: wiping something the person copied is recoverable, and leaving a
/// secret behind is not.
/// </para>
/// <para>
/// <b>A copy stays keypaste's until it is gone.</b> Another program can hold the Windows clipboard
/// open and refuse a clear, so one that failed is tried again every <see cref="TriesAgainEvery"/>,
/// after a lock too, and more often at a quit, which waits no longer than <see cref="QuitWaits"/>.
/// Each try asks whose copy it is first.
/// </para>
/// <para>
/// <b>This object holds no value, and no trace of one.</b> KeePassXC keeps the copied secret in a
/// plain string for the whole timeout window to tell whether the clipboard changed; the system
/// already knows.
/// </para>
/// <para>
/// <b>One operation at a time, and one point where ownership changes hands.</b> A lock, a quit or
/// a second copy can arrive while a write is still inside the windowing system, so operations run
/// through <see cref="Run"/> in order, <see cref="EndCountdown"/> ends the countdown synchronously, and a
/// continuation that finds its epoch superseded gives the clipboard back rather than installing a
/// secret nothing is counting down.
/// </para>
/// <para>
/// <b>What it can promise, and what it cannot.</b> It clears at the deadline, on a lock and on an
/// orderly quit, in each case only if the clipboard still holds that copy; a write the platform
/// has not handed back is taken back as soon as it does, which is not the same as before the lock.
/// A crash, forced quit or power loss can stop the app before it clears the clipboard.
/// </para>
/// </remarks>
internal sealed class ClipboardCountdown : ObservableObject, IDisposable
{
    private readonly IAppClipboard _clipboard;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly Func<TimeSpan> _clearsAfter;

    private Task _queue = Task.CompletedTask;
    private long _epoch;
    private bool _owns;
    private ITimer? _timer;
    private ITimer? _plainShown;
    private ITimer? _tryingAgain;
    private DateTimeOffset _startedWall;
    private long _startedStamp;
    private TimeSpan _window = ClipboardClear.DefaultWindow;
    private string _label = string.Empty;
    private string? _note;
    private string? _failure;
    private bool _dismissed;
    private bool _disposed;

    /// <param name="clipboard">The clipboard.</param>
    /// <param name="clock">What the countdown is measured against.</param>
    /// <param name="post">The hop to the UI thread; none runs in place.</param>
    /// <param name="clearsAfter">How long a copy stays, asked as each one lands, so a change in Settings holds from the next copy; none is <see cref="ClipboardClear.DefaultWindow"/>.</param>
    internal ClipboardCountdown(
        IAppClipboard clipboard,
        TimeProvider clock,
        Action<Action>? post = null,
        Func<TimeSpan>? clearsAfter = null)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(clock);

        _clipboard = clipboard;
        _clock = clock;
        _post = post ?? (run => run());
        _clearsAfter = clearsAfter ?? (() => ClipboardClear.DefaultWindow);

        DismissCommand = new RelayCommand(() =>
        {
            _dismissed = true;
            OnPropertyChanged(nameof(IsVisible));
        });
        ClearNowCommand = new RelayCommand(() => _ = ClearNowAsync(), () => IsCounting);
    }

    internal bool IsCounting => _timer is not null;

    /// <summary>How often a clear another program refused is tried again while the app runs.</summary>
    internal static readonly TimeSpan TriesAgainEvery = TimeSpan.FromSeconds(5);

    /// <summary>The longest a quit waits for the clipboard.</summary>
    internal static readonly TimeSpan QuitWaits = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan _quitTriesEvery = TimeSpan.FromMilliseconds(500);

    /// <summary>Whether a copy is still to be cleared, or may be once the work under way ends.</summary>
    internal bool IsUnfinished => _owns || !_queue.IsCompleted;

    /// <summary>How long the toast names a copy that is not counted down, such as a username's.</summary>
    internal static readonly TimeSpan PlainShownFor = TimeSpan.FromSeconds(3);

    /// <summary>Whether the toast should be on screen.</summary>
    internal bool IsVisible => !_dismissed && (IsCounting || _failure is not null || _plainShown is not null);

    internal string? Message => Failure ?? (ShowsLabel ? Resources.UseText.FieldCopied(Label) : null);

    /// <summary>What there is to know about the copy besides its name, while the toast names it, or null.</summary>
    internal string? Details => Failure is null && ShowsLabel ? _note : null;

    internal string? Countdown => IsCounting ? Resources.UseText.ClipboardClearsIn(SecondsLeft) : null;

    // The close button only hides feedback. Ownership and the clear timer survive.
    internal RelayCommand DismissCommand { get; }

    /// <summary>Whether the toast names what was copied: for a secret while it counts down, for anything else for <see cref="PlainShownFor"/>.</summary>
    internal bool ShowsLabel => IsCounting || _plainShown is not null;

    /// <summary>The label, request number and optional field marker let a field recognise its own successful copy.</summary>
    internal event Action<string, long, CopySource?>? Landed;

    /// <summary>Includes requests still queued or waiting for the clipboard when a field is reused for another item.</summary>
    internal long CopyRequests { get; private set; }

    /// <summary>What was copied — a field name, never a value.</summary>
    internal string Label => _label;

    /// <summary>The copied field's name where it is a machine name, which the toast draws in the monospace.</summary>
    internal string? MachineLabel => EntryRow.IsMachineTitle(Label) ? Label : null;

    /// <summary>Whole seconds before the clipboard is cleared.</summary>
    internal int SecondsLeft => Math.Max(0, (int)Math.Ceiling(Remaining.TotalSeconds));

    /// <summary>How much of the window is left, for the draining bar.</summary>
    internal double Fraction => _window > TimeSpan.Zero
        ? Math.Clamp(Remaining / _window, 0d, 1d)
        : 0d;

    /// <summary>
    /// How long is left, asked of the clock rather than counted down.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A tick that does not arrive must not extend the window.</b> Subtracting a second per tick
    /// makes the deadline a function of how many callbacks ran, so a busy UI thread, a garbage
    /// collection or a suspended machine each buy the secret more time on the clipboard. Deriving
    /// it from the clock means a single late tick still finds the deadline passed and clears.
    /// </para>
    /// <para>
    /// <b>Both clocks, taking whichever elapsed more</b> — the rule
    /// <see cref="Session.AppVaultSession"/> already uses, and for the same reason inverted: the
    /// monotonic clock does not advance across suspend on every platform, and the wall clock can be
    /// moved backwards by a correction. Whichever says more time has passed is the one that clears
    /// sooner, and clearing sooner is the safe direction for a secret.
    /// </para>
    /// </remarks>
    private TimeSpan Remaining
    {
        get
        {
            if (_timer is null)
            {
                return TimeSpan.Zero;
            }

            var wall = _clock.GetUtcNow() - _startedWall;
            var monotonic = _clock.GetElapsedTime(_startedStamp);

            return _window - (wall > monotonic ? wall : monotonic);
        }
    }

    /// <summary>The honest sentence when the copy did not happen, or null.</summary>
    internal string? Failure => _failure;

    internal RelayCommand ClearNowCommand { get; }

    /// <summary>How long a copied secret stays, as Settings has it.</summary>
    internal TimeSpan ClearsAfter => _clearsAfter();

    /// <summary>Copies a secret and starts the countdown.</summary>
    /// <param name="secret">The value. Never stored on this object.</param>
    /// <param name="label">What it was — "Password", "STRIPE_KEY". Never a value.</param>
    /// <param name="source">Which item's field can confirm the copy, if any.</param>
    /// <param name="note">What the person should know about the copy besides its name, if anything. Never a value.</param>
    /// <returns>Whether this write reached the clipboard, even if a lock took it back.</returns>
    /// <remarks>
    /// A second copy supersedes the first: the running countdown ends without clearing, because
    /// what is on the clipboard once this returns is the new secret and the new countdown owns it.
    /// </remarks>
    internal Task<bool> CopyAsync(string secret, string label, CopySource? source = null, string? note = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _copiedSinceQuit = true;
        var request = ++CopyRequests;
        return RunCopyAsync(() => CopyCoreAsync(secret, label, request, source, note));
    }

    /// <summary>Copies something that is not a secret, with no countdown and no clear.</summary>
    /// <param name="text">The text.</param>
    /// <param name="label">What it was.</param>
    /// <param name="source">Which item's field can confirm the copy, if any.</param>
    /// <returns>Whether this write reached the clipboard.</returns>
    /// <remarks>
    /// Taking a line with no secret in it back seconds after somebody asked for it would be a small hostility, and there is nothing to protect. It
    /// is not owned, so a lock arriving a moment later leaves it exactly where it landed.
    /// </remarks>
    internal Task<bool> CopyPlainAsync(string text, string label, CopySource? source = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var request = ++CopyRequests;
        return RunCopyAsync(() => PlainCoreAsync(text, label, request, source));
    }

    /// <summary>
    /// Clears the clipboard if it still holds what keypaste put there, and stops the countdown.
    /// </summary>
    /// <returns>A task that completes when the clipboard has been given back.</returns>
    /// <remarks>Idempotent, and a no-op when nothing is owned.</remarks>
    internal Task ClearNowAsync()
    {
        EndCountdown();
        RaiseEverything();

        return Run(ReleaseAsync);
    }

    /// <summary>Starts giving the clipboard back while a quit still waits for a save, so <see cref="CloseAsync"/> waits only for what is left of <see cref="QuitWaits"/>.</summary>
    internal void BeginQuit()
    {
        _quitBegan = _clock.GetTimestamp();
        _copiedSinceQuit = false;
        _ = ClearNowAsync();
    }

    /// <summary>The person stayed, so the next quit waits in full.</summary>
    internal void EndQuit() => _quitBegan = null;

    /// <summary>What is left of <see cref="QuitWaits"/> since a quit began to wait, all of it while none has, so a logout that comes meanwhile adds nothing.</summary>
    internal TimeSpan QuitLeft => _quitBegan is not { } began ? QuitWaits : _clock.GetElapsedTime(began) is var waited && waited < QuitWaits ? QuitWaits - waited : TimeSpan.Zero;

    private long? _quitBegan;

    // The quit has not begun to give this back, so it gets the whole wait.
    private bool _copiedSinceQuit;

    /// <summary>
    /// Ends the countdown for good and waits for the clipboard to be given back.
    /// </summary>
    /// <returns>A task that completes when nothing keypaste wrote is left on the clipboard, or after <see cref="QuitWaits"/>.</returns>
    /// <remarks>
    /// The orderly-quit path, and the one caller that can afford to wait: the process is about to
    /// exit, so a write the platform has not finished handing over has to be finished and taken
    /// back before it does. A lock calls <see cref="Dispose"/> instead, which starts the same work
    /// and does not block the unlock screen behind it.
    /// </remarks>
    internal async Task CloseAsync()
    {
        Dispose();

        try
        {
            await Run(ReleaseBeforeQuittingAsync).WaitAsync(_copiedSinceQuit ? QuitWaits : QuitLeft, _clock).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            // Whoever holds the clipboard does not get to hold the quit.
        }
    }

    /// <summary>Everything queued so far, for a test that has to wait for a drain.</summary>
    /// <returns>A task that completes when the current queue is empty.</returns>
    internal Task SettledAsync() => _queue;

    /// <summary>Reads the clipboard into a buffer. Takes no ownership and starts no countdown.</summary>
    /// <param name="destination">The buffer to append to.</param>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// <para>
    /// A pass-through, and it deliberately does not join <see cref="_queue"/>: that queue orders
    /// the hand-off of a value keypaste <em>put</em> on the clipboard, and reading somebody else's
    /// clipboard neither takes ownership nor has anything to clear. Queueing it would make a paste
    /// wait behind a running countdown for no reason.
    /// </para>
    /// <para>
    /// It lives here rather than on a second <see cref="IAppClipboard"/> threaded through four
    /// constructors, because every view model that needs to paste already holds one of these.
    /// </para>
    /// </remarks>
    internal Task<PasteOutcome> TryPasteIntoAsync(SecretBuffer destination) =>
        _clipboard.TryPasteIntoAsync(destination);

    /// <summary>Reads the clipboard into a buffer as lines, such as a whole <c>.env</c>, as <see cref="TryPasteIntoAsync"/> reads one value.</summary>
    /// <param name="destination">The buffer to append to.</param>
    /// <returns>What happened.</returns>
    internal Task<PasteOutcome> TryPasteLinesIntoAsync(SecretBuffer destination) =>
        _clipboard.TryPasteLinesIntoAsync(destination);

    /// <summary>
    /// Stops counting and clears, because the vault has locked or the app is going away.
    /// </summary>
    /// <remarks>
    /// <b>Locking clears the clipboard, and that is a decision rather than a side effect.</b>
    /// <c>ShellViewModel</c>'s rule is that nothing derived from an open vault survives a
    /// lock, and a secret sitting on the clipboard is derived from an open vault. It is also the one
    /// place the app can promise more than the CLI, which has no lock to hang it on. The clear is
    /// still conditional, so a clipboard the user has since changed is left alone.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        EndCountdown();
        RaiseEverything();

        // Dispose cannot await, and it must not: a lock that waited on the windowing system would
        // hold the unlock screen behind whichever process currently owns the clipboard. Ending the
        // countdown is synchronous; only the giving back is queued.
        _ = Run(ReleaseAsync);
    }

    /// <summary>
    /// Runs operations one at a time, in the order they were asked for.
    /// </summary>
    /// <remarks>
    /// <see cref="IAppClipboard"/> is contracted not to throw — <see cref="AvaloniaClipboard"/>
    /// turns the platform's failures into <see langword="false"/> and <see langword="null"/> — so
    /// this chain has no failure to swallow, and swallowing one would hide the seam breaking its
    /// own contract.
    /// </remarks>
    private Task Run(Func<Task> work) => _queue = Chain(_queue, work);

    private static async Task Chain(Task previous, Func<Task> work)
    {
        await previous.ConfigureAwait(true);
        await work().ConfigureAwait(true);
    }

    private async Task<bool> RunCopyAsync(Func<Task<bool>> copy)
    {
        var landed = false;
        await Run(async () => landed = await copy().ConfigureAwait(true)).ConfigureAwait(true);
        return landed;
    }

    /// <summary>
    /// Ends the current countdown, synchronously. What it copied stays owned until it is released.
    /// </summary>
    /// <remarks>
    /// The epoch is what makes a late continuation harmless: it reads the value it was given at the
    /// start, compares it here, and installs nothing if it has moved. Timer creation happens in one
    /// place and only after that comparison, so "no timer is revived" is structural rather than a
    /// check somebody has to remember to repeat.
    /// </remarks>
    private void EndCountdown()
    {
        _epoch++;
        _timer?.Dispose();
        _timer = null;
        _plainShown?.Dispose();
        _plainShown = null;
    }

    private bool Stale(long epoch) => _disposed || epoch != _epoch;

    private async Task ReleaseAsync()
    {
        if (!_owns)
        {
            return;
        }

        if (await _clipboard.IsStillOursAsync().ConfigureAwait(true) is false
            || await _clipboard.TryClearAsync().ConfigureAwait(true))
        {
            Disown();
            return;
        }

        if (_tryingAgain is null)
        {
            _tryingAgain = _clock.CreateTimer(_ => _post(() => _ = Run(TryAgainAsync)), null, TriesAgainEvery, TriesAgainEvery);
            Fail(StillThere);
        }
    }

    // A try queued behind a newer copy finds the timer gone, and leaves that copy its time.
    private Task TryAgainAsync() => _tryingAgain is null ? Task.CompletedTask : ReleaseAsync();

    private async Task ReleaseBeforeQuittingAsync()
    {
        var began = _clock.GetTimestamp();
        await ReleaseAsync().ConfigureAwait(true);

        while (_owns && _clock.GetElapsedTime(began) < QuitWaits)
        {
            await Task.Delay(_quitTriesEvery, _clock).ConfigureAwait(true);
            await ReleaseAsync().ConfigureAwait(true);
        }
    }

    private void Disown()
    {
        _owns = false;

        if (_tryingAgain is null)
        {
            return;
        }

        _tryingAgain.Dispose();
        _tryingAgain = null;

        if (_failure == StillThere)
        {
            _failure = null;
            RaiseEverything();
        }
    }

    private async Task<bool> CopyCoreAsync(string secret, string label, long request, CopySource? source, string? note)
    {
        EndCountdown();
        var epoch = _epoch;

        _failure = null;
        _dismissed = false;
        RaiseEverything();

        if (!await _clipboard.TrySetSecretAsync(secret).ConfigureAwait(true))
        {
            // The previous secret is still where it was, and nothing is counting it down any more.
            await ReleaseAsync().ConfigureAwait(true);

            if (!Stale(epoch))
            {
                Fail(_owns ? StillThere : "Could not reach the clipboard. Reveal the value and copy it yourself.");
            }

            return false;
        }

        Disown();
        _owns = true;

        if (Stale(epoch))
        {
            await ReleaseAsync().ConfigureAwait(true);
            return true;
        }

        _label = label;
        _note = note;
        _window = _clearsAfter();
        _startedWall = _clock.GetUtcNow();
        _startedStamp = _clock.GetTimestamp();

        _timer = _clock.CreateTimer(
            _ => _post(Tick),
            null,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1));

        RaiseEverything();
        Landed?.Invoke(label, request, source);
        return true;
    }

    private async Task<bool> PlainCoreAsync(string text, string label, long request, CopySource? source)
    {
        EndCountdown();
        var epoch = _epoch;

        _failure = null;
        _dismissed = false;
        _label = label;
        _note = null;
        RaiseEverything();

        if (!await _clipboard.TrySetPlainAsync(text).ConfigureAwait(true))
        {
            await ReleaseAsync().ConfigureAwait(true);

            if (!Stale(epoch))
            {
                Fail(_owns ? StillThere : "Could not reach the clipboard.");
            }

            return false;
        }

        Disown();

        if (!Stale(epoch))
        {
            _plainShown = _clock.CreateTimer(_ => _post(() => EndPlain(epoch)), null, PlainShownFor, Timeout.InfiniteTimeSpan);
            RaiseEverything();
            Landed?.Invoke(label, request, source);
        }

        return true;
    }

    private void EndPlain(long epoch)
    {
        if (Stale(epoch) || _plainShown is null)
        {
            return;
        }

        _plainShown.Dispose();
        _plainShown = null;
        RaiseEverything();
    }

    private void Tick()
    {
        if (_timer is null)
        {
            return;
        }

        if (Remaining <= TimeSpan.Zero)
        {
            _ = ClearNowAsync();
            return;
        }

        OnPropertyChanged(nameof(SecondsLeft));
        OnPropertyChanged(nameof(Countdown));
        OnPropertyChanged(nameof(Fraction));
    }

    private static string StillThere => Resources.Strings.TheCopiedValueIsStillThere;

    private void Fail(string message)
    {
        _failure = message;
        _dismissed = false;
        RaiseEverything();
    }

    private void RaiseEverything()
    {
        OnPropertyChanged(nameof(IsCounting));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(ShowsLabel));
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(MachineLabel));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(SecondsLeft));
        OnPropertyChanged(nameof(Countdown));
        OnPropertyChanged(nameof(Fraction));
        OnPropertyChanged(nameof(Failure));
        ClearNowCommand.NotifyCanExecuteChanged();
    }
}
