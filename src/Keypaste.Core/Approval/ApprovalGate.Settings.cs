namespace Keypaste.Core.Approval;

/// <summary>How a request that waited for the person ended without their answer.</summary>
public enum QuestionEnd
{
    /// <summary>A changed setting lets it through, and the call that waits for it, or keypaste itself for a save or a change, goes on with it now. The log says what came of it.</summary>
    GoesThroughNow,

    /// <summary>A changed setting lets it through once the agent asks again, since none of its calls waits.</summary>
    GoesThroughWhenAskedAgain,

    /// <summary>A changed setting refuses it.</summary>
    Refused,

    /// <summary>A changed setting leaves it asking about something else, so it is asked anew.</summary>
    AskedAnew,

    /// <summary>Nobody answered within its hour (<see cref="OpenQuestion.Ends"/>).</summary>
    RanOut,
}

/// <summary>A request that stopped waiting for the person without their answer.</summary>
/// <param name="question">What they were asked.</param>
/// <param name="end">How it ended.</param>
public sealed class QuestionEndedEventArgs(AgentQuestion question, QuestionEnd end) : EventArgs
{
    /// <summary>What they were asked.</summary>
    public AgentQuestion Question { get; } = question;

    /// <summary>How it ended.</summary>
    public QuestionEnd End { get; } = end;
}

// What a changed setting, or the person putting a card back, makes of the questions that are up or wait.
public sealed partial class ApprovalGate
{
    private readonly List<LiveAsk> _live = [];

    /// <summary>Raised when a waiting request ends without the person's answer, on whichever thread ended it; not for one that is withdrawn, as by a lock.</summary>
    public event EventHandler<QuestionEndedEventArgs>? QuestionEnded;

    /// <summary>Takes down the card up for a question and answers nothing: the request waits on in <see cref="Open"/>, until the same moment as before.</summary>
    /// <param name="question">The question the card shows.</param>
    /// <returns>Whether it waits there; false when no card of it is up.</returns>
    public bool PutBack(AgentQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);

        OpenQuestion? open;

        lock (_openLock)
        {
            open = _open.Find(each => ReferenceEquals(each.Question, question));

            if (open is not { Card: not null } || !IsWaiting(open))
            {
                return false;
            }

            open.IsPutBack = true;
        }

        open.TakeCardDown();
        return true;
    }

    /// <summary>Judges every question that is up or waits again, and ends each pause after a refusal of what is now allowed.</summary>
    internal void SettingsChanged()
    {
        _history.Lift();

        List<OpenQuestion> open;
        List<LiveAsk> live;

        lock (_openLock)
        {
            (open, live) = ([.. _open], [.. _live]);
        }

        List<QuestionEndedEventArgs> ended = [];

        foreach (var question in open)
        {
            if (question.Question.Standing().As is not StandsAs.Asked and var now && Settle(question) is { } goesOn)
            {
                ended.Add(new(question.Question, EndOf(now, goesOn)));
            }
        }

        foreach (var each in live)
        {
            if (each.Question.Standing().As is not StandsAs.Asked and var now && !each.HasExpired(_clock) && each.TryEnd(EndedBy.Settings))
            {
                ended.Add(new(each.Question, EndOf(now, goesOn: true)));
            }
        }

        if (ended.Count > 0)
        {
            OpenChanged?.Invoke(this, EventArgs.Empty);
            ended.ForEach(each => QuestionEnded?.Invoke(this, each));
        }
    }

    private static QuestionEnd EndOf(StandsAs now, bool goesOn) => now switch
    {
        StandsAs.Refused => QuestionEnd.Refused,
        StandsAs.GoesThrough => goesOn ? QuestionEnd.GoesThroughNow : QuestionEnd.GoesThroughWhenAskedAgain,
        _ => QuestionEnd.AskedAnew,
    };

    // Ends a question a changed setting decides, unless its answer, its time or its vault ended it first: whether somebody goes on with it, or null.
    private bool? Settle(OpenQuestion question)
    {
        bool goesOn;

        lock (_openLock)
        {
            if (!_open.Contains(question) || question.HasExpired(_clock) || question.Ended.IsCancellationRequested || question.TakenBy is not null)
            {
                return null;
            }

            goesOn = question.Finishes || question.Calls > 0;

            // An answer no call came for is given up too: what is set since says more than it did.
            if (question.Answered.Task.IsCompleted)
            {
                if (goesOn)
                {
                    return null;
                }

                _open.Remove(question);
            }
            else if (goesOn)
            {
                question.Answered.TrySetResult(new(ApprovalAnswer.SettingsChanged));
            }
        }

        if (question.Answered.Task.IsCompleted && !goesOn)
        {
            question.End();
            return null;
        }

        question.TakeCardDown();

        if (!goesOn)
        {
            Forget(question);
        }

        return goesOn;
    }

    private static CardAnswer Settled(LiveAsk live, LateAsk? late)
    {
        if (late is not null)
        {
            late.Card = live.Until;
        }

        return new(ApprovalAnswer.SettingsChanged);
    }

    private void Watch(LiveAsk? live)
    {
        if (live is not null)
        {
            lock (_openLock)
            {
                _live.Add(live);
            }
        }
    }

    private void Unwatch(LiveAsk? live)
    {
        if (live is not null)
        {
            lock (_openLock)
            {
                _live.Remove(live);
            }
        }
    }

    private enum EndedBy
    {
        Nothing,
        Card,
        Settings,
    }

    /// <summary>A question that ends with its card, where no list keeps it, and that waits on that card or on its turn for one.</summary>
    private sealed class LiveAsk(AgentQuestion question, CancellationToken withdrawn) : IDisposable
    {
        private readonly CancellationTokenSource _ended = CancellationTokenSource.CreateLinkedTokenSource(withdrawn);
        private int _by;

        internal AgentQuestion Question => question;

        /// <summary>Cancelled once the call is withdrawn or something other than its card ended it.</summary>
        internal CancellationToken Token => _ended.Token;

        /// <summary>When its card's time is up, once it is shown.</summary>
        internal Deadline? Until { get; private set; }

        internal CardOutlook? Card { get; private set; }

        internal EndedBy By => (EndedBy)Volatile.Read(ref _by);

        internal void Shows(Deadline until, CardOutlook card) => (Until, Card) = (until, card);

        // A card the person is answering, or types into, outlasts its time.
        internal bool HasExpired(TimeProvider clock) => Until?.HasExpired(clock) == true && Card is not ({ IsBegun: true } or { CountsNoTime: true });

        /// <summary>Ends it, unless something else did first.</summary>
        internal bool TryEnd(EndedBy by)
        {
            if (Interlocked.CompareExchange(ref _by, (int)by, (int)EndedBy.Nothing) != (int)EndedBy.Nothing)
            {
                return false;
            }

            if (by != EndedBy.Card)
            {
                try
                {
                    _ended.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Its call ended meanwhile.
                }
            }

            return true;
        }

        public void Dispose() => _ended.Dispose();
    }
}
