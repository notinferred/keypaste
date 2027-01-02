using System.Collections.Concurrent;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>Requests whose question outlives the agent's call: the person can answer while it is kept, and the agent's next identical request collects the answer.</summary>
public sealed partial class SessionAuthority
{
    /// <summary>What a request refused for want of an answer says when its question stays open.</summary>
    internal const string StaysOpen = "nobody answered inside the window; the request stays open for the person";

    /// <summary>What a request says whose agent chose not to wait for its answer.</summary>
    internal const string NotAnsweredYet = "the agent didn't wait for an answer; the request stays open for the person";

    private readonly ConcurrentDictionary<string, Finishing> _finishing = new(StringComparer.Ordinal);

    /// <summary>Asks for a value the person may allow later. Only the answer is kept, so the value is read, logged and released to one request that collects it.</summary>
    /// <param name="asker">Who asks.</param>
    /// <param name="request">The request's frame without its session, its reason or any name its agent gives itself, which tells an identical one.</param>
    /// <param name="reason">The agent's reason.</param>
    /// <param name="waits">Whether the agent waits for the person now.</param>
    /// <param name="decide">Decides it.</param>
    /// <returns>The reply, and the request, with the reason the person saw.</returns>
    private async ValueTask<(T Reply, LateAsk Late)> AnsweredLaterAsync<T>(AskingAgent asker, byte[] request, string reason, bool waits, Func<ValueTask<T>> decide)
    {
        var late = Late(asker, finishes: false, request, reason, waits);
        LateAsk.Current = late;
        return (await decide().ConfigureAwait(false), late);
    }

    /// <summary>
    /// Runs a request that gives the agent no value, and lets the agent's call end while its question stays open. Once the person answers,
    /// keypaste completes and records it. Its repeats join it while it waits, and how it ended is told to every call that waits for it then, or else
    /// to the next one. Then it is over, as an allow is once it is used, and the same request is a new one.
    /// </summary>
    /// <param name="asker">Who asks.</param>
    /// <param name="request">The request's frame without its session, its reason or any name its agent gives itself, which tells an identical one.</param>
    /// <param name="reason">The agent's reason.</param>
    /// <param name="waits">Whether the agent waits for the person now.</param>
    /// <param name="decide">Decides, makes and records it.</param>
    /// <param name="waiting">The reply that nobody has answered yet, recorded with why and with the reason the person saw.</param>
    /// <param name="cancellationToken">Cancelled when the agent stops waiting, which withdraws the question only while a call waits for it.</param>
    private async ValueTask<T> FinishedLaterAsync<T>(AskingAgent asker, byte[] request, string reason, bool waits, Func<CancellationToken, ValueTask<T>> decide, Func<string, string, T> waiting, CancellationToken cancellationToken)
        where T : class
    {
        var late = Late(asker, finishes: true, request, reason, waits);
        var key = FinishingKey(late);
#pragma warning disable CA2000 // Never disposed: a lock may cancel it as this call ends, and it holds no timer.
        Finishing mine = new(late, new CancellationTokenSource());
#pragma warning restore CA2000

        while (true)
        {
            var kept = _finishing.GetOrAdd(key, mine);

            if (!ReferenceEquals(kept, mine))
            {
                if (await JoinedAsync(kept).ConfigureAwait(false) is { } told)
                {
                    return told;
                }

                continue;
            }

            var left = late.NextLeft;
            _ = EndedAsync(key, kept, StartedAsync(late, () => decide(kept.Stopped)));
            TaskCompletionSource gaveUp = new(TaskCreationOptions.RunContinuationsAsynchronously);

            await using (cancellationToken.Register(() =>
            {
                // The last call to give up withdraws it, and its refusal is then what comes back.
                if (!kept.Leave(isLeft: false))
                {
                    gaveUp.TrySetResult();
                }
            }).ConfigureAwait(false))
            {
                await Task.WhenAny(kept.Work, left, gaveUp.Task).ConfigureAwait(false);
            }

            if (!kept.Work.IsCompleted && gaveUp.Task.IsCompleted)
            {
                return waiting(NotAnsweredYet, reason);
            }

            if (!kept.Work.IsCompleted)
            {
                kept.Leave(isLeft: true);
            }

            return kept.Work.IsCompleted ? (T)await kept.ToldAsync().ConfigureAwait(false) : waiting(waits ? StaysOpen : NotAnsweredYet, reason);
        }

        // Null for one that decides itself: what this one found is over, asked nobody, or is a value's, which goes to one request.
        async ValueTask<T?> JoinedAsync(Finishing kept)
        {
            if (!kept.TryEnter())
            {
                _finishing.TryRemove(KeyValuePair.Create(key, kept));
                return null;
            }

            var isLeft = true;

            try
            {
                var asking = kept.Late.NextAsking;

                if (!kept.Work.IsCompleted && kept.Question is null)
                {
                    await Task.WhenAny(kept.Work, kept.PassedOn, asking).WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                if (kept.Question is { } question && !kept.Work.IsCompleted)
                {
                    question.Gate.Repeated(question);

                    // What is left of one already answered is a write that takes a moment, or another question.
                    if (!waits && question.Answered.Task.IsCompleted)
                    {
                        await Task.WhenAny(kept.Work, kept.PassedOn, asking).WaitAsync(cancellationToken).ConfigureAwait(false);
                    }
                }

                if (waits && !kept.Work.IsCompleted && late.Call.Remaining(_clock) is { Ticks: > 0 } remaining)
                {
                    await Task.WhenAny(kept.Work, kept.PassedOn).WaitAsync(remaining, _clock, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (TimeoutException)
            {
                // Told below that it stays open.
            }
            catch (OperationCanceledException)
            {
                isLeft = false;
            }
            finally
            {
                kept.Leave(isLeft && !kept.Work.IsCompleted);
            }

            if (kept.PassedOn.IsCompleted)
            {
                return null;
            }

            if (!kept.Work.IsCompleted)
            {
                return waiting(waits && isLeft ? StaysOpen : NotAnsweredYet, kept.Late.Reason);
            }

            if (kept.Question is null)
            {
                _finishing.TryRemove(KeyValuePair.Create(key, kept));
                return null;
            }

            return (T)await kept.ToldAsync().ConfigureAwait(false);
        }
    }

    // Where no call waited for how it ended, that is kept until one is told or its own time ends.
    private async Task EndedAsync<T>(string key, Finishing kept, Task<T> work)
        where T : class
    {
        try
        {
            kept.Ended(await work.ConfigureAwait(false));
        }
        catch (Exception failed)
        {
            kept.Failed(failed);
        }

        if (kept.Question is { } question && kept.IsLeft && !kept.IsTold && question.Until.Remaining(_clock) is { Ticks: > 0 } left)
        {
            await Task.Delay(left, _clock, _lifetime()?.Ended ?? CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        _finishing.TryRemove(KeyValuePair.Create(key, kept));
    }

    // The unlock an agent's call waited for is part of the time its tool gives it, and of the time its request is kept.
    private LateAsk Late(AskingAgent asker, bool finishes, byte[] request, string reason, bool waits)
    {
        var waited = _attached.TryGetValue(asker.ConnectionId, out var attached) ? attached.Waited : TimeSpan.Zero;

        // A name counts only where keypaste recognizes who gives it.
        return new LateAsk(asker.Window, finishes, $"{(IsRecognized(asker) ? asker.Name : null)}\0{Hashed(request)}", reason)
        {
            AgentWaits = waits,
            Call = Deadline.Starting(_clock, waited < _inner.Window ? _inner.Window - waited : TimeSpan.Zero),
            Until = waited > TimeSpan.Zero && _environments is { } environments ? Deadline.Started(_clock, waited, environments.Gate.Limits.KeptFor) : null,
        };
    }

    private static string FinishingKey(LateAsk late) => $"{late.Window}\0{late.Request}";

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

    /// <summary>A request keypaste completes itself, and the calls that wait for how it ends.</summary>
    private sealed class Finishing(LateAsk late, CancellationTokenSource stop)
    {
        private readonly Lock _lock = new();
        private readonly TaskCompletionSource<object> _work = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _passedOn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls = 1;

        internal LateAsk Late => late;

        /// <summary>The question it waits on, or null while it has asked none.</summary>
        internal OpenQuestion? Question => late.Waiting ?? late.Question;

        internal Task<object> Work => _work.Task;

        /// <summary>Completes once it turned out to ask for a value, which its repeats then ask for themselves.</summary>
        internal Task PassedOn => _passedOn.Task;

        /// <summary>Cancelled once every call that waited gave up and none was told that it stays open.</summary>
        internal CancellationToken Stopped => stop.Token;

        internal bool IsLeft { get; private set; }

        /// <summary>Whether a call was told how it ended, or waits to be, so it is over for every request after it.</summary>
        internal bool IsTold { get; private set; }

        internal void Ended(object reply)
        {
            lock (_lock)
            {
                IsTold = _calls > 0;
                _work.TrySetResult(reply);
            }
        }

        internal void Failed(Exception failed)
        {
            lock (_lock)
            {
                IsTold = _calls > 0;
                _work.TrySetException(failed);
            }

            _ = _work.Task.Exception;
        }

        /// <summary>How it ended, for a call that is told.</summary>
        internal Task<object> ToldAsync()
        {
            lock (_lock)
            {
                IsTold = true;
                return _work.Task;
            }
        }

        internal void PassOn()
        {
            lock (_lock)
            {
                // What keeps it open without a call was said of its own question, and a value's goes with its call.
                IsLeft = false;
                _passedOn.TrySetResult();
            }
        }

        /// <summary>Counts one more call, unless it has been stopped or is over. One that comes after it ended is the one that is told.</summary>
        internal bool TryEnter()
        {
            lock (_lock)
            {
                if (stop.IsCancellationRequested || IsTold)
                {
                    return false;
                }

                IsTold = _work.Task.IsCompleted;
                _calls++;
                return true;
            }
        }

        /// <summary>One call waits no more.</summary>
        /// <param name="isLeft">Whether it was told that the question stays open.</param>
        /// <returns>Whether that withdrew it.</returns>
        internal bool Leave(bool isLeft)
        {
            lock (_lock)
            {
                IsLeft |= isLeft && !_passedOn.Task.IsCompleted;

                if (--_calls > 0 || IsLeft || _work.Task.IsCompleted)
                {
                    return false;
                }
            }

            stop.Cancel();
            return true;
        }
    }
}
