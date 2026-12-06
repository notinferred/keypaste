using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp.Tools;

/// <summary>Tells a client that asked for progress that a call is alive, so its request timeout resets while a person answers.</summary>
internal sealed class Heartbeat : IDisposable
{
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _stop;
    private readonly Task _beating;

    private Heartbeat(CancellationTokenSource stop, Task beating)
    {
        _stop = stop;
        _beating = beating;
    }

    /// <summary>Starts beating for one call, when its client asked for progress.</summary>
    /// <param name="request">The call.</param>
    /// <param name="cancellationToken">Ends the beat with the call.</param>
    /// <returns>The heartbeat, or null when the client asked for no progress.</returns>
    internal static Heartbeat? Start(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        if (request.Params?.ProgressToken is not { } token || request.Server is not { } server)
        {
            return null;
        }

        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        return new Heartbeat(stop, BeatAsync(server, token, stop.Token));
    }

    private static async Task BeatAsync(McpServer server, ProgressToken token, CancellationToken stop)
    {
        var beats = 0;

        try
        {
            while (true)
            {
                await Task.Delay(_interval, stop).ConfigureAwait(false);
                beats++;
                await server.NotifyProgressAsync(
                    token,
                    new ProgressNotificationValue { Progress = beats, Message = "keypaste: still waiting for the person or the command" },
                    cancellationToken: stop).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Stopped, or the client went away: progress is a courtesy, never a reason to fail the call.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _ = _beating.ContinueWith(_ => _stop.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }
}
