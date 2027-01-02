using System.Globalization;
using Avalonia.Controls;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Messages.Requests;
using ToolQuestion = Keypaste.Core.Approval.ToolQuestion;

namespace Keypaste.Desktop.Prompts;

/// <summary>
/// Asks the person at this desktop, on a card in a window of its own, whether an agent may do what it asks,
/// whether a browser may pair, and whatever else waits for their answer.
/// </summary>
/// <remarks>
/// <para>
/// The gate owns the deadline, the cooldown and one prompt at a time; this only puts the prompt on
/// screen, counts down the gate's window on it and reports the answer. Anything but a press of an
/// allow is a denial: Deny, Escape, closing the window,
/// and every withdrawal, whether the gate's window ran out, the bridge hung up or the vault locked.
/// </para>
/// <para>
/// A withdrawal decides the answer where it happens, on whatever thread that is, and takes the
/// window down on the UI thread: at once when it is already there, as a lock and quitting are, and
/// posted otherwise. A click after that decides nothing. Nothing here waits for the UI thread, so a
/// dispatcher that has stopped cannot hold a request open past its denial.
/// </para>
/// </remarks>
/// <param name="clock">The clock the countdown runs on, and the arming delay on a screen of this channel's own.</param>
/// <param name="answerWindow">The gate's window, which the countdown shows.</param>
/// <param name="unexpected">Keeps a report of a window that could not be shown, at the site it names, or null.</param>
/// <param name="notices">What may also post a notification as a prompt appears, or null to post none.</param>
/// <param name="clipboard">Where a value the person types is pasted from, or null for none.</param>
/// <param name="screen">What this channel shares with the other open vaults' channels, or null for a screen of its own.</param>
/// <param name="vault">The vault's name each prompt shows, or null while it need not name one.</param>
/// <param name="generator">Opens the generator for a value a card asks for, or null where there is none.</param>
/// <param name="settings">What a card reaches beside its answers, or null where there is none.</param>
internal sealed class WindowApprovalChannel(
    TimeProvider clock,
    TimeSpan answerWindow,
    Action<Exception, string>? unexpected = null,
    RequestNotices? notices = null,
    Func<Clipboard.IAppClipboard>? clipboard = null,
    SharedPromptScreen? screen = null,
    Func<string?>? vault = null,
    CardGenerator? generator = null,
    CardSettings? settings = null) : IApprovalChannel
{
    private static readonly TimeSpan _tick = TimeSpan.FromSeconds(1);

    // The gate's window opens a moment before the card's countdown does, so a card withdrawn this close to its end ran out.
    private static readonly TimeSpan _expiryTolerance = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly TimeSpan _answerWindow = answerWindow;
    private readonly SharedPromptScreen _screen = screen ?? new SharedPromptScreen(clock);

    /// <summary>Raised on the UI thread once a prompt window, or a notice, is on screen.</summary>
    internal event EventHandler<Window>? Shown;

    public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);

        // Disposed in the finally below, on the UI thread, where the window it is bound to lives; CA2000 cannot see that handoff.
#pragma warning disable CA2000
        var request = new AgentCardViewModel(question, _clock, clipboard?.Invoke()) { Generator = generator, Settings = settings };
#pragma warning restore CA2000

        if (CardOutlook.Current is { } outlook)
        {
            outlook.CountsNoTime = !request.HasTimer;
            request.Began = () => outlook.IsBegun = true;
        }

        try
        {
            var answer = await ShowAsync(request, () => new AgentCardWindow(request), cancellationToken).ConfigureAwait(false);

            // Read once the person answered, as a value typed on a card that went away is nobody's.
            return answer == ApprovalAnswer.ApprovedOnce
                ? new CardAnswer(answer) { Picked = request.Picked?.Key, Value = request.Composed() }
                : new CardAnswer(answer);
        }
        finally
        {
            DisposeOnUiThread(request);
        }
    }

    /// <summary>Asks the person whether a tool is still theirs. The question is no call's, so it goes on once the request that raised it has ended.</summary>
    public async ValueTask<ToolAnswer> AskAsync(ToolQuestion question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);

        var request = new ToolQuestionViewModel(question);
        return ToolQuestionViewModel.Said(await ShowAsync(request, () => new ToolQuestionWindow(request), cancellationToken, followsCall: false).ConfigureAwait(false));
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

    private async ValueTask<ApprovalAnswer> ShowAsync(
        PromptViewModel request,
        Func<PromptWindow> create,
        CancellationToken cancellationToken,
        bool followsCall = true)
    {
        PromptWindow? window = null;
        RaisedNotice? raised = null;
        var started = _clock.GetTimestamp();
        var asked = _clock.GetLocalNow();
        var outlook = CardOutlook.Current;
        var answerWithin = outlook?.Window ?? _answerWindow;

        // A card no call waits on doesn't follow the agent's own call, which is over before it.
        var withdrawals = followsCall && outlook?.FollowsCall != false ? Withdrawals.Current : [];
        var entry = PromptTurns.Asking;
        var held = false;

        TimeSpan Remaining() => answerWithin - _clock.GetElapsedTime(started);

        void TakeDown()
        {
            raised?.Remove();
            raised = null;

            var shown = window;
            window = null;
            _screen.Forget(request);
            shown?.Close();
        }

        // An end nobody chose, its asker gone or its time run out on a question that ends with it, leaves the card up
        // saying so until the person dismisses it; a lock or a reload takes it down with the vault.
        void Expire()
        {
            if (window is null)
            {
                // Never shown: nothing to say expired, so nothing is held.
                if (entry is not null && _screen.Turns is { } line)
                {
                    line.Dismiss(entry);
                }

                return;
            }

            if (request.IsExpired)
            {
                return;
            }

            // A lock can empty the line between the card being held and this.
            if (entry is not null && _screen.Turns?.PlaceOf(entry).Place == 0)
            {
                TakeDown();
                return;
            }

            held = true;
            raised?.Remove();
            raised = null;
            var waited = (int)Math.Round(Math.Min(_clock.GetElapsedTime(started).TotalSeconds, answerWithin.TotalSeconds));
            request.Expire(string.Create(CultureInfo.InvariantCulture, $"Asked {asked:HH:mm} \u00b7 no answer in {waited} s"));
            request.Dismiss = () =>
            {
                request.Dismiss = null;

                if (entry is not null && _screen.Turns is { } line)
                {
                    line.Dismiss(entry);
                }

                TakeDown();
            };
        }

        // The gate also withdraws a card the person answered, once it has the answer, which changes nothing here.
        using var withdrawal = cancellationToken.Register(() =>
        {
            if (request.IsAnswered)
            {
                return;
            }

            // Expired: its time ran out, or whoever asked gave up. Any other withdrawal, a lock, a reload or a quit, is the owner's.
            // One whose time ran out and whose question stays open steps aside into the list instead, since nothing has ended.
            var gaveUp = withdrawals.Any(token => token.IsCancellationRequested);
            var expired = !Withdrawals.ByOwner && (gaveUp || (Remaining() <= _expiryTolerance && outlook?.StaysOpen != true));

            if (expired && !request.StaysOnceEnded)
            {
                expired = false;
            }

            if (expired && entry is not null && _screen.Turns is { } line)
            {
                expired = line.Hold(entry);
            }

            request.WasWithdrawn = true;

            // Before the answer, so the card is held before anything waiting on the answer takes it down.
            OnUiThread(expired ? Expire : TakeDown);
            request.Withdraw();
        });

        using var countdown = _clock.CreateTimer(
            _ => UiThread.Post(() => request.Tick(Remaining())), null, _tick, _tick);

        request.Vault = vault?.Invoke();

        if (outlook?.LastAnswer is { } earlier)
        {
            request.AnsweredBefore(WaitingWords.Answered(earlier, _clock.GetUtcNow()));
        }

        if (outlook is { Question.Ask: { } asks } && (outlook.Reopened is not null || outlook.AgentAsksAgain))
        {
            request.NobodyWaits(
                outlook.Reopened is { } again ? WaitingWords.Asked(again, _clock.GetUtcNow()) : string.Empty,
                WaitingWords.Afterwards(asks, Keypaste.Core.Agents.AskWords.AgentInSentence(asks), outlook.AgentAsksAgain));
        }

        request.AnswerKeys = _screen.LeavesKeyboard() ? _screen.AnswerKeys() : null;
        Interlocked.Increment(ref _screen.Queued);

        UiThread.Post(() =>
        {
            // From here the screen's cards say so; nothing before it on this thread reads the count.
            Interlocked.Decrement(ref _screen.Queued);

            // Withdrawn once requested: a token is marked before its callbacks run, so before the tokens linked below it are.
            if (request.IsAnswered || cancellationToken.IsCancellationRequested || withdrawals.Any(token => token.IsCancellationRequested))
            {
                return;
            }

            try
            {
                request.Tick(Remaining());
                var leaves = _screen.LeavesKeyboard();
                window = leaves ? _screen.Keyboard.Create(create) : create();
                window.LeavesKeyboard = leaves;

                // Before the card shows, because showing it can give keypaste the focus that decides whether this is in the background.
                var earned = notices?.Earned() == true;
                var shown = window;
                shown.Activated += (_, _) =>
                {
                    request.Disarm();
                    _ = _screen.ArmAsync(request, shown, cancellationToken);
                };
                shown.Deactivated += (_, _) => request.Disarm();
                _screen.Add(new Showing(request, shown, entry, cancellationToken) { IsAskedFor = outlook?.Reopened is not null });
                Shown?.Invoke(this, shown);

                if (earned)
                {
                    raised = notices!.Raise(() => _ = _screen.BringForward());
                }
            }
            catch (Exception ex)
            {
                // A card that cannot be shown is a failure to ask, and a failure to ask is a no.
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
            // A held card stays until it is dismissed; any other comes down once answered.
            if (!held)
            {
                OnUiThread(() =>
                {
                    if (!held)
                    {
                        TakeDown();
                    }
                });
            }
        }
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

    /// <summary>A card, its window, the token that withdraws it, and its place in the waiting line, or null for one shown as it comes.</summary>
    internal sealed record Showing(PromptViewModel Request, PromptWindow Window, PromptTurns.Entry? Entry, CancellationToken Withdrawn)
    {
        /// <summary>Whether the person asked for it themselves, from the list, and it hasn't been shown for that yet.</summary>
        internal bool IsAskedFor { get; set; }
    }
}
