using Tmds.DBus.Protocol;

namespace Keypaste.Desktop.Platform;

/// <summary>One Linux message bus listened to for as long as the app runs: a connection that drops is made again and listened on anew.</summary>
internal sealed class BusLine : IDisposable
{
    private static readonly TimeSpan _firstWait = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _longestWait = TimeSpan.FromSeconds(30);

    private static readonly Task _never = new TaskCompletionSource().Task;

    private readonly string? _address;
    private readonly Func<DBusConnection, Task<bool>> _listen;
    private readonly Action _silent;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _ended = new();
    private readonly CancellationToken _untilEnded;
    private DBusConnection? _connection;
    private bool _disposed;

    /// <param name="address">The bus's address, or null for none.</param>
    /// <param name="listen">Sets up what to hear on a new connection, and says whether anything on it answered.</param>
    /// <param name="silent">Called when nothing is heard any more: no bus answered, or its connection dropped.</param>
    internal BusLine(string? address, Func<DBusConnection, Task<bool>> listen, Action silent)
    {
        _address = address;
        _listen = listen;
        _silent = silent;

        // Read once: the source gives no token after it is disposed, as when the app quits while the bus is asked.
        _untilEnded = _ended.Token;
    }

    /// <summary>
    /// Completes once the bus has answered or failed to. One with nothing to hear isn't asked again; one whose connection ended while it was
    /// asked is, as after any other drop.
    /// </summary>
    internal async Task StartAsync()
    {
        var (heard, dropped) = await ListenAsync().ConfigureAwait(false);

        if (!heard)
        {
            _silent();
        }

        if (heard || dropped.IsCompleted)
        {
            _ = KeepAsync(dropped, _untilEnded);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connection?.Dispose();
        }

        _ended.Cancel();
        _ended.Dispose();
    }

    // The library also drops a connection whose handler or reader throws, so that ends here too, and not in silence.
    private async Task KeepAsync(Task dropped, CancellationToken ended)
    {
        try
        {
            while (true)
            {
                await dropped.ConfigureAwait(false);
                _silent();
                var heard = false;

                for (var wait = _firstWait; !heard; wait = wait * 2 < _longestWait ? wait * 2 : _longestWait)
                {
                    await Task.Delay(wait, ended).ConfigureAwait(false);
                    (heard, dropped) = await ListenAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The app is quitting.
        }
    }

    /// <returns>Whether anything on the bus answered, and a task complete once the connection has ended, which it may have already; one that never completes where none was made.</returns>
    private async Task<(bool Heard, Task Dropped)> ListenAsync()
    {
        if (string.IsNullOrEmpty(_address))
        {
            return (false, _never);
        }

        DBusConnection? connection = null;
        Task? dropped = null;

        try
        {
            connection = new DBusConnection(_address);

            lock (_gate)
            {
                if (_disposed)
                {
                    connection.Dispose();
                    return (false, _never);
                }

                _connection = connection;
            }

            await connection.ConnectAsync().ConfigureAwait(false);

            // Asked for before anything is heard: a connection already disposed by then no longer says.
            dropped = connection.DisconnectedAsync();

            if (await _listen(connection).ConfigureAwait(false))
            {
                return (true, dropped);
            }
        }
        catch (Exception ex) when (Unanswered(ex))
        {
            // Nothing listens at the address, or it went while it was asked.
        }

        // Looked at before the connection is let go of here, which ends it too, and given a moment: what was asked can fail before the drop shows.
        if (dropped is not null)
        {
            await dropped.WaitAsync(_firstWait).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        var ended = dropped is { IsCompleted: true };
        connection?.Dispose();
        return (false, ended ? Task.CompletedTask : _never);
    }

    /// <summary>Whether <paramref name="ex"/> is a bus, or a service on it, that didn't answer.</summary>
    internal static bool Unanswered(Exception ex) =>
        ex is DBusExceptionBase or ObjectDisposedException or IOException or InvalidOperationException or ArgumentException;
}
