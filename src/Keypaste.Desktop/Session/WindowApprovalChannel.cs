using Avalonia.Controls;
using Keypaste.Core.Approval;
using Keypaste.Core.Requests;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;

namespace Keypaste.Desktop.Session;

/// <summary>
/// Asks the person at this desktop, in a prompt window of its own, whether an agent may have one
/// field or a <c>keypaste run --session</c> may have a project's variables, and
/// whether a change that gives an agent more may take effect; and tells them, in a window of its own,
/// when the change Always allow asked for did not.
/// </summary>
/// <remarks>
/// <para>
/// The gate owns the deadline, the cooldown and one prompt at a time; this only puts the prompt on
/// screen, counts down the gate's window on it and reports the answer. Anything but a press of an
/// allow, Always allow among them where the prompt offers it, is a denial: Deny, Escape, closing the window,
/// and every withdrawal, whether the gate's window ran out, the bridge hung up or the vault locked.
/// </para>
/// <para>
/// A withdrawal decides the answer where it happens, on whatever thread that is, and takes the
/// window down on the UI thread: at once when it is already there, as a lock and quitting are, and
/// posted otherwise. A click after that decides nothing. Nothing here waits for the UI thread, so a
/// dispatcher that has stopped cannot hold a request open past its denial.
/// </para>
/// </remarks>
/// <param name="clock">The clock the arming delay and the countdown run on.</param>
/// <param name="answerWindow">The gate's window, which the countdown shows.</param>
/// <param name="unexpected">Keeps a report of a window that could not be shown, at the site it names, or null.</param>
/// <param name="notices">What may also post a notification as a prompt appears, or null to post none.</param>
/// <param name="clipboard">Where a save prompt's value is pasted from, or null for none.</param>
/// <param name="screen">What this channel shares with the other open vaults' channels, or null for a screen of its own.</param>
/// <param name="vault">The vault's name each prompt shows, or null while it need not name one.</param>
/// <param name="openLastsSetting">Opens Agents › Every agent from a card's line about the lasting answer, or null where nothing can.</param>
internal sealed class WindowApprovalChannel(
    TimeProvider clock,
    TimeSpan answerWindow,
    Action<Exception, string>? unexpected = null,
    RequestNotices? notices = null,
    Func<Clipboard.IAppClipboard>? clipboard = null,
    WindowApprovalChannel.Screen? screen = null,
    Func<string?>? vault = null,
    Action? openLastsSetting = null) : IApprovalChannel
{
    private static readonly TimeSpan _tick = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly TimeSpan _answerWindow = answerWindow;
    private readonly Screen _screen = screen ?? new Screen();

    /// <summary>
    /// The prompt on screen and the notice, which every open vault's channel shares, so a prompt brought forward or
    /// asked about is the one in front of the person, whichever vault asked.
    /// </summary>
    internal sealed class Screen
    {
        // Read and written on the UI thread only.
        internal Showing? Showing { get; set; }

        // Requests asked on any thread whose prompts the UI thread has not yet taken up.
        internal int Queued;

        /// <summary>The one queue every open vault's requests wait their turn in, which the prompt on screen counts behind it; null counts none.</summary>
        internal PromptTurns? Turns { get; set; }

        // Where the last prompt was when it came down with others waiting, so the next opens there; read and written on the UI thread only.
        internal Avalonia.PixelPoint? Left { get; set; }
    }

    /// <summary>Raised on the UI thread once a prompt window, or a notice, is on screen.</summary>
    internal event EventHandler<Window>? Shown;

    public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new ApprovalViewModel(prompt) { OpenLastsSetting = openLastsSetting };
        return ShowAsync(request, () => new ApprovalWindow(request), cancellationToken);
    }

    /// <summary>Asks the person to pick which of the items a request names the agent gets, in a prompt window of its own.</summary>
    public async ValueTask<ItemPick> AskToPickAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new ItemPickViewModel(prompt) { OpenLastsSetting = openLastsSetting };
        var answer = await ShowAsync(request, () => new ItemPickWindow(request), cancellationToken).ConfigureAwait(false);

        return new ItemPick(answer, answer is ApprovalAnswer.ApprovedOnce or ApprovalAnswer.AlwaysAllowed ? request.PickedIndex : null);
    }

    /// <summary>Asks the person to enter and save a value an agent named the place of, in a prompt window of its own.</summary>
    public async ValueTask<SaveAnswer> AskToSaveAsync(SavePrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        // Disposed in the finally below, on the UI thread, where the window it is bound to lives; CA2000 cannot see that handoff.
#pragma warning disable CA2000
        var request = new SaveValueViewModel(prompt, clipboard?.Invoke() ?? Clipboard.NoClipboard.Instance, _clock);
#pragma warning restore CA2000

        try
        {
            var answer = await ShowAsync(request, () => new SaveValueWindow(request), cancellationToken).ConfigureAwait(false);
            return new SaveAnswer(answer, answer == ApprovalAnswer.ApprovedOnce ? request.Composed() : null);
        }
        finally
        {
            DisposeOnUiThread(request);
        }
    }

    /// <summary>Asks the person to type a value nobody holds and choose what becomes of it, in a prompt window of its own.</summary>
    public async ValueTask<ValueAnswer> AskForValueAsync(ValuePrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        // Disposed in the finally below, on the UI thread, where the window it is bound to lives; CA2000 cannot see that handoff.
#pragma warning disable CA2000
        var request = new ValuePromptViewModel(prompt, clipboard?.Invoke() ?? Clipboard.NoClipboard.Instance, _clock);
#pragma warning restore CA2000

        try
        {
            var answer = await ShowAsync(request, () => new ValuePromptWindow(request), cancellationToken).ConfigureAwait(false);
            return answer == ApprovalAnswer.ApprovedOnce
                ? new ValueAnswer(answer, request.Action, request.Composed(), request.Target)
                : ValueAnswer.Refused(answer);
        }
        finally
        {
            DisposeOnUiThread(request);
        }
    }

    /// <summary>Offers another stage's value, Enter another value the primary and reuse a click at the left, in a prompt window of its own.</summary>
    public async ValueTask<StageReuseAnswer> AskAsync(StageReuseOffer offer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offer);

        var request = new StageReuseViewModel(offer);
        var answer = await ShowAsync(request, () => new StageReuseWindow(request), cancellationToken).ConfigureAwait(false);

        return answer == ApprovalAnswer.ApprovedOnce ? new StageReuseAnswer(answer, request.Choice) : new StageReuseAnswer(answer, StageReuseChoice.Deny);
    }

    /// <summary>Shows a value an agent hands over, masked with Reveal, and asks where to save it, in a prompt window of its own.</summary>
    public async ValueTask<SuppliedAnswer> AskAsync(SuppliedValuePrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new SuppliedValueViewModel(prompt);
        var answer = await ShowAsync(request, () => new SuppliedValueWindow(request), cancellationToken).ConfigureAwait(false);

        return answer == ApprovalAnswer.ApprovedOnce ? new SuppliedAnswer(answer, request.Target, request.ConfirmsReplace) : new SuppliedAnswer(answer, null, false);
    }

    /// <summary>Asks which item answers for a variable two items in a stage hold, in a prompt window of its own.</summary>
    public async ValueTask<ClashAnswer> AskAsync(ClashPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new ClashPickerViewModel(prompt);
        var answer = await ShowAsync(request, () => new ClashPickerWindow(request), cancellationToken).ConfigureAwait(false);

        return answer == ApprovalAnswer.ApprovedOnce ? new ClashAnswer(answer, request.Pick) : new ClashAnswer(answer, null);
    }

    /// <summary>Asks the person to allow an agent's change to an item once or deny it, in a prompt window of its own.</summary>
    public ValueTask<ApprovalAnswer> AskAsync(ItemChangePrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new ItemChangeViewModel(prompt);
        return ShowAsync(request, () => new ItemChangeWindow(request), cancellationToken);
    }

    public ValueTask<ApprovalAnswer> AskAsync(EnvReleasePrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new EnvApprovalViewModel(prompt);
        return ShowAsync(request, () => new EnvApprovalWindow(request), cancellationToken);
    }

    /// <summary>Asks the person whether a terminal may load a project's stage, Deny or Allow in this terminal, in a prompt window of its own.</summary>
    public ValueTask<ApprovalAnswer> AskAsync(ShellLoadPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new ShellApprovalViewModel(prompt);
        return ShowAsync(request, () => new ShellApprovalWindow(request), cancellationToken);
    }

    /// <summary>Asks the person whether a folder uses the project its sealed file names, Deny or Allow this folder, in a prompt window of its own.</summary>
    public ValueTask<ApprovalAnswer> AskAsync(FolderAllowPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new FolderAllowViewModel(prompt);
        return ShowAsync(request, () => new FolderAllowWindow(request), cancellationToken);
    }

    /// <summary>Asks the person whether to seal a changed or unsealed file again, Not now or Seal again, in a prompt window of its own.</summary>
    public ValueTask<ApprovalAnswer> AskAsync(FileSealPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new FileSealViewModel(prompt);
        return ShowAsync(request, () => new FileSealWindow(request), cancellationToken);
    }

    /// <summary>Asks the person to allow an agent's linked set once or deny it, in a prompt window of its own.</summary>
    public ValueTask<ApprovalAnswer> AskAsync(SetPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new SetApprovalViewModel(prompt);
        return ShowAsync(request, () => new SetApprovalWindow(request), cancellationToken);
    }

    public ValueTask<ApprovalAnswer> AskAsync(RunPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new RunApprovalViewModel(prompt);
        return ShowAsync(request, () => new RunApprovalWindow(request), cancellationToken);
    }

    public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new TerminalEditViewModel(prompt);
        return ShowAsync(request, () => new TerminalEditWindow(request), cancellationToken);
    }

    /// <summary>Asks the person to pair a browser whose code they compare, under a name they may change, in a prompt window of its own.</summary>
    public async ValueTask<PairingAnswer> AskAsync(PairingPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new PairingViewModel(prompt);
        var answer = await ShowAsync(request, () => new PairingWindow(request), cancellationToken).ConfigureAwait(false);

        return answer == ApprovalAnswer.ApprovedOnce ? new PairingAnswer(answer, request.Name) : new PairingAnswer(answer, null);
    }

    /// <summary>Asks the person, in a prompt window of its own centered on the desktop, which saved login a page's new password belongs to, or to save a new one.</summary>
    public async ValueTask<LoginChoiceAnswer> AskAsync(LoginChoicePrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new LoginChoiceViewModel(prompt);
        var answer = await ShowAsync(request, () => new LoginChoiceWindow(request), cancellationToken).ConfigureAwait(false);

        return request.Chosen(answer);
    }

    /// <summary>Asks the person whether a sign-in frame of another site may be offered its own logins in a page, in a prompt window of its own.</summary>
    public ValueTask<ApprovalAnswer> AskAsync(FrameTrustPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var request = new FrameTrustViewModel(prompt);
        return ShowAsync(request, () => new FrameTrustWindow(request), cancellationToken);
    }

    /// <summary>Whether a prompt waits for the person's answer or is on its way to the screen, which no file dropped on the main window or system dialog goes ahead of.</summary>
    internal bool IsAsking => Volatile.Read(ref _screen.Queued) > 0 || _screen.Showing is { Request.IsAnswered: false };

    /// <summary>
    /// Brings the prompt on screen forward with nothing focused and no key pressing its allows, arming them again
    /// <see cref="PromptViewModel.ArmingDelay"/> later. Called on the UI thread, for the person's
    /// press of Show the prompt on Agents or in the notification, and nothing else.
    /// </summary>
    /// <returns>False when no prompt is on screen or it is already answered.</returns>
    internal bool BringForward()
    {
        UiThread.VerifyAccess();

        if (_screen.Showing is not { } showing || showing.Request.IsAnswered)
        {
            return false;
        }

        showing.Request.Disarm();
        showing.Window.BringForward();
        _ = ArmAsync(showing.Request, showing.Window, showing.Withdrawn);
        return true;
    }

    private async ValueTask<ApprovalAnswer> ShowAsync(
        PromptViewModel request,
        Func<PromptWindow> create,
        CancellationToken cancellationToken)
    {
        PromptWindow? window = null;
        RaisedNotice? raised = null;
        var started = _clock.GetTimestamp();
        var withdrawals = Withdrawals.Current;

        TimeSpan Remaining() => _answerWindow - _clock.GetElapsedTime(started);

        void TakeDown()
        {
            raised?.Remove();
            raised = null;

            var shown = window;
            window = null;

            if (ReferenceEquals(_screen.Showing?.Request, request))
            {
                _screen.Showing = null;
            }

            if (shown is not null)
            {
                _screen.Left = request.HadOthersBehind ? shown.Position : null;
            }

            shown?.Close();
        }

        using var withdrawal = cancellationToken.Register(() =>
        {
            request.Withdraw();
            OnUiThread(TakeDown);
        });

        using var countdown = _clock.CreateTimer(
            _ => UiThread.Post(() => request.Tick(Remaining())), null, _tick, _tick);

        void Recount(object? sender, EventArgs e) => UiThread.Post(() => request.Behind(_screen.Turns?.Waiting ?? 0));

        if (_screen.Turns is { } turns)
        {
            turns.Changed += Recount;
        }

        request.Vault = vault?.Invoke();
        Interlocked.Increment(ref _screen.Queued);

        UiThread.Post(() =>
        {
            // From here the screen's Showing says so; nothing before it on this thread reads the count.
            Interlocked.Decrement(ref _screen.Queued);

            // Withdrawn once requested: a token is marked before its callbacks run, so before the tokens linked below it are.
            if (request.IsAnswered || cancellationToken.IsCancellationRequested || withdrawals.Any(token => token.IsCancellationRequested))
            {
                return;
            }

            try
            {
                request.Tick(Remaining());
                request.Behind(_screen.Turns?.Waiting ?? 0);
                window = create();

                // The next of several opens where the last one was, so the person's eyes and pointer stay put.
                if (_screen.Left is { } left)
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Position = left;
                    _screen.Left = null;
                }

                // Before the prompt shows, because showing it can give keypaste the focus that decides whether this is in the background.
                var earned = notices?.Earned() == true;
                var shown = window;
                shown.Show();
                shown.Activated += (_, _) =>
                {
                    request.Disarm();
                    _ = ArmAsync(request, shown, cancellationToken);
                };
                shown.Deactivated += (_, _) => request.Disarm();
                _screen.Showing = new Showing(request, shown, cancellationToken);
                Shown?.Invoke(this, shown);
                _ = ArmAsync(request, shown, cancellationToken);

                if (earned)
                {
                    raised = notices!.Raise(() => _ = BringForward());
                }
            }
            catch (Exception ex)
            {
                // A prompt that cannot be shown is a failure to ask, and a failure to ask is a no.
                request.Fail();
                TakeDown();
                unexpected?.Invoke(ex, CrashSites.PromptSite);
            }
        });

        try
        {
            return await request.Answer.ConfigureAwait(false);
        }
        finally
        {
            if (_screen.Turns is { } waited)
            {
                waited.Changed -= Recount;
            }

            OnUiThread(TakeDown);
        }
    }

    /// <summary>Arms the prompt a second from now, unless it has been disarmed since or has not got focus, when its activation arms it a second after that.</summary>
    private async Task ArmAsync(PromptViewModel request, PromptWindow window, CancellationToken cancellationToken)
    {
        var arming = request.Arming;

        try
        {
            await Task.Delay(PromptViewModel.ArmingDelay, _clock, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        UiThread.Post(() =>
        {
            if (window.IsActive)
            {
                request.Arm(arming);
            }
        });
    }

    /// <summary>Disposes a prompt's model on the UI thread, after its window comes down, since disposing it tells the window.</summary>
    private static void DisposeOnUiThread(IDisposable model) => OnUiThread(model.Dispose);

    private static void OnUiThread(Action action)
    {
        if (UiThread.IsCurrent)
        {
            action();
        }
        else
        {
            UiThread.Post(action);
        }
    }

    /// <summary>The prompt on screen, its window, and the token that withdraws it.</summary>
    internal sealed record Showing(PromptViewModel Request, PromptWindow Window, CancellationToken Withdrawn);
}
