using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>The questions that wait for the person, which each agent's repeats join.</summary>
public sealed partial class ApprovalGate
{
    private readonly Lock _openLock = new();
    private readonly List<OpenQuestion> _open = [];

    /// <summary>Raised when <see cref="Open"/> changes, on whichever thread changed it.</summary>
    public event EventHandler? OpenChanged;

    /// <summary>Raised for each question a lock or a reload ends before the person answered it, while that runs, on its thread.</summary>
    public event EventHandler? Withdrawn;

    /// <summary>
    /// Whether an unanswered question stays open: set by an owner that lists <see cref="Open"/> and can open one again. Without
    /// such a list a question ends with its card, since nobody could reach it.
    /// </summary>
    public bool KeepsUnanswered { get; set; }

    /// <summary>The questions that wait for the person without a card, the oldest first; one past its time is gone from it before the timer that ends it runs.</summary>
    public IReadOnlyList<OpenQuestion> Open
    {
        get
        {
            lock (_openLock)
            {
                return [.. _open.Where(question => !question.IsAskedForAgent && IsWaiting(question))];
            }
        }
    }

    /// <summary>Shows a question's card again, at the front of the line and for its usual time. Unanswered again, it stays open.</summary>
    /// <param name="question">One of <see cref="Open"/>.</param>
    /// <param name="cancellationToken">Takes the card away again; the question stays open.</param>
    /// <returns>Whether the person answered it.</returns>
    public async ValueTask<bool> ReopenAsync(OpenQuestion question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        ObjectDisposedException.ThrowIf(_disposed, this);

        return await ShownAsync(question, isByPerson: true, told: null, cancellationToken).ConfigureAwait(false);
    }

    internal void OnWithdrawn() => Withdrawn?.Invoke(this, EventArgs.Empty);

    /// <summary>Ends a question that is over.</summary>
    internal void Forget(OpenQuestion question)
    {
        question.End();
        Drop(question);
    }

    /// <summary>Counts a repeat of a request keypaste completes itself, which its caller has joined to the question that waits.</summary>
    internal void Repeated(OpenQuestion question)
    {
        lock (_openLock)
        {
            if (!IsWaiting(question))
            {
                return;
            }

            question.Attempted(Now);
        }

        OpenChanged?.Invoke(this, EventArgs.Empty);
    }

    // A request of an owner that lists what waits: it joins the same one of its window, or has its own question until the person answers it or its time is up.
    private async ValueTask<CardAnswer> AskListedAsync(string use, AgentQuestion question, LateAsk late, CancellationToken cancellationToken)
    {
        var same = late.Request + "\0" + question.Same;

        // An allow goes to one of the calls that wait for it, so each looks again once it is given, and the others find it gone.
        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return GaveUp();
            }

            if (Entered(use, same, question, late, out var open, out var isNew, out var outdated) is { } answer)
            {
                // An answer is used once, and its request is then over: the next same one is new, or is refused by the pause a no started.
                if (open is not null)
                {
                    Forget(open);
                }

                return answer;
            }

            if (outdated is not null)
            {
                outdated.Withdraw();
                Drop(outdated);
            }

            late.Asking(open!);
            OpenChanged?.Invoke(this, EventArgs.Empty);

            // A setting may have changed after the request was judged and before its question was kept.
            if (isNew && question.Standing().As != StandsAs.Asked)
            {
                Forget(open!);
                return new(ApprovalAnswer.SettingsChanged);
            }

            if (isNew)
            {
                _ = EndedAsync(open!);
            }

            if (isNew && open!.IsAskedForAgent && late.AgentWaits)
            {
                _ = AskedForAgentAsync(open, LinePlaces.Told);
            }
            else
            {
                // Told as any place in the line is, so a reload meanwhile doesn't ask the person twice.
                LinePlaces.Told?.Invoke(0);

                if (isNew && open!.IsAskedForAgent)
                {
                    _ = AskedForAgentAsync(open, told: null);
                }
            }

            if (await AnsweredInCallAsync(open!, late, cancellationToken).ConfigureAwait(false) is { } said)
            {
                return said.Answer == ApprovalAnswer.Cancelled ? GaveUp() : said;
            }

            // The allow is for the items as its card found them, so a request judged before they changed is judged again to take it.
            if (question.ReadVersions() != question.Versions)
            {
                return new(ApprovalAnswer.SettingsChanged);
            }
        }

        // An allow meant for this call alone is kept for the next same request.
        CardAnswer GaveUp()
        {
            lock (_openLock)
            {
                if (late.Waiting is { Calls.Count: 0 } left)
                {
                    left.IsForACall = false;
                }
            }

            return new(ApprovalAnswer.Cancelled);
        }
    }

    // The one decision on a request, under one lock, so two that come at once never have two questions or the same allow.
    private CardAnswer? Entered(string use, string same, AgentQuestion question, LateAsk late, out OpenQuestion? open, out bool isNew, out OpenQuestion? outdated)
    {
        (open, isNew, outdated) = (null, false, null);

        lock (_openLock)
        {
            var own = late.AnsweredBy;

            if (own?.WentPast(late, question.Versions) == true)
            {
                return new(ApprovalAnswer.Repeated);
            }

            var asked = late.Finishes ? [] : _open.Where(each => !each.Finishes && each.Window == late.Window && each.Request == late.Request && !each.HasExpired(_clock) && !each.Ended.IsCancellationRequested).ToList();
            var before = asked.Where(each => each.Same == same).ToList();

            if (!_history.HoldsBack(use) && before.Find(each => AnswerOf(each) == ApprovalAnswer.ApprovedOnce && each.Reason == late.Asked && each.Versions == question.Versions && (!each.IsForACall || ReferenceEquals(each, own))) is { } allowed)
            {
                (open, allowed.TakenBy) = (allowed, late);
                _open.Remove(allowed);
                return allowed.Answered.Task.Result;
            }

            if (before.Find(each => !each.Answered.Task.IsCompleted) is { } waiting)
            {
                waiting.Attempted(Now);
                waiting.Join(late);
                open = waiting;
                return null;
            }

            if (before.Find(each => AnswerOf(each) == ApprovalAnswer.Denied) is { } denied)
            {
                (open, late.Reason) = (denied, denied.Reason);
                return denied.Answered.Task.Result;
            }

            if (_history.HoldsBack(use))
            {
                return new(ApprovalAnswer.Cooldown);
            }

            // What its card says has changed, so this one asks in its place.
            outdated = asked.Find(each => each.Use == use && each.Same != same && !each.Answered.Task.IsCompleted);

            // Its hour runs from when it first arrived, through a second question and a setting that changed.
            var until = late.Until ??= outdated?.Until ?? Deadline.Starting(_clock, Limits.KeptFor);

            if (_disposed || until.HasExpired(_clock))
            {
                return new(_disposed ? ApprovalAnswer.Cancelled : ApprovalAnswer.TimedOut);
            }

            if (outdated?.TryLeavePlace() != true && !_turns.TryTakePlace(question.IsRecognized))
            {
                outdated = null;
                return new(ApprovalAnswer.Busy);
            }

            open = new OpenQuestion(this, question, late, use, same, token => AskedAsync(question, token), until)
            {
                CardFor = outdated?.CardFor ?? Limits.Window,
                IsAskedForAgent = outdated?.IsAskedForAgent != false && !_history.IsQuiet(use, AskHistory.CallerOf(question)),
            };

            // Counted before its card goes up, which says whether anything waits for the answer.
            open.Join(late);

            if (outdated is not null)
            {
                open.GoOnFor(outdated);
                outdated.Answered.TrySetResult(new(ApprovalAnswer.SettingsChanged));
                outdated.GoesOnAs = open;
            }

            // The calls that waited beside this one may come back only once this is answered.
            if (own is { TakenBy: null })
            {
                own.GoesOnAs = open;
            }

            isNew = true;
            _open.Add(open);
            return null;
        }
    }

    private static ApprovalAnswer? AnswerOf(OpenQuestion question) => question.Answered.Task is { IsCompletedSuccessfully: true, Result.Answer: var answer } ? answer : null;

    // What a call is answered with by the time its tool gives it, or null for one that looks for an allow given meanwhile.
    private async ValueTask<CardAnswer?> AnsweredInCallAsync(OpenQuestion open, LateAsk late, CancellationToken cancellationToken)
    {
        var isInTime = false;

        try
        {
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, open.Ended);

            // Tools end a call on their own after a while, often a minute, so one is answered before that, however long the person takes.
            if (late.AgentWaits && late.Call.Remaining(_clock) is { Ticks: > 0 } left)
            {
                await open.Answered.Task.WaitAsync(left, _clock, ended.Token).ConfigureAwait(false);
            }

            isInTime = open.Answered.Task.IsCompleted;
        }
        catch (TimeoutException)
        {
            isInTime = open.Answered.Task.IsCompleted;
        }
        catch (OperationCanceledException) when (!open.Answered.Task.IsCompleted || cancellationToken.IsCancellationRequested)
        {
            return new(cancellationToken.IsCancellationRequested ? ApprovalAnswer.Cancelled : EndOf(open));
        }
        catch (OperationCanceledException)
        {
            isInTime = true;
        }
        finally
        {
            bool isAbandoned;

            lock (_openLock)
            {
                open.Calls.Remove(late);
                open.IsLeft |= !isInTime && !cancellationToken.IsCancellationRequested;
                isAbandoned = cancellationToken.IsCancellationRequested && open.Calls.Count == 0 && !open.IsLeft && !open.Answered.Task.IsCompleted;
            }

            // Every agent's call that waited gave up, so its card goes and nothing is kept.
            if (isAbandoned)
            {
                open.Withdraw();
            }
        }

        if (isInTime)
        {
            return Said(open, late);
        }

        late.Reason = open.Reason;

        if (!late.Finishes)
        {
            return new(late.AgentWaits ? ApprovalAnswer.TimedOut : ApprovalAnswer.AskedOnly);
        }

        late.Leave(open);

        try
        {
            await open.Answered.Task.WaitAsync(open.Ended).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!open.Answered.Task.IsCompleted)
        {
            Drop(open);
            return new(EndOf(open));
        }
        catch (OperationCanceledException)
        {
            // Answered as it ended, and the answer came first.
        }

        return Said(open, late);
    }

    private ApprovalAnswer EndOf(OpenQuestion question) =>
        question.HasExpired(_clock) ? ApprovalAnswer.TimedOut : !question.Finishes && _history.HoldsBack(question.Use) ? ApprovalAnswer.Cooldown : ApprovalAnswer.Cancelled;

    private CardAnswer? Said(OpenQuestion open, LateAsk late)
    {
        var said = open.Answered.Task.Result;
        late.Reason = open.Reason;

        if (said.Allows && !open.Finishes)
        {
            return null;
        }

        if (said.Answer == ApprovalAnswer.SettingsChanged)
        {
            late.Until = open.Until;
        }

        Forget(open);
        return said;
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
    private async Task AskedForAgentAsync(OpenQuestion question, Action<int>? told)
    {
        try
        {
            await ShownAsync(question, isByPerson: false, told, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            question.IsAskedForAgent = false;
            OpenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Ends every question of a window that is gone.</summary>
    internal void EndOpen(string window)
    {
        List<OpenQuestion> gone;

        lock (_openLock)
        {
            gone = [.. _open.Where(question => question.Window == window)];
        }

        gone.ForEach(question => question.Withdraw());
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
        var caller = AskHistory.CallerOf(question.Question);

        if (!isByPerson && RestsAfterARefusal(question))
        {
            return false;
        }

        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, question.CardToken());

        if (_turns.Join(front: isByPerson, isRecognized: question.Question.IsRecognized, hasPlace: true) is not { } entry)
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

            // The person may have refused the same thing, or enough of this caller's cards, while this was in the line.
            if (!IsOpen(question) || (!isByPerson && (RestsAfterARefusal(question) || _history.IsQuiet(question.Use, caller))))
            {
                return false;
            }

            question.HadCard |= !isByPerson;
            question.Versions = question.Question.ReadVersions();
            var deadline = Deadline.Starting(_clock, question.CardFor);
            _asking = new Asking(question.Question, Edit: null, deadline, entry);
            var card = question.Card = new CardOutlook(question.Question, () => IsOpen(question), agentAsksAgain: !question.Finishes && question.Calls.Count == 0, followsCall: false, reopened: isByPerson ? question : null)
            {
                Window = question.CardFor,
                LastAnswer = _history.LastAnswer(question.Use),
            };
            var answer = await AskOnceAsync(
                token => PromptTurns.AskingAbout(entry, () => CardOutlook.Asking(card, () => question.Ask(token))), deadline, entry, card, withdrawn.Token).ConfigureAwait(false);

            // Only what a person said ends it; a card that failed or ran out leaves it as it was, but an agent's call is told a failure at once.
            if (!answer.Answer.IsAPersons())
            {
                if (!isByPerson && (answer.Answer == ApprovalAnswer.TimedOut || question.IsPutBack || question.IsWithdrawn))
                {
                    _history.CardRefused(caller);
                }

                if (question.Calls.Count > 0 && answer.Answer != ApprovalAnswer.TimedOut && !withdrawn.IsCancellationRequested)
                {
                    question.Answered.TrySetResult(answer);
                }

                return false;
            }

            // Under the lock an agent's next request takes the question by, so it finds either the answer or the open question.
            lock (_openLock)
            {
                if (!IsWaiting(question))
                {
                    return false;
                }

                if (answer.Answer == ApprovalAnswer.Denied)
                {
                    _history.Denied(question.Use, question.Question);
                }
                else if (answer.Allows)
                {
                    _history.Allowed(question.Use);
                    question.IsForACall = question.Calls.Exists(call => call.Asked == question.Reason);
                }

                if (isByPerson)
                {
                    _history.AnsweredFromTheList(caller);
                }
                else if (answer.Answer == ApprovalAnswer.Denied)
                {
                    _history.CardRefused(caller);
                }

                question.Answered.TrySetResult(answer);
                LeavePlace(question);
            }

            // The setting may have changed between the answer and now.
            _history.Lift();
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
            question.IsPutBack = false;
            Finished(entry);
        }
    }

    // Ends a question the person refused the like of a moment ago. One keypaste completes itself is told why.
    private bool RestsAfterARefusal(OpenQuestion question)
    {
        if (!_history.HoldsBack(question.Use))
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
            return IsWaiting(question);
        }
    }

    // Called under the lock.
    private bool IsWaiting(OpenQuestion question) =>
        _open.Contains(question) && !question.HasExpired(_clock) && !question.Ended.IsCancellationRequested && !question.Answered.Task.IsCompleted;

    // The refusal that started the pause was this very request's, and its agent hasn't been told the person said no.
    private bool IsToldItsRefusal(string use)
    {
        if (LateAsk.Current is not { Finishes: false } late)
        {
            return false;
        }

        lock (_openLock)
        {
            return _open.Exists(question => question.Window == late.Window && question.Request == late.Request && question.Use == use && AnswerOf(question) == ApprovalAnswer.Denied);
        }
    }

    // Takes a question off the list when its time, its window or its unlock ends.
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

    private void Drop(OpenQuestion question)
    {
        bool dropped;

        lock (_openLock)
        {
            dropped = _open.Remove(question);
            LeavePlace(question);
        }

        if (dropped)
        {
            OpenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void LeavePlace(OpenQuestion question)
    {
        if (question.TryLeavePlace())
        {
            _turns.LeavePlace(question.Question.IsRecognized);
        }
    }
}
