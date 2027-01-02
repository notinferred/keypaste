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

        if (cancellationToken.IsCancellationRequested)
        {
            return new(ApprovalAnswer.Cancelled);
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

        late.Asking();
        OpenChanged?.Invoke(this, EventArgs.Empty);

        // A setting may have changed after the request was judged and before its question was kept.
        if (isNew && question.Standing().As != StandsAs.Asked)
        {
            lock (_openLock)
            {
                // Told to each call that joined it meanwhile; this one returns it here.
                open!.Answer(new(ApprovalAnswer.SettingsChanged));
                late.TakeAnswer();
            }

            Forget(open);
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

        return await AnsweredInCallAsync(question, open!, late, cancellationToken).ConfigureAwait(false);
    }

    // The one decision on a request, under one lock, so two that come at once never have two questions or the same allow.
    private CardAnswer? Entered(string use, string same, AgentQuestion question, LateAsk late, out OpenQuestion? open, out bool isNew, out OpenQuestion? outdated)
    {
        (open, isNew, outdated) = (null, false, null);

        lock (_openLock)
        {
            // Said while it was judged again.
            if (late.TakeAnswer() is { } said)
            {
                late.Reason = ReasonOf(late, late.Waiting!, said);
                return said;
            }

            var asked = late.Finishes ? [] : _open.Where(each => !each.Finishes && each.Window == late.Window && each.Request == late.Request && !each.HasExpired(_clock) && !each.Ended.IsCancellationRequested).ToList();
            var before = asked.Where(each => each.Same == same).ToList();

            if (before.Find(each => AnswerOf(each) is { } given && (!given.Allows || (!each.IsTaken && !_history.HoldsBack(use) && each.Reason == late.Asked && each.Versions == question.Versions))) is { } answered)
            {
                (open, late.Reason) = (answered, answered.Reason);
                var given = answered.Answered.Task.Result;
                answered.Calls.Remove(late);
                answered.TellAll(given.Allows ? new(ApprovalAnswer.Repeated) : given);
                _open.Remove(answered);
                return given;
            }

            if (before.Find(each => !each.Answered.Task.IsCompleted) is { } waiting)
            {
                waiting.Attempted(Now);
                waiting.Join(late);
                open = waiting;
                return null;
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

            var hasItsPlace = outdated?.TryLeavePlace() == true;

            if (!hasItsPlace && !_turns.TryTakePlace(question.IsConfirmed))
            {
                outdated = null;
                return new(ApprovalAnswer.Busy);
            }

            open = new OpenQuestion(this, question, late, use, same, token => AskedAsync(question, token), until)
            {
                CardFor = outdated?.CardFor ?? Limits.Window,
                IsPlaceConfirmed = hasItsPlace ? outdated!.IsPlaceConfirmed : question.IsConfirmed,
                IsAskedForAgent = outdated?.IsAskedForAgent != false && !_history.IsQuiet(use, AskHistory.CallerOf(question)),
            };

            // Counted before its card goes up, which says whether anything waits for the answer.
            var earlier = late.Waiting;
            open.Join(late);

            if (outdated is not null)
            {
                open.GoOnFor(outdated);
                outdated.Answer(new(ApprovalAnswer.SettingsChanged));
                open.TakeOver(outdated);
            }

            // The calls that waited beside this one may come back only once this is answered. An allow stays with the question it was given to.
            if (earlier is { Answered.Task.IsCompleted: true, IsTaken: false })
            {
                open.TakeOver(earlier);
            }

            isNew = true;
            _open.Add(open);
            return null;
        }
    }

    // The reason its card showed, unless a changed setting has the call judged on its own.
    private static string ReasonOf(LateAsk late, OpenQuestion question, CardAnswer? said) => said?.Answer == ApprovalAnswer.SettingsChanged ? late.Asked : question.Reason;

    private static CardAnswer? AnswerOf(OpenQuestion question) => question.Answered.Task is { IsCompletedSuccessfully: true, Result: var answer } ? answer : null;

    // What a call is answered with by the time its tool gives it. A request keypaste completes itself waits on for the person after that.
    private async ValueTask<CardAnswer> AnsweredInCallAsync(AgentQuestion question, OpenQuestion open, LateAsk late, CancellationToken cancellationToken)
    {
        // Tools end a call on their own after a while, often a minute, so one is answered before that, however long the person takes.
        if (late.AgentWaits && late.Call.Remaining(_clock) is { Ticks: > 0 } left)
        {
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, open.Ended);
            await late.Told.WaitAsync(left, _clock, ended.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        // The allow is for the items as its card found them, so a request judged before they changed is judged again to take it.
        var isCurrent = question.ReadVersions() == question.Versions;
        bool isAbandoned;
        CardAnswer? said;

        lock (_openLock)
        {
            ApprovalAnswer? ended = cancellationToken.IsCancellationRequested ? ApprovalAnswer.Cancelled
                : open.Ended.IsCancellationRequested || open.HasExpired(_clock) ? EndOf(open)
                : null;
            said = late.TakeAnswer();

            if (said is null)
            {
                said = ended is { } how ? new(how) : null;
                open.IsLeft |= said is null;
            }
            else if (said.Allows && !open.Finishes && (ended ?? (isCurrent ? null : ApprovalAnswer.SettingsChanged)) is { } unused)
            {
                // Its allow then waits for the next same request, as one no call waited for.
                said = new(unused);
            }
            else if (said.Allows)
            {
                _open.Remove(open);
            }

            if (said?.Answer != ApprovalAnswer.SettingsChanged)
            {
                open.Calls.Remove(late);
            }

            isAbandoned = cancellationToken.IsCancellationRequested && !open.HasCall && !open.IsLeft && !open.Answered.Task.IsCompleted;
        }

        late.Reason = ReasonOf(late, open, said);

        // Every agent's call that waited gave up, so its card goes and nothing is kept.
        if (isAbandoned)
        {
            open.Withdraw();
        }

        if (said is null)
        {
            if (!open.Finishes)
            {
                return new(late.AgentWaits ? ApprovalAnswer.TimedOut : ApprovalAnswer.AskedOnly);
            }

            late.Leave(open);
            await ((Task)open.Answered.Task).WaitAsync(open.Ended).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            // Answered as it ended, the answer came first.
            said = AnswerOf(open);

            if (said is null)
            {
                Drop(open);
                return new(EndOf(open));
            }
        }

        // Told something other than the question's own answer, it leaves that to the call whose it is.
        if (!ReferenceEquals(said, AnswerOf(open)))
        {
            return said;
        }

        if (said.Answer == ApprovalAnswer.SettingsChanged)
        {
            late.Until = open.Until;
        }
        else
        {
            Forget(open);
        }

        return said;
    }

    private ApprovalAnswer EndOf(OpenQuestion question) =>
        question.HasExpired(_clock) ? ApprovalAnswer.TimedOut : !question.Finishes && _history.HoldsBack(question.Use) ? ApprovalAnswer.Cooldown : ApprovalAnswer.Cancelled;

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

        if (_turns.Join(front: isByPerson, isConfirmed: question.Question.IsConfirmed, hasPlace: true) is not { } entry)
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
            var card = question.Card = new CardOutlook(question.Question, () => IsOpen(question), agentAsksAgain: !question.Finishes && !HasCall(question), followsCall: false, reopened: isByPerson ? question : null)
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

                lock (_openLock)
                {
                    if (answer.Answer != ApprovalAnswer.TimedOut && !withdrawn.IsCancellationRequested && question.HasCall)
                    {
                        question.Answer(answer);
                    }
                }

                return false;
            }

            // One for an item that changed under its card gives nobody anything. A request keypaste completes itself is checked as it is made.
            var isCurrent = question.Finishes || question.Question.ReadVersions() == question.Versions;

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
                }

                if (isByPerson)
                {
                    _history.AnsweredFromTheList(caller);
                }
                else if (answer.Answer == ApprovalAnswer.Denied)
                {
                    _history.CardRefused(caller);
                }

                question.Answer(answer, isCurrent);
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
            lock (_openLock)
            {
                question.Answer(new(ApprovalAnswer.Cooldown));
            }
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

    private bool HasCall(OpenQuestion question)
    {
        lock (_openLock)
        {
            return question.HasCall;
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
            return _open.Exists(question => question.Window == late.Window && question.Request == late.Request && question.Use == use && AnswerOf(question)?.Answer == ApprovalAnswer.Denied);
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
            _turns.LeavePlace(question.IsPlaceConfirmed);
        }
    }
}
