using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>The questions nobody answered in time, kept for the person to open again.</summary>
public sealed partial class ApprovalGate
{
    /// <summary>The most questions kept open at once, and by one asker, as the line of cards bounds them.</summary>
    internal const int MaximumOpen = 12;

    internal const int MaximumOpenPerAsker = 3;

    private readonly Lock _openLock = new();
    private readonly List<OpenQuestion> _open = [];
    private readonly List<LateAsk> _inCall = [];

    /// <summary>Raised when <see cref="Open"/> changes, on whichever thread changed it.</summary>
    public event EventHandler? OpenChanged;

    /// <summary>
    /// Whether an unanswered question stays open: set by an owner that lists <see cref="Open"/> and can open one again. Without
    /// such a list a question ends with its card, since nobody could reach it.
    /// </summary>
    public bool KeepsUnanswered { get; set; }

    /// <summary>The questions still waiting for the person, the oldest first; one past its time is gone from it before the timer that ends it runs.</summary>
    public IReadOnlyList<OpenQuestion> Open
    {
        get
        {
            lock (_openLock)
            {
                return [.. _open.Where(question => !question.IsAskedForAgent && !question.Answered.Task.IsCompleted && !question.Ended.IsCancellationRequested && !question.HasExpired(_clock))];
            }
        }
    }

    /// <summary>Shows a question's card again, at the front of the line and under the usual window. Unanswered again, it stays open.</summary>
    /// <param name="question">One of <see cref="Open"/>.</param>
    /// <param name="cancellationToken">Takes the card away again; the question stays open.</param>
    /// <returns>Whether the person answered it.</returns>
    public async ValueTask<bool> ReopenAsync(OpenQuestion question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        ObjectDisposedException.ThrowIf(_disposed, this);

        return await ShownAsync(question, isByPerson: true, told: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The request whose card an agent's own call waits on now, when it is the same as <paramref name="request"/>; null when there is none.</summary>
    /// <param name="connectionId">Who asks, as <see cref="LateAsk.ConnectionId"/> tells it.</param>
    /// <param name="request">What tells an identical request.</param>
    internal LateAsk? AskedInCall(string connectionId, string request)
    {
        lock (_openLock)
        {
            return _inCall.Find(asked => asked.ConnectionId == connectionId && asked.Request == request);
        }
    }

    /// <summary>Waits for the card a question already has, or has it take its turn again as any request does, so one request never has two.</summary>
    internal async ValueTask JoinAsync(OpenQuestion question, CancellationToken cancellationToken)
    {
        var call = Deadline.Starting(_clock, Limits.Window);

        if (question.Showing is { } showing)
        {
            await InTheCallAsync(showing, call, cancellationToken).ConfigureAwait(false);
            return;
        }

        question.IsAskedForAgent = true;
        OpenChanged?.Invoke(this, EventArgs.Empty);
#pragma warning disable CA2000 // Outlives this call with the card, and holds no timer.
        var stop = new CancellationTokenSource();
#pragma warning restore CA2000

        await using (cancellationToken.Register(stop.Cancel).ConfigureAwait(false))
        {
            await InTheCallAsync(AskedForAgentAsync(question, LinePlaces.Told, stop.Token), call, cancellationToken).ConfigureAwait(false);
        }
    }

    // Tools end a call on their own after a while, often a minute, so one is answered before that, however long the person takes.
    private async ValueTask<bool> InTheCallAsync(Task answered, Deadline call, CancellationToken cancellationToken)
    {
        try
        {
            await answered.WaitAsync(call.Remaining(_clock), _clock, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    // Its card has its own window once it is up, though the call may have been answered by then.
    private async ValueTask<CardAnswer> AskedInTimeAsync(OpenQuestion question, LateAsk late, bool isShown, CancellationToken cancellationToken)
    {
        Called(late);

        try
        {
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, question.Ended);

            // The agent gave up, so its card goes and nothing is kept.
            await using (cancellationToken.Register(question.End).ConfigureAwait(false))
            {
                if (isShown)
                {
                    _ = AskedForAgentAsync(question, LinePlaces.Told, CancellationToken.None);
                }

                if (await InTheCallAsync(question.Answered.Task, late.Call, ended.Token).ConfigureAwait(false))
                {
                    Drop(question);
                    return await question.Answered.Task.ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return new(!cancellationToken.IsCancellationRequested && question.CooldownKeys.Any(InCooldown) ? ApprovalAnswer.Cooldown : ApprovalAnswer.Cancelled);
        }
        finally
        {
            question.IsCallWaiting = false;
            Uncalled(late);
        }

        if (!late.Finishes)
        {
            return new(ApprovalAnswer.TimedOut);
        }

        late.Leave(question);
        return await AnsweredLaterAsync(question, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> ShownAsync(OpenQuestion question, bool isByPerson, Action<int>? told, CancellationToken cancellationToken)
    {
        if (!IsOpen(question) || !question.TryShow())
        {
            return false;
        }

        try
        {
            return await question.InItsFlow(() => ShownInTurnAsync(question, isByPerson, cancellationToken), told).ConfigureAwait(false);
        }
        finally
        {
            question.Closed();
        }
    }

    // A card its agent asked for takes its turn as any other, and the question is on the person's list only once its time is up.
    private async Task AskedForAgentAsync(OpenQuestion question, Action<int>? told, CancellationToken cancellationToken)
    {
        try
        {
            await ShownAsync(question, isByPerson: false, told, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            question.IsAskedForAgent = false;
            OpenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Ends every open question of a connection that is gone.</summary>
    internal void EndOpen(string connectionId)
    {
        List<OpenQuestion> gone;

        lock (_openLock)
        {
            gone = [.. _open.Where(question => question.ConnectionId == connectionId)];
        }

        gone.ForEach(question => question.End());
    }

    private void EndAllOpen()
    {
        List<OpenQuestion> gone;

        lock (_openLock)
        {
            gone = [.. _open];
        }

        gone.ForEach(question => question.End());
    }

    private async Task<bool> ShownInTurnAsync(OpenQuestion question, bool isByPerson, CancellationToken cancellationToken)
    {
        if (!isByPerson && RestsAfterARefusal(question))
        {
            return false;
        }

        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, question.CardToken());

        if (_turns.Join(question.Asker, front: isByPerson) is not { } entry)
        {
            return false;
        }

        // Opened by the person, so it comes in front of a card already up.
        if (isByPerson)
        {
            _turns.ShowNow(entry);
        }

        try
        {
            await _turns.TurnAsync(entry, withdrawn.Token).ConfigureAwait(false);

            // As for a request that waits: the person may have refused the same thing while this was in the line.
            if ((!isByPerson && RestsAfterARefusal(question)) || !IsOpen(question))
            {
                return false;
            }

            var deadline = Deadline.Starting(_clock, Limits.Window);
            _asking = new Asking(question.Question, Edit: null, deadline, entry);
            var card = question.Card = new CardOutlook(question.Question, () => IsOpen(question), agentAsksAgain: !question.Finishes && !question.IsCallWaiting, followsCall: false, reopened: isByPerson ? question : null);
            var answer = await AskOnceAsync(
                token => PromptTurns.AskingAbout(entry, () => CardOutlook.Asking(card, () => question.Ask(token))), deadline, entry, card, withdrawn.Token).ConfigureAwait(false);

            // Only what a person said ends it; a card that failed or ran out leaves it as it was, but the agent's call is told a failure at once.
            if (!answer.Allows && answer.Answer != ApprovalAnswer.Denied)
            {
                if (question.IsCallWaiting && answer.Answer != ApprovalAnswer.TimedOut && !withdrawn.IsCancellationRequested)
                {
                    question.Answered.TrySetResult(answer);
                }

                return false;
            }

            // Under the lock an agent's next request takes the question by, so it finds either the answer or the open question.
            lock (_openLock)
            {
                if (!IsOpen(question))
                {
                    return false;
                }

                question.KeepAnswer(_clock);
                question.Answered.TrySetResult(answer);
            }

            if (answer.Answer == ApprovalAnswer.Denied)
            {
                CoolDown(question.CooldownKeys, question.Question);
            }

            OpenChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            question.Card = null;
            Finished(entry);
        }
    }

    // Ends a question the person refused the like of a moment ago. One keypaste completes itself is told why.
    private bool RestsAfterARefusal(OpenQuestion question)
    {
        if (!question.CooldownKeys.Any(InCooldown))
        {
            return false;
        }

        if (question.Finishes)
        {
            question.Answered.TrySetResult(new(ApprovalAnswer.Cooldown));
        }
        else
        {
            question.End();
        }

        return true;
    }

    private bool IsOpen(OpenQuestion question)
    {
        lock (_openLock)
        {
            return _open.Contains(question) && !question.HasExpired(_clock) && !question.Ended.IsCancellationRequested && !question.Answered.Task.IsCompleted;
        }
    }

    // The refusal that started the pause was this very request's, and its agent hasn't been told the person said no.
    private bool IsToldItsRefusal(string cooldownKey)
    {
        if (LateAsk.Current is not { Finishes: false } late)
        {
            return false;
        }

        lock (_openLock)
        {
            return _open.Exists(question => question.ConnectionId == late.ConnectionId
                && question.Request == late.Request
                && question.CooldownKeys.Contains(cooldownKey, StringComparer.Ordinal)
                && question.Answered.Task is { IsCompletedSuccessfully: true, Result.Answer: ApprovalAnswer.Denied });
        }
    }

    // A request whose question is still up waits for that card, or is told it is still open when its agent doesn't wait.
    private async ValueTask<ApprovalAnswer?> AwaitsItsCardAsync(LateAsk late, string same, CancellationToken cancellationToken)
    {
        OpenQuestion? open;

        lock (_openLock)
        {
            open = _open.Find(question => !question.Finishes && question.ConnectionId == late.ConnectionId && question.Same == same);
        }

        if (open is null || open.Answered.Task.IsCompleted)
        {
            return null;
        }

        if (late.AgentWaits)
        {
            if (open.Showing is not { } showing)
            {
                return null;
            }

            Joins(open, 1);

            try
            {
                await InTheCallAsync(showing, late.Call, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Joins(open, -1);
            }
        }

        if (open.IsSettled)
        {
            late.First = open.First;
            return ApprovalAnswer.SettingsChanged;
        }

        if (!IsOpen(open))
        {
            return null;
        }

        late.Reason = open.Reason;
        return late.AgentWaits ? ApprovalAnswer.TimedOut : ApprovalAnswer.AskedOnly;
    }

    // What the person said to this same question since its card went, which one request uses up, or the question if they haven't said.
    private OpenQuestion? TakeOpen(LateAsk late, string same, out CardAnswer? answered)
    {
        answered = null;
        OpenQuestion? found;

        lock (_openLock)
        {
            found = _open.Find(question => !question.Finishes && question.ConnectionId == late.ConnectionId && question.Same == same);

            if (found is null || !_open.Remove(found))
            {
                return null;
            }

            if (found.Answered.Task.IsCompletedSuccessfully)
            {
                answered = found.Answered.Task.Result;
            }
        }

        var isOver = found.Window.HasExpired(_clock) || found.Ended.IsCancellationRequested;

        // Takes down a card opened again meanwhile: the request asks its question anew, in one card.
        found.End();

        if (isOver)
        {
            answered = null;
            found = null;
        }
        else
        {
            late.Reason = answered is null ? late.Reason : found.Reason;
        }

        OpenChanged?.Invoke(this, EventArgs.Empty);
        return found;
    }

    // Whether KeepOpen would keep a question whose time ran out now, which its card asks before it says how it ended.
    private bool StaysOpen(string asker, FirstAsked? earlier)
    {
        lock (_openLock)
        {
            return KeepsUnanswered && earlier?.Window.HasExpired(_clock) != true && HasRoom(asker);
        }
    }

    private bool HasRoom(string asker) => _open.Count < MaximumOpen && _open.Count(open => open.Asker == asker) < MaximumOpenPerAsker;

    private OpenQuestion? KeepOpen(
        AgentQuestion asked, LateAsk late, string asker, string? same, IReadOnlyList<string> cooldownKeys, Func<CancellationToken, ValueTask<CardAnswer>> ask, FirstAsked? first, bool isAskedForAgent = false, bool isCallWaiting = false)
    {
        if (!KeepsUnanswered)
        {
            return null;
        }

        var question = new OpenQuestion(this, asked, late, asker, same, cooldownKeys, ask, first, _clock) { IsAskedForAgent = isAskedForAgent, IsCallWaiting = isCallWaiting };

        lock (_openLock)
        {
            if (_disposed || question.Window.HasExpired(_clock) || question.Ended.IsCancellationRequested || !HasRoom(asker))
            {
                return null;
            }

            _open.Add(question);
        }

        _ = EndedAsync(question);
        OpenChanged?.Invoke(this, EventArgs.Empty);
        return question;
    }

    // Takes a question off the list when its hour, its connection or its unlock ends.
    private async Task EndedAsync(OpenQuestion question)
    {
        await question.OverAsync(_clock).ConfigureAwait(false);
        var ranOut = !question.Ended.IsCancellationRequested && !question.Answered.Task.IsCompleted;
        question.End();
        Drop(question);

        if (ranOut)
        {
            QuestionEnded?.Invoke(this, new QuestionEndedEventArgs(question.Question, QuestionEnd.RanOut));
        }
    }

    private async ValueTask<CardAnswer> AnsweredLaterAsync(OpenQuestion question, CancellationToken cancellationToken)
    {
        try
        {
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, question.Ended);
            return await question.Answered.Task.WaitAsync(ended.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return question.Answered.Task.IsCompletedSuccessfully ? await question.Answered.Task.ConfigureAwait(false)
                : new(question.Window.HasExpired(_clock) ? ApprovalAnswer.TimedOut : ApprovalAnswer.Cancelled);
        }
        finally
        {
            Drop(question);
        }
    }

    private void Drop(OpenQuestion question)
    {
        bool dropped;

        lock (_openLock)
        {
            dropped = _open.Remove(question);
        }

        if (dropped)
        {
            OpenChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
