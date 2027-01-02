using Keypaste.Core.Agents;

using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>The agent's request in front of a person, as a list shows it.</summary>
/// <param name="Ask">What the person is being asked.</param>
/// <param name="Remaining">How long is left before the gate answers for them.</param>
public sealed record WaitingRequest(AgentAsk Ask, TimeSpan Remaining);

/// <summary>A terminal's edit in front of a person, as a list shows it.</summary>
/// <param name="Prompt">What the person is being shown.</param>
/// <param name="Remaining">How long is left before the gate answers for them.</param>
public sealed record WaitingEdit(TerminalEditPrompt Prompt, TimeSpan Remaining);

/// <summary>
/// Puts one request in front of a human, enforces the deadline, and denies everything else.
/// </summary>
/// <remarks>
/// <para>
/// The gate exists so that no channel has to be trusted with the rules. A channel that forgets its
/// own timeout, throws, answers twice, or answers late cannot turn any of those into a release: the
/// deadline is measured here, and anything that is not a clean <see cref="ApprovalAnswer.ApprovedOnce"/>
/// arriving inside the window, or while the person is still answering a card that waits for them, is a denial
/// (docs/security-model.md laws 2 and 7).
/// </para>
/// <para>
/// <b>One request in front of a human at a time.</b> The MCP SDK dispatches tool calls
/// concurrently — measured, and pinned by <c>ServerToolsTests.TwoToolCalls_RunAtTheSameTime</c> —
/// so without this two agents, or one agent twice, really can race two prompts onto one screen. Every request
/// waits its turn in one line, at most <see cref="ApprovalLimits.MostWaiting"/> in all.
/// </para>
/// <para>
/// <b>A request has one answer.</b> While it waits, the same one of its agent's window joins it. Its allow is used once, and then it is
/// over, so the same one again is a new request. What the person denies or leaves waits without a card after a while (<see cref="AskHistory"/>, THREATS.md T-11).
/// </para>
/// <para>
/// <b>Nothing here throws for an answer it does not like.</b> Cancellation comes back as
/// <see cref="ApprovalAnswer.Cancelled"/> and a channel's exception as
/// <see cref="ApprovalAnswer.Failed"/>, because the caller has to write an audit line for every one
/// of them before it answers the agent, and an exception is the shape most likely to skip that.
/// </para>
/// </remarks>
public sealed partial class ApprovalGate : IDisposable
{
    /// <summary>The one cooldown every edit from a terminal shares (THREATS.md T-11).</summary>
    internal const string AskedForMore = "access";

    private readonly IApprovalChannel _channel;
    private readonly TimeProvider _clock;

    /// <summary>What the window and the cooldown are measured on.</summary>
    internal TimeProvider Clock => _clock;

    /// <summary>The time, as every window and cooldown goes by.</summary>
    internal DateTimeOffset Now => _clock.GetUtcNow();
    private readonly PromptTurns _turns;
    private readonly AskHistory _history;
    private volatile Asking? _asking;
    private bool _disposed;

    /// <summary>Builds a gate over one channel, with a line of its own.</summary>
    /// <param name="channel">Where a human is asked.</param>
    /// <param name="clock">The clock every window and refusal is measured on.</param>
    /// <param name="limits">How long and how often requests may ask.</param>
    /// <exception cref="ArgumentNullException">Any argument is null.</exception>
    public ApprovalGate(IApprovalChannel channel, TimeProvider clock, ApprovalLimits limits)
        : this(channel, clock, new PromptTurns { Limits = limits ?? throw new ArgumentNullException(nameof(limits)) })
    {
    }

    /// <summary>Builds a gate over one channel.</summary>
    /// <param name="channel">Where a human is asked.</param>
    /// <param name="clock">The clock every window and refusal is measured on.</param>
    /// <param name="turns">The line this gate shares with the other gates asking the same person, whose limits it goes by.</param>
    /// <exception cref="ArgumentNullException">Any argument is null.</exception>
    public ApprovalGate(IApprovalChannel channel, TimeProvider clock, PromptTurns turns)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(turns);

        _channel = channel;
        _clock = clock;
        _turns = turns;
        _history = new AskHistory(clock, () => turns.Limits);
    }

    /// <summary>The limits in force for a new request.</summary>
    public ApprovalLimits Limits => _turns.Limits;

    /// <summary>What a refusal of a request holds back: the same use in the same window, whatever its reason or the value it supplies.</summary>
    /// <param name="window">The window that asks, from <see cref="AskingAgent.Window"/>.</param>
    /// <param name="action">What it does.</param>
    /// <param name="about">What it is about, where it goes and the command it runs.</param>
    /// <returns>The key.</returns>
    internal static string UseOf(string window, string action, params IEnumerable<string> about) => string.Join('\n', [window, action, .. about]);

    /// <summary>One field of one entry, as <see cref="UseOf"/> names it.</summary>
    /// <param name="handle">The entry's <see cref="EntryHandle"/>.</param>
    /// <param name="field">The field.</param>
    /// <returns>Its name there.</returns>
    internal static string FieldKey(string handle, RequestSubject field) => $"{handle}|{field.Key}";

    /// <summary>How many requests wait for the person in the line this gate asks through, every vault's that shares it.</summary>
    public int InLine => _turns.Requests;

    /// <summary>The agent's request a person is being asked about now, or null when there is none.</summary>
    public WaitingRequest? Waiting =>
        _asking is { Question: { } question } asking ? new WaitingRequest(question.Ask, asking.Window.Remaining(_clock)) : null;

    /// <summary>The terminal's edit a person is being asked about now, or null.</summary>
    public WaitingEdit? WaitingEdit =>
        _asking is { Edit: { } edit } asking ? new WaitingEdit(edit, asking.Window.Remaining(_clock)) : null;

    /// <summary>Why a terminal's edit was not put to the person, and when it can be asked again.</summary>
    /// <param name="otherwise">What the person can do instead, said after "or".</param>
    /// <returns>The sentence.</returns>
    internal string CoolingDown(string otherwise) =>
        "a request from a terminal to change the vault was refused or went unanswered a moment ago, so this one was not put to the person; "
            + $"try again in {LeftOf(AskedForMore)}, or {otherwise}";

    /// <summary>Why an agent's request was not put to the person, and when it can be asked again.</summary>
    /// <param name="use">What counts as "the same request".</param>
    /// <param name="what">What was refused.</param>
    /// <returns>The sentence, in keypaste's own words.</returns>
    internal string RefusedLately(string use, string what = "the same request") =>
        _history.HeldFor(use) > TimeSpan.FromDays(1) ? $"{what} was refused and can't be asked again until keypaste has been locked"
            : $"{what} was refused a moment ago and can be asked again in {LeftOf(use)}";

    private string LeftOf(string use) => ApprovalLimits.Describe(Math.Max((int)Math.Ceiling(_history.HeldFor(use).TotalSeconds), 1));

    /// <summary>Asks a human about an agent's request, and answers for them when they cannot be asked.</summary>
    /// <param name="use">What counts as "the same request" after a refusal, which only the caller knows, from <see cref="UseOf"/>.</param>
    /// <param name="question">The request.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="waits">Whether the request waits its turn; one that doesn't takes the turn now or is busy.</param>
    /// <returns>The answer; an allow that lacks what was asked for, or gives more than was offered, is a refusal.</returns>
    /// <exception cref="ArgumentException">The request is about no key and no switch, so nobody could say what an answer does.</exception>
    public ValueTask<CardAnswer> AskAsync(string use, AgentQuestion question, CancellationToken cancellationToken, bool waits = true)
    {
        ArgumentNullException.ThrowIfNull(use);
        ArgumentNullException.ThrowIfNull(question);
        ObjectDisposedException.ThrowIf(_disposed, this);

        return question.Ask is { Keys.Count: 0, SwitchesOff.Count: 0 }
            ? throw new ArgumentException("a request about no key and no switch is never put to a person", nameof(question))
            : KeepsUnanswered && LateAsk.Current is { } late ? AskListedAsync(use, question, late, cancellationToken)
            : AskThroughAsync(use, token => AskedAsync(question, token), cancellationToken, waits: waits, question: question);
    }

    private async ValueTask<CardAnswer> AskedAsync(AgentQuestion question, CancellationToken cancellationToken) =>
        (await _channel.AskAsync(question, cancellationToken).ConfigureAwait(false)).For(question);

    /// <summary>Asks a human whether an agent is still their tool, under the same window and line as every other question.</summary>
    /// <param name="use">What a window closed without an answer holds back for a minute, so the question isn't put up again at once.</param>
    /// <param name="question">The question.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What they said, and where they said nothing, why.</returns>
    internal async ValueTask<(ToolAnswer Said, ApprovalAnswer Why)> AskAsync(string use, ToolQuestion question, CancellationToken cancellationToken)
    {
        var said = ToolAnswer.Unanswered;
        var answer = await AskPlainlyAsync(
            use,
            async token =>
            {
                said = await _channel.AskAsync(question, token).ConfigureAwait(false);
                return said switch { ToolAnswer.Yes => ApprovalAnswer.ApprovedOnce, ToolAnswer.No => ApprovalAnswer.Denied, _ => ApprovalAnswer.Cancelled };
            },
            cancellationToken).ConfigureAwait(false);

        if (answer == ApprovalAnswer.Cancelled && !cancellationToken.IsCancellationRequested)
        {
            CoolDown(use);
        }

        return (answer == ApprovalAnswer.ApprovedOnce ? ToolAnswer.Yes : answer == ApprovalAnswer.Denied && said == ToolAnswer.No ? ToolAnswer.No : ToolAnswer.Unanswered, answer);
    }

    /// <summary>Asks a human to allow a terminal's edit, under the same window and slot, cooling down unanswered requests too.</summary>
    /// <param name="use">What a refusal holds back.</param>
    /// <param name="prompt">Reads what the human is shown, called only once its turn has come; null withdraws the request.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, which allows nothing unless <see cref="ApprovalAnswers.Releases"/> says otherwise.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="use"/> or <paramref name="prompt"/> is null.</exception>
    /// <remarks>Refuse busy or repeated terminal edits before reading the vault so the response cannot reveal its contents.</remarks>
    public ValueTask<ApprovalAnswer> AskAsync(
        string use,
        Func<TerminalEditPrompt?> prompt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(use);
        ArgumentNullException.ThrowIfNull(prompt);

        TerminalEditPrompt? shown = null;
        return AskPlainlyAsync(use, token => _channel.AskAsync(shown!, token), cancellationToken, coolUnanswered: true, edit: () => shown = prompt());
    }

    /// <summary>Asks a human to pair a browser whose code they compare, under the same window and slot as every other question.</summary>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, and the name the human gave the pairing only when it allows it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="prompt"/> is null.</exception>
    /// <remarks>
    /// No cooldown here: <see cref="Ownership.OwnerPairings"/> holds every request to pair back after a refusal, whichever
    /// browser it claims, since any program can claim any of them.
    /// </remarks>
    public async ValueTask<PairingAnswer> AskAsync(PairingPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        string? name = null;
        var answer = await AskPlainlyAsync(
            use: null,
            async token =>
            {
                var said = await _channel.AskAsync(prompt, token).ConfigureAwait(false);
                name = said.Name;
                return said.Answer;
            },
            cancellationToken,
            front: true).ConfigureAwait(false);

        return answer == ApprovalAnswer.ApprovedOnce && name is not null && prompt.NameProblem(name) is null
            ? new PairingAnswer(answer, name)
            : new PairingAnswer(answer == ApprovalAnswer.ApprovedOnce ? ApprovalAnswer.Denied : answer, null);
    }

    /// <summary>Asks a human which saved login a page's new password belongs to, under the same window and slot as every other question.</summary>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, naming a login only when it is one the prompt offered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="prompt"/> is null.</exception>
    /// <remarks>No cooldown here: <see cref="Ownership.OwnerPairings"/> limits a pairing's proposals in rate (THREATS.md T-68).</remarks>
    public async ValueTask<LoginChoiceAnswer> AskAsync(LoginChoicePrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var chosen = LoginChoiceAnswer.NoChannel;
        var answer = await AskPlainlyAsync(
            use: null,
            async token =>
            {
                chosen = await _channel.AskAsync(prompt, token).ConfigureAwait(false);
                return chosen.Answer;
            },
            cancellationToken,
            front: true).ConfigureAwait(false);

        var offered = chosen.Action switch
        {
            LoginChoiceAction.Update => prompt.Logins.Any(login => string.Equals(login.Uuid, chosen.Uuid, StringComparison.OrdinalIgnoreCase)),
            LoginChoiceAction.SaveNew => true,
            _ => false,
        };

        return answer == ApprovalAnswer.ApprovedOnce && offered
            ? chosen with { Answer = answer }
            : new LoginChoiceAnswer(answer == ApprovalAnswer.ApprovedOnce ? ApprovalAnswer.Denied : answer, LoginChoiceAction.None, null);
    }

    /// <summary>Asks a human whether a paired browser may be offered a sign-in frame's own logins in another site's page, under the same window and slot as every other question.</summary>
    /// <param name="prompt">What the human is shown.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer; only <see cref="ApprovalAnswer.ApprovedOnce"/> trusts the frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="prompt"/> is null.</exception>
    /// <remarks>A refusal, or no answer, holds the same question back as an agent's request is, so a page cannot keep it in front of the person (THREATS.md T-11).</remarks>
    public ValueTask<ApprovalAnswer> AskAsync(FrameTrustPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        return AskPlainlyAsync(
            $"browser-frame\n{prompt.Pairing}\n{prompt.Top}\n{prompt.Frame}",
            token => _channel.AskAsync(prompt, token),
            cancellationToken,
            coolUnanswered: true,
            front: true);
    }

    private async ValueTask<ApprovalAnswer> AskPlainlyAsync(
        string? use,
        Func<CancellationToken, ValueTask<ApprovalAnswer>> ask,
        CancellationToken cancellationToken,
        bool coolUnanswered = false,
        bool front = false,
        Func<TerminalEditPrompt?>? edit = null) =>
        (await AskThroughAsync(use, async token => new CardAnswer(await ask(token).ConfigureAwait(false)), cancellationToken, coolUnanswered, front: front, edit: edit).ConfigureAwait(false)).Answer;

    // A question that ends with its card: one that is no agent's, or an agent's where no list keeps it.
    private async ValueTask<CardAnswer> AskThroughAsync(
        string? use,
        Func<CancellationToken, ValueTask<CardAnswer>> ask,
        CancellationToken cancellationToken,
        bool coolUnanswered = false,
        bool waits = true,
        bool front = false,
        AgentQuestion? question = null,
        Func<TerminalEditPrompt?>? edit = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var late = question is null ? null : LateAsk.Current;
        var cardLeft = late?.Card;

        if (late is not null)
        {
            late.Card = null;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new(ApprovalAnswer.Cancelled);
        }

        if (IsHeldBack())
        {
            return new(ApprovalAnswer.Cooldown);
        }

        // A browser asks under a pairing the person made or is making, so it is as well known as a tool they connected.
        if (_turns.Join(waits, front, isRecognized: front || question?.IsRecognized == true, isTerminal: edit is not null) is not { } entry)
        {
            return new(ApprovalAnswer.Busy);
        }

        using var live = question is null ? null : new LiveAsk(question, cancellationToken);
        Watch(live);

        try
        {
            if (live is not null && question!.Standing().As != StandsAs.Asked && live.TryEnd(EndedBy.Settings))
            {
                return Settled(live, late);
            }

            try
            {
                await _turns.TurnAsync(entry, live?.Token ?? cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return EndedEarly();
            }

            // Asked again once its turn comes, since a person may have refused the same request while it waited.
            if (IsHeldBack())
            {
                return new(ApprovalAnswer.Cooldown);
            }

            // The window starts on its turn, when its card is first shown, never while it waits.
            var window = question is null ? ApprovalLimits.Default.Window : Limits.Window;
            var deadline = cardLeft ?? Deadline.Starting(_clock, window);
            var change = edit?.Invoke();

            if (edit is not null && change is null)
            {
                return new(ApprovalAnswer.Cancelled);
            }

            _asking = new Asking(question, change, deadline, entry);

            var outlook = new CardOutlook(question, () => false) { Window = window, LastAnswer = use is null ? null : _history.LastAnswer(use) };
            live?.Shows(deadline, outlook);
            var answer = await AskOnceAsync(token => PromptTurns.AskingAbout(entry, () => CardOutlook.Asking(outlook, () => ask(token))), deadline, entry, card: null, live?.Token ?? cancellationToken).ConfigureAwait(false);

            // Whichever came first decides it: what the person said or a changed setting.
            if (live?.TryEnd(EndedBy.Card) == false)
            {
                return EndedEarly();
            }

            if (use is null)
            {
                return answer;
            }

            // One the owner withdrew, by a lock or a reload, went unanswered by nobody's choice, so it holds nothing back.
            if (question is not null && answer.Answer == ApprovalAnswer.Denied)
            {
                _history.Denied(use, question);
                _history.Lift();
            }
            else if (answer.Allows && question is not null)
            {
                _history.Allowed(use);
            }
            else if (answer.Allows)
            {
                _history.Lift(use);
            }
            else if (answer.Answer == ApprovalAnswer.Denied
                || (coolUnanswered && (answer.Answer == ApprovalAnswer.TimedOut || (answer.Answer == ApprovalAnswer.Cancelled && !Withdrawals.ByOwner))))
            {
                _history.HoldBack(use);
            }

            return answer;
        }
        finally
        {
            Unwatch(live);
            Finished(entry);
        }

        bool IsHeldBack() => use is not null && _history.HoldsBack(use);

        CardAnswer EndedEarly() =>
            !cancellationToken.IsCancellationRequested && live?.By == EndedBy.Settings ? Settled(live, late) : new(ApprovalAnswer.Cancelled);
    }

    private void Finished(PromptTurns.Entry entry)
    {
        if (_asking is { } asking && ReferenceEquals(asking.Entry, entry))
        {
            _asking = null;
        }

        _turns.Finish(entry);
    }

    private async ValueTask<CardAnswer> AskOnceAsync(
        Func<CancellationToken, ValueTask<CardAnswer>> ask,
        Deadline deadline,
        PromptTurns.Entry entry,
        CardOutlook? card,
        CancellationToken cancellationToken)
    {
        using var withdraw = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // The window opens before the person is asked, so time spent putting the prompt up counts
        // against it rather than starting a fresh window once the prompt is showing.
        var window = WindowAsync();

        // Without a list to step aside into, a card ends with its time.
        async Task WindowAsync()
        {
            await Task.Delay(deadline.Remaining(_clock), _clock, withdraw.Token).ConfigureAwait(false);

            if (card is not null && KeepsUnanswered)
            {
                await _turns.MayStepAsideAsync(entry, card, withdraw.Token).ConfigureAwait(false);
            }
        }

        Task<CardAnswer> asking;

        try
        {
            // Separately from SettleAsync, because a channel can throw before it ever returns a
            // task — a missing dialog binary is exactly that shape — and an exception thrown
            // synchronously here would leave the gate entirely rather than becoming a denial.
            asking = ask(withdraw.Token).AsTask();
        }
        catch (OperationCanceledException)
        {
            await withdraw.CancelAsync().ConfigureAwait(false);
            return new(ApprovalAnswer.Cancelled);
        }
        catch (Exception)
        {
            await withdraw.CancelAsync().ConfigureAwait(false);
            return new(ApprovalAnswer.Failed);
        }

        var first = await Task.WhenAny(asking, window).ConfigureAwait(false);

        // Withdraw either way. When the channel answered first this only stops the window's timer;
        // when the window closed first it takes the prompt off the screen, and the gate then waits
        // for the channel to acknowledge — returning while a dialog is still up is how a human
        // approves a request nobody is waiting for any more.
        await withdraw.CancelAsync().ConfigureAwait(false);

        var settled = await SettleAsync(asking, cancellationToken).ConfigureAwait(false);

        // Both rules here rather than per branch, so no future branch can miss one. A yes after the
        // window closed is a no; a yes for an abandoned request is a no, because it would seed a
        // release the agent's own retry then gets without a human seeing the second request.
        if (cancellationToken.IsCancellationRequested)
        {
            return new(ApprovalAnswer.Cancelled);
        }

        if (first != asking)
        {
            return new(ApprovalAnswer.TimedOut);
        }

        // The window's timer stops while the machine sleeps, so the deadline is read on both clocks too; a late no stays a no.
        var isTimed = !KeepsUnanswered || card is not ({ IsBegun: true } or { CountsNoTime: true });
        return settled.Allows && isTimed && deadline.HasExpired(_clock) ? new(ApprovalAnswer.TimedOut) : settled;
    }

    private static async ValueTask<CardAnswer> SettleAsync(
        Task<CardAnswer> asking,
        CancellationToken cancellationToken)
    {
        try
        {
            return await asking.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new(cancellationToken.IsCancellationRequested ? ApprovalAnswer.Cancelled : ApprovalAnswer.TimedOut);
        }
        catch (Exception)
        {
            // A channel spawns processes and reads terminals. Anything it can throw has to become
            // a denial here rather than an exception out of a tool call (docs/security-model.md law 7).
            return new(ApprovalAnswer.Failed);
        }
    }

    /// <summary>Whether the same request was refused recently enough that asking again is refused.</summary>
    /// <param name="use">What counts as "the same request".</param>
    /// <returns><see langword="true"/> if a refusal is still in force.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="use"/> is null.</exception>
    /// <remarks>
    /// Public so the approver can consult it before releasing under a rule, so a person's explicit no
    /// outranks an Allow and a rule never resurrects it. <see cref="AskAsync(string, AgentQuestion, CancellationToken, bool)"/> keeps its own check, so removing this one narrows nothing.
    /// </remarks>
    public bool IsInCooldown(string use)
    {
        ArgumentNullException.ThrowIfNull(use);

        return _history.HoldsBack(use) && !IsToldItsRefusal(use);
    }

    /// <summary>Holds the same request back for a minute, for one that was authorized and that keypaste then refused because asking again ends the same way.</summary>
    /// <param name="use">What counts as "the same request".</param>
    internal void CoolDown(string use) => _history.HoldBack(use);

    /// <summary>Ends every refusal a rule change answers, so its request is decided again by the new rule.</summary>
    /// <param name="answered">Which the change answers.</param>
    internal void ClearCooldowns(Func<string, bool> answered) => _history.Forget(answered);

    /// <summary>How long a refusal still holds the same request back, or nothing when none does.</summary>
    /// <param name="use">What counts as "the same request".</param>
    /// <returns>The time left, measured as <see cref="IsInCooldown"/> measures it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="use"/> is null.</exception>
    public TimeSpan CooldownLeft(string use)
    {
        ArgumentNullException.ThrowIfNull(use);

        return _history.HeldFor(use);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        EndAllOpen();
    }

    private sealed record Asking(AgentQuestion? Question, TerminalEditPrompt? Edit, Deadline Window, PromptTurns.Entry Entry);
}
