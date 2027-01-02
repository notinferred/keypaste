using System.Collections.Concurrent;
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
/// waits its turn in one line, at most <see cref="WaitingRequests.MaximumInLine"/> in all and
/// <see cref="WaitingRequests.MaximumPerAsker"/> for each asker, so a looping agent cannot pile cards up (THREATS.md T-11).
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

    /// <summary>Who every terminal's edit waits in the line as, so terminals together hold at most one asker's bound.</summary>
    internal const string TerminalEdits = "terminal\0edit";

    /// <summary>Who every paired browser waits in the line as, at its front, since a page waits on the answer.</summary>
    internal const string Browsers = "browser";

    private readonly IApprovalChannel _channel;
    private readonly TimeProvider _clock;

    /// <summary>What the window and the cooldown are measured on.</summary>
    internal TimeProvider Clock => _clock;

    /// <summary>The time, as every window and cooldown goes by.</summary>
    internal DateTimeOffset Now => _clock.GetUtcNow();
    private readonly PromptTurns _turns;
    private readonly ConcurrentDictionary<string, Refusal> _cooldowns = new(StringComparer.Ordinal);
    private volatile Asking? _asking;
    private bool _disposed;

    /// <summary>Builds a gate over one channel.</summary>
    /// <param name="channel">Where a human is asked.</param>
    /// <param name="clock">The clock the window and the cooldown are measured on.</param>
    /// <param name="limits">The window and the cooldown.</param>
    /// <param name="turns">The queue this gate shares with the other gates asking the same person, or null for one of its own.</param>
    /// <exception cref="ArgumentNullException">Any required argument is null.</exception>
    public ApprovalGate(IApprovalChannel channel, TimeProvider clock, ApprovalLimits limits, PromptTurns? turns = null)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(limits);

        _channel = channel;
        _clock = clock;
        Limits = limits;
        _turns = turns ?? new PromptTurns();
    }

    /// <summary>The window and cooldown in force.</summary>
    public ApprovalLimits Limits { get; }

    /// <summary>The cooldown key for one field of one entry, the same whether a credential request or a run asked for it.</summary>
    /// <param name="handle">The entry's <see cref="EntryHandle"/>.</param>
    /// <param name="field">The field.</param>
    /// <returns>The key.</returns>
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
            + $"try again in {CooldownLeft([AskedForMore])}, or {otherwise}";

    /// <summary>Why an agent's request was not put to the person, and when it can be asked again.</summary>
    /// <param name="cooldownKeys">What counts as "the same request".</param>
    /// <param name="what">What was refused.</param>
    /// <returns>The sentence, in keypaste's own words.</returns>
    internal string RefusedLately(IEnumerable<string> cooldownKeys, string what = "the same request") =>
        $"{what} was refused a moment ago and can be asked again in {CooldownLeft(cooldownKeys)}";

    private string CooldownLeft(IEnumerable<string> cooldownKeys) =>
        ApprovalLimits.Describe(Math.Max((int)Math.Ceiling(cooldownKeys.Max(CooldownLeft).TotalSeconds), 1));

    /// <summary>Asks a human about an agent's request, and answers for them when they cannot be asked.</summary>
    /// <param name="cooldownKeys">
    /// What counts as "the same request" after a refusal, which only the caller knows: one cooling under any of them is refused unasked, and
    /// a refusal cools all of them.
    /// </param>
    /// <param name="question">The request.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="asker">The agent asking, from <see cref="AskingAgent.Key"/>, whose request waits its turn; null takes the turn now or is busy.</param>
    /// <returns>The answer; an allow that lacks what was asked for, or gives more than was offered, is a refusal.</returns>
    /// <exception cref="ArgumentException">The request is about no key and no switch, so nobody could say what an answer does.</exception>
    public ValueTask<CardAnswer> AskAsync(IReadOnlyList<string> cooldownKeys, AgentQuestion question, CancellationToken cancellationToken, string? asker = null)
    {
        ArgumentNullException.ThrowIfNull(cooldownKeys);
        ArgumentNullException.ThrowIfNull(question);

        return question.Ask is { Keys.Count: 0, SwitchesOff.Count: 0 }
            ? throw new ArgumentException("a request about no key and no switch is never put to a person", nameof(question))
            : AskThroughAsync(cooldownKeys, token => AskedAsync(question, token), cancellationToken, asker: asker, question: question);
    }

    private async ValueTask<CardAnswer> AskedAsync(AgentQuestion question, CancellationToken cancellationToken) =>
        (await _channel.AskAsync(question, cancellationToken).ConfigureAwait(false)).For(question);

    /// <summary>Asks a human whether an agent is still their tool, under the same window and line as every other question.</summary>
    /// <param name="cooldownKey">What a window closed without an answer holds back for a minute, so the question isn't put up again at once.</param>
    /// <param name="question">The question.</param>
    /// <param name="asker">The agent asking, from <see cref="AskingAgent.Key"/>.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What they said, and where they said nothing, why.</returns>
    internal async ValueTask<(ToolAnswer Said, ApprovalAnswer Why)> AskAsync(string cooldownKey, ToolQuestion question, string asker, CancellationToken cancellationToken)
    {
        var said = ToolAnswer.Unanswered;
        var answer = await AskPlainlyAsync(
            [cooldownKey],
            async token =>
            {
                said = await _channel.AskAsync(question, token).ConfigureAwait(false);
                return said switch { ToolAnswer.Yes => ApprovalAnswer.ApprovedOnce, ToolAnswer.No => ApprovalAnswer.Denied, _ => ApprovalAnswer.Cancelled };
            },
            cancellationToken,
            asker: asker).ConfigureAwait(false);

        if (answer == ApprovalAnswer.Cancelled && !cancellationToken.IsCancellationRequested)
        {
            CoolDown(cooldownKey);
        }

        return (answer == ApprovalAnswer.ApprovedOnce ? ToolAnswer.Yes : answer == ApprovalAnswer.Denied && said == ToolAnswer.No ? ToolAnswer.No : ToolAnswer.Unanswered, answer);
    }

    /// <summary>Asks a human to allow a terminal's edit, under the same window and slot, cooling down unanswered requests too.</summary>
    /// <param name="cooldownKeys">Each identity under which a refusal holds the next edit back.</param>
    /// <param name="prompt">Reads what the human is shown, called only once its turn has come; null withdraws the request.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The answer, which allows nothing unless <see cref="ApprovalAnswers.Releases"/> says otherwise.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKeys"/> or <paramref name="prompt"/> is null.</exception>
    /// <remarks>Refuse busy or repeated terminal edits before reading the vault so the response cannot reveal its contents.</remarks>
    public ValueTask<ApprovalAnswer> AskAsync(
        IReadOnlyList<string> cooldownKeys,
        Func<TerminalEditPrompt?> prompt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cooldownKeys);
        ArgumentNullException.ThrowIfNull(prompt);

        TerminalEditPrompt? shown = null;
        return AskPlainlyAsync(cooldownKeys, token => _channel.AskAsync(shown!, token), cancellationToken, coolUnanswered: true, asker: TerminalEdits, edit: () => shown = prompt());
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
            [],
            async token =>
            {
                var said = await _channel.AskAsync(prompt, token).ConfigureAwait(false);
                name = said.Name;
                return said.Answer;
            },
            cancellationToken,
            asker: Browsers,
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
            [],
            async token =>
            {
                chosen = await _channel.AskAsync(prompt, token).ConfigureAwait(false);
                return chosen.Answer;
            },
            cancellationToken,
            asker: Browsers,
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
            [$"browser-frame\n{prompt.Pairing}\n{prompt.Top}\n{prompt.Frame}"],
            token => _channel.AskAsync(prompt, token),
            cancellationToken,
            coolUnanswered: true,
            asker: Browsers,
            front: true);
    }

    private async ValueTask<ApprovalAnswer> AskPlainlyAsync(
        IReadOnlyList<string> cooldownKeys,
        Func<CancellationToken, ValueTask<ApprovalAnswer>> ask,
        CancellationToken cancellationToken,
        bool coolUnanswered = false,
        string? asker = null,
        bool front = false,
        Func<TerminalEditPrompt?>? edit = null) =>
        (await AskThroughAsync(cooldownKeys, async token => new CardAnswer(await ask(token).ConfigureAwait(false)), cancellationToken, coolUnanswered, asker, front, edit: edit).ConfigureAwait(false)).Answer;

    private async ValueTask<CardAnswer> AskThroughAsync(
        IReadOnlyList<string> cooldownKeys,
        Func<CancellationToken, ValueTask<CardAnswer>> ask,
        CancellationToken cancellationToken,
        bool coolUnanswered = false,
        string? asker = null,
        bool front = false,
        AgentQuestion? question = null,
        Func<TerminalEditPrompt?>? edit = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var late = question is not null && asker is not null ? LateAsk.Current : null;
        var same = late is null ? null : late.Request + "\0" + question!.Same;
        var earlier = late?.First;
        var hasWaited = late?.HasWaited ?? false;

        if (late is not null)
        {
            (late.HasWaited, late.First) = (true, null);
        }

        if (late is { Finishes: false })
        {
            try
            {
                if (await AwaitsItsCardAsync(late, same!, cancellationToken).ConfigureAwait(false) is { } awaited)
                {
                    return new(awaited);
                }
            }
            catch (OperationCanceledException)
            {
                return new(ApprovalAnswer.Cancelled);
            }

            earlier = TakeOpen(late, same!, out var answered)?.First ?? earlier;

            if (answered is { } said && (said.Answer == ApprovalAnswer.Denied || !cooldownKeys.Any(InCooldown)))
            {
                return said;
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new(ApprovalAnswer.Cancelled);
        }

        if (cooldownKeys.Any(InCooldown))
        {
            return new(ApprovalAnswer.Cooldown);
        }

        // Nobody waits on this call, so its card is asked for beside it. Where nothing more can stay open, the call waits after all.
        if (late is { AgentWaits: false } && KeepOpen(question!, late, asker!, same, cooldownKeys, ask, earlier, isAskedForAgent: true) is { } unawaited)
        {
            if (IsSettledAlready(unawaited, late))
            {
                return new(ApprovalAnswer.SettingsChanged);
            }

            // Told as any place in the line is, so a reload meanwhile doesn't ask the person twice.
            LinePlaces.Told?.Invoke(0);
            _ = AskedForAgentAsync(unawaited, told: null, CancellationToken.None);

            if (!late.Finishes)
            {
                return new(ApprovalAnswer.AskedOnly);
            }

            late.Leave(unawaited);
            return await AnsweredLaterAsync(unawaited, cancellationToken).ConfigureAwait(false);
        }

        // Its card can outlast the agent's call, so the question is kept from the start and the call answered in time.
        if (late is { AgentWaits: true, Question: null } && (hasWaited || _turns.TakesMore(asker!)) && KeepOpen(question!, late, asker!, same, cooldownKeys, ask, earlier, isAskedForAgent: true, isCallWaiting: true) is { } queued)
        {
            return IsSettledAlready(queued, late) ? new(ApprovalAnswer.SettingsChanged) : await AskedInTimeAsync(queued, late, isShown: true, cancellationToken).ConfigureAwait(false);
        }

        // Every request but one that never waits joins the one line, up to its bounds; one that never waits takes the turn now or is busy.
        if (_turns.Join(asker, front) is not { } entry)
        {
            return new(ApprovalAnswer.Busy);
        }

        var inCall = Called(LateAsk.Current);
        using var live = question is null ? null : new LiveAsk(question, earlier ?? new FirstAsked(_clock.GetUtcNow(), Deadline.Starting(_clock, OpenQuestion.KeptFor)), cancellationToken);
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
                return await EndedEarlyAsync().ConfigureAwait(false);
            }

            // Asked again once its turn comes, since a person may have refused the same request while it waited.
            if (cooldownKeys.Any(InCooldown))
            {
                return new(ApprovalAnswer.Cooldown);
            }

            // The window starts on its turn, when its card is first shown, never while it waits.
            var deadline = earlier?.Card ?? Deadline.Starting(_clock, Limits.Window);
            var change = edit?.Invoke();

            if (edit is not null && change is null)
            {
                return new(ApprovalAnswer.Cancelled);
            }

            _asking = new Asking(question, change, deadline, entry);

            var outlook = new CardOutlook(question, () => late is not null && StaysOpen(asker!, earlier));
            live?.Shows(deadline, outlook);
            var answer = await AskOnceAsync(token => PromptTurns.AskingAbout(entry, () => CardOutlook.Asking(outlook, () => ask(token))), deadline, entry, late is null ? null : outlook, live?.Token ?? cancellationToken).ConfigureAwait(false);

            // Whichever came first decides it: what the person said, a changed setting, or the person putting it back.
            if (live?.TryEnd(EndedBy.Card) == false)
            {
                return await EndedEarlyAsync().ConfigureAwait(false);
            }

            if (answer.Answer == ApprovalAnswer.TimedOut && late is not null && KeepOpen(question!, late, asker!, same, cooldownKeys, ask, earlier) is { } open)
            {
                if (IsSettledAlready(open, late))
                {
                    return new(ApprovalAnswer.SettingsChanged);
                }

                if (!late.Finishes)
                {
                    return answer;
                }

                // The turn goes to the next request; the question goes on without it, and without the agent's call.
                Finished(entry);
                Uncalled(inCall);
                late.Leave(open);
                return await AnsweredLaterAsync(open, cancellationToken).ConfigureAwait(false);
            }

            // One the owner withdrew, by a lock or a reload, went unanswered by nobody's choice, so it holds nothing back.
            if (answer.Answer == ApprovalAnswer.Denied
                || (coolUnanswered && (answer.Answer == ApprovalAnswer.TimedOut || (answer.Answer == ApprovalAnswer.Cancelled && !Withdrawals.ByOwner))))
            {
                CoolDown(cooldownKeys, question);
            }

            return answer;
        }
        finally
        {
            Unwatch(live);
            Finished(entry);
            Uncalled(inCall);
        }

        async ValueTask<CardAnswer> EndedEarlyAsync()
        {
            if (cancellationToken.IsCancellationRequested || live is null or { By: EndedBy.Nothing or EndedBy.Card })
            {
                return new(ApprovalAnswer.Cancelled);
            }

            if (live.By == EndedBy.Settings)
            {
                return Settled(live, late);
            }

            // Put back by the person: the call waits on without its card, and the next request has the turn.
            Finished(entry);
            Uncalled(inCall);

            return late is null || KeepOpen(question!, late, asker!, same, cooldownKeys, ask, earlier ?? live.First, isCallWaiting: true) is not { } back ? new(ApprovalAnswer.TimedOut)
                : IsSettledAlready(back, late) ? new(ApprovalAnswer.SettingsChanged)
                : await AskedInTimeAsync(back, late, isShown: false, cancellationToken).ConfigureAwait(false);
        }
    }

    private LateAsk? Called(LateAsk? inCall)
    {
        if (inCall is not null)
        {
            lock (_openLock)
            {
                _inCall.Add(inCall);
            }
        }

        return inCall;
    }

    private void Uncalled(LateAsk? inCall)
    {
        if (inCall is not null)
        {
            lock (_openLock)
            {
                _inCall.Remove(inCall);
            }
        }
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
    /// <param name="cooldownKey">What counts as "the same request".</param>
    /// <returns><see langword="true"/> if a refusal is still in force.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKey"/> is null.</exception>
    /// <remarks>
    /// Public so the approver can consult it before releasing under a rule, so a person's explicit no
    /// outranks an Allow and a rule never resurrects it. <see cref="AskAsync(IReadOnlyList{string}, AgentQuestion, CancellationToken, string)"/> keeps its own check, so removing this one narrows nothing.
    /// </remarks>
    public bool IsInCooldown(string cooldownKey)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);

        return InCooldown(cooldownKey) && !IsToldItsRefusal(cooldownKey);
    }

    /// <summary>Holds the same request back as a person's refusal does, for one that was authorized and that keypaste then refused because asking again ends the same way.</summary>
    /// <param name="cooldownKey">What counts as "the same request".</param>
    internal void CoolDown(string cooldownKey) => CoolDown([cooldownKey], question: null);

    // Kept with what was refused, so a setting that lets that very request through ends it.
    private void CoolDown(IReadOnlyList<string> cooldownKeys, AgentQuestion? question)
    {
        Refusal refusal = new(Deadline.Starting(_clock, Limits.DenialCooldown), question);

        foreach (var cooldownKey in cooldownKeys)
        {
            _cooldowns[cooldownKey] = refusal;
        }

        // The setting may have changed between the answer and now.
        if (refusal.IsLifted)
        {
            Lift();
        }
    }

    private void Lift()
    {
        foreach (var lifted in _cooldowns.Where(held => held.Value.IsLifted))
        {
            _cooldowns.TryRemove(lifted);
        }
    }

    /// <summary>Ends every refusal whose key a rule change answers, so its request is decided again by the new rule.</summary>
    /// <param name="answered">Which keys the change answers.</param>
    internal void ClearCooldowns(Func<string, bool> answered)
    {
        foreach (var key in _cooldowns.Keys.Where(answered))
        {
            _cooldowns.TryRemove(key, out _);
        }
    }

    /// <summary>How long a refusal under this key still holds the same request back, or nothing when none does.</summary>
    /// <param name="cooldownKey">What counts as "the same request".</param>
    /// <returns>The time left, measured as <see cref="IsInCooldown"/> measures it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cooldownKey"/> is null.</exception>
    public TimeSpan CooldownLeft(string cooldownKey)
    {
        ArgumentNullException.ThrowIfNull(cooldownKey);

        return _cooldowns.TryGetValue(cooldownKey, out var refusal) ? refusal.Until.Standing(_clock) : TimeSpan.Zero;
    }

    /// <summary>
    /// Whether a refusal still stands, on whichever clock has run <em>least</em>.
    /// </summary>
    /// <remarks>
    /// The opposite of the rule a prompt's window uses, and deliberately. A window closes on whichever
    /// clock ran furthest, because both kinds of clock error should cost at most another prompt. A
    /// cooldown is a person's "no", so the failure to avoid is ending it early: a wall clock nudged
    /// forward, or a machine that suspended, must not become a way to ask the same question again.
    /// <see cref="Deadline"/> holds both readings so each side can pick its own direction.
    /// </remarks>
    private bool InCooldown(string cooldownKey)
    {
        if (!_cooldowns.TryGetValue(cooldownKey, out var refusal))
        {
            return false;
        }

        if (refusal.Until.StillInForce(_clock))
        {
            return true;
        }

        _cooldowns.TryRemove(cooldownKey, out _);
        return false;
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

    private sealed record Refusal(Deadline Until, AgentQuestion? Question)
    {
        internal bool IsLifted => Question?.Standing().As == StandsAs.GoesThrough;
    }

    private sealed record Asking(AgentQuestion? Question, TerminalEditPrompt? Edit, Deadline Window, PromptTurns.Entry Entry);
}
