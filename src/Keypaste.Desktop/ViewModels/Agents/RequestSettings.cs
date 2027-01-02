using Keypaste.Core.Approval;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>Takes the person from a request's card to one vault's Agents and back. The request goes on waiting meanwhile, and the page tells how it ends.</summary>
/// <param name="requests">Where the request waits once its card is away.</param>
/// <param name="clock">Tells the time.</param>
/// <param name="post">Runs a change on the UI thread.</param>
/// <param name="bringForward">Brings keypaste's window in front.</param>
/// <param name="onAgents">Shows the vault's Agents and opens something there.</param>
internal sealed class RequestSettings(UnansweredRequests requests, TimeProvider clock, Action<Action> post, Action bringForward, Action<Action<AgentsViewModel>> onAgents)
{
    /// <summary>How long a request that is listed no more has to say how it ended.</summary>
    internal static readonly TimeSpan SaysHowItEnded = TimeSpan.FromMilliseconds(500);

    /// <summary>Puts a request back and opens the settings that decide it.</summary>
    /// <param name="question">What its card shows.</param>
    internal async Task OpenAsync(AgentQuestion question)
    {
        var request = await requests.PutBackAsync(question, clock).ConfigureAwait(false);
        post(() =>
        {
            bringForward();
            onAgents(screen => screen.OpenSettings(question, request is null ? null : NoticeOf(request)));
        });
    }

    /// <summary>Puts a request back and opens the sheet that connects the tool it is from, which answers nothing.</summary>
    /// <param name="question">What its card shows.</param>
    internal async Task ConnectAsync(AgentQuestion question)
    {
        await requests.PutBackAsync(question, clock).ConfigureAwait(false);
        post(() =>
        {
            bringForward();
            onAgents(screen => screen.ConnectToolOf(question.Ask));
        });
    }

    private RequestNoticeViewModel NoticeOf(UnansweredRequest request)
    {
        var question = request.Question.Question;
        RequestNoticeViewModel notice = new(question, request.Question.Ends, clock, () => _ = request.OpenAsync(), post);
        var isOver = 0;
        requests.Ended += OnEnded;
        requests.Changed += OnChanged;
        OnChanged(null, EventArgs.Empty);
        return notice;

        void OnEnded(object? sender, QuestionEndedEventArgs e)
        {
            if (!ReferenceEquals(e.Question, question))
            {
                return;
            }

            Over(e.End switch
            {
                QuestionEnd.GoesThroughNow => () => notice.End(RequestEnd.WentThrough),
                QuestionEnd.GoesThroughWhenAskedAgain => () => notice.End(RequestEnd.GoesThroughWhenAskedAgain),
                QuestionEnd.Refused => () => notice.End(RequestEnd.Refused),
                QuestionEnd.RanOut => () => notice.End(RequestEnd.RanOut),
                _ => notice.Withdraw,
            });
        }

        // The list changes before the end is told, and for an answer on the card or a lock none is.
        void OnChanged(object? sender, EventArgs e)
        {
            if (requests.Find(question) is null)
            {
                _ = WithdrawAsync();
            }
        }

        async Task WithdrawAsync()
        {
            await Task.Delay(SaysHowItEnded, clock).ConfigureAwait(false);

            if (requests.Find(question) is null)
            {
                Over(notice.Withdraw);
            }
        }

        void Over(Action tell)
        {
            if (Interlocked.Exchange(ref isOver, 1) == 0)
            {
                requests.Ended -= OnEnded;
                requests.Changed -= OnChanged;
                post(tell);
            }
        }
    }
}
