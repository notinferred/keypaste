using System.Collections.Concurrent;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>Requests whose question outlives the agent's call: the person can answer within the hour, and the agent's next identical request collects the answer.</summary>
public sealed partial class SessionAuthority
{
    /// <summary>What a request refused for want of an answer says when its question stays open.</summary>
    internal const string StaysOpen = "nobody answered inside the window; the request stays open for the person";

    /// <summary>What a request says whose agent chose not to wait for its answer.</summary>
    internal const string NotAnsweredYet = "the agent didn't wait for an answer; the request stays open for the person";

    private readonly ConcurrentDictionary<string, Finishing> _finishing = new(StringComparer.Ordinal);

    /// <summary>Asks for a value the person may allow later. Only the answer is kept, so the value is read, logged and released when the agent asks again.</summary>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="request">The request's frame without its session or its reason, which tells an identical one.</param>
    /// <param name="reason">The agent's reason.</param>
    /// <param name="waits">Whether the agent waits for the person now.</param>
    /// <param name="decide">Decides it.</param>
    /// <param name="refused">The reply that nobody has answered yet.</param>
    /// <returns>The reply, and the reason the person saw, which its line records.</returns>
    private async ValueTask<(T Reply, string Seen)> AnsweredLaterAsync<T>(string connectionId, byte[] request, string reason, bool waits, Func<ValueTask<T>> decide, Func<AuditMethod, string, T> refused)
    {
        var late = Late(connectionId, finishes: false, Hashed(request), reason, waits);

        if (IsAskedInAnotherCall(late))
        {
            return (refused(AuditMethod.TimedOut, NotAnsweredYet), late.Reason);
        }

        LateAsk.Current = late;
        return (await decide().ConfigureAwait(false), late.Reason);
    }

    // An agent that doesn't wait, whose own earlier call still waits on the card, is told so rather than given a second card.
    private bool IsAskedInAnotherCall(LateAsk late)
    {
        if (late.AgentWaits || _environments?.Gate.AskedInCall(late.ConnectionId, late.Request) is not { } asked)
        {
            return false;
        }

        late.Reason = asked.Reason;
        return true;
    }

    /// <summary>
    /// Runs a request that gives the agent no value, and lets the agent's call end while its question stays open. Once the person answers,
    /// keypaste completes and records it, and the agent's next identical request is told how it ended.
    /// </summary>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="request">The request's frame without its session or its reason, which tells an identical one.</param>
    /// <param name="reason">The agent's reason.</param>
    /// <param name="waits">Whether the agent waits for the person now.</param>
    /// <param name="decide">Decides, makes and records it.</param>
    /// <param name="waiting">The reply that nobody has answered yet, recorded with why and with the reason the person saw.</param>
    /// <param name="cancellationToken">Cancelled when the agent stops waiting, which withdraws the question only while its call lasts.</param>
    private async ValueTask<T> FinishedLaterAsync<T>(string connectionId, byte[] request, string reason, bool waits, Func<CancellationToken, ValueTask<T>> decide, Func<string, string, T> waiting, CancellationToken cancellationToken)
        where T : class
    {
        var asker = AskedBy(connectionId);
        var hash = Hashed(request);
        var key = asker + "\0" + hash;
        var late = Late(connectionId, finishes: true, hash, reason, waits);

        if (IsAskedInAnotherCall(late))
        {
            return waiting(NotAnsweredYet, late.Reason);
        }

        if (_finishing.TryGetValue(key, out var earlier) && earlier.Late.Question is { } question)
        {
            var asksMore = earlier.Late.NextLeft;

            if (waits && !earlier.Work.IsCompleted)
            {
                await question.Gate.JoinAsync(question, cancellationToken).ConfigureAwait(false);
            }

            // Answered while this call waited, or before it came: what is left is a write that takes a moment, or another question.
            if ((question.Answered.Task.IsCompleted || earlier.Work.IsCompleted)
                && await Task.WhenAny(earlier.Work, asksMore).WaitAsync(cancellationToken).ConfigureAwait(false) == earlier.Work)
            {
                _finishing.TryRemove(KeyValuePair.Create(key, earlier));
                return (T)await earlier.Work.ConfigureAwait(false);
            }

            return waiting(waits ? StaysOpen : NotAnsweredYet, earlier.Late.Reason);
        }

#pragma warning disable CA2000 // Outlives this call with the question it was left with, and holds no timer.
        var stop = new CancellationTokenSource();
#pragma warning restore CA2000
        var left = late.NextLeft;
        Task<T> work;

        await using (cancellationToken.Register(stop.Cancel).ConfigureAwait(false))
        {
            work = StartedAsync(late, () => decide(stop.Token));

            if (await Task.WhenAny(work, left).ConfigureAwait(false) == work)
            {
                using (stop)
                {
                    return await work.ConfigureAwait(false);
                }
            }
        }

        var kept = new Finishing(late, WithoutType(work));
        _finishing[key] = kept;
        _ = ForgottenAsync(key, kept);
        return waiting(waits ? StaysOpen : NotAnsweredYet, reason);

        static async Task<object> WithoutType(Task<T> work) => await work.ConfigureAwait(false);
    }

    // An agent's session may send a request again on another of its bridge's connections.
    private string AskedBy(string connectionId) =>
        _attached.TryGetValue(connectionId, out var attached) && attached.Bridge is { } bridge ? OfBridge(bridge) : connectionId;

    // The unlock an agent's call waited for is part of the time its tool gives it.
    private LateAsk Late(string connectionId, bool finishes, string request, string reason, bool waits)
    {
        var waited = _attached.TryGetValue(connectionId, out var attached) ? attached.Waited : TimeSpan.Zero;

        return new LateAsk(AskedBy(connectionId), finishes, request, reason)
        {
            AgentWaits = waits,
            Call = Deadline.Starting(_clock, waited < _inner.Window ? _inner.Window - waited : TimeSpan.Zero),
            HasWaited = waited > TimeSpan.Zero,
        };
    }

    private static string OfBridge(string bridge) => "bridge\0" + bridge;

    private static string Hashed(byte[] request)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(request));
        CryptographicOperations.ZeroMemory(request);
        return hash;
    }

    // An async method's own changes to its flow end with it, so neither setting reaches the caller.
    private static async Task<T> StartedAsync<T>(LateAsk late, Func<ValueTask<T>> decide)
    {
        var told = LinePlaces.Told;
        LateAsk.Current = late;

        // Once the call has ended, nobody is there to hear a place in the line.
        LinePlaces.Told = place =>
        {
            if (late.Question is null)
            {
                told?.Invoke(place);
            }
        };

        return await decide().ConfigureAwait(false);
    }

    // The outcome goes when nobody collected it within its last question's hour, or when its connection or its unlock ended.
    private async Task ForgottenAsync(string key, Finishing kept)
    {
        OpenQuestion? question = null;

        while (!ReferenceEquals(question, kept.Late.Question))
        {
            question = kept.Late.Question!;

            try
            {
                await Task.Delay(question.Window.Remaining(_clock), _clock, question.Ended).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ended early, which is handled the same way.
            }
        }

        _finishing.TryRemove(KeyValuePair.Create(key, kept));
    }

    private sealed record Finishing(LateAsk Late, Task<object> Work);
}
