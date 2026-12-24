using Tmds.DBus.Protocol;

namespace Keypaste.Desktop.Platform;

/// <summary>One Linux message bus listened to for as long as the app runs: a connection that drops is made again and listened on anew.</summary>
internal sealed class BusLine : IDisposable
{
    private static readonly TimeSpan _firstWait = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _longestWait = TimeSpan.FromSeconds(30);

    private readonly string? _address;
    private readonly Func<DBusConnection, Task<bool>> _listen;
    private readonly Action _silent;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _ended = new();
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
    }

    /// <summary>Completes once the bus has answered or failed to. A bus that didn't answer here isn't asked again: this computer has none to hear.</summary>
    internal async Task StartAsync()
    {
        if (await ListenAsync().ConfigureAwait(false) is { } connection)
        {
            _ = KeepAsync(connection, _ended.Token);
        }
        else
        {
            _silent();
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
    private async Task KeepAsync(DBusConnection connection, CancellationToken ended)
    {
        try
        {
            while (true)
            {
                await connection.DisconnectedAsync().ConfigureAwait(false);
                _silent();
                DBusConnection? next = null;

                for (var wait = _firstWait; next is null; wait = wait * 2 < _longestWait ? wait * 2 : _longestWait)
                {
                    await Task.Delay(wait, ended).ConfigureAwait(false);
                    next = await ListenAsync().ConfigureAwait(false);
                }

                connection = next;
            }
        }
        catch (OperationCanceledException)
        {
            // The app is quitting.
        }
    }

    private async Task<DBusConnection?> ListenAsync()
    {
        if (string.IsNullOrEmpty(_address))
        {
            return null;
        }

        DBusConnection? connection = null;

        try
        {
            connection = new DBusConnection(_address);

            lock (_gate)
            {
                if (_disposed)
                {
                    connection.Dispose();
                    return null;
                }

                _connection = connection;
            }

            await connection.ConnectAsync().ConfigureAwait(false);

            if (await _listen(connection).ConfigureAwait(false))
            {
                return connection;
            }
        }
        catch (Exception ex) when (Unanswered(ex))
        {
            // Nothing listens at the address, or it went while it was asked.
        }

        connection?.Dispose();
        return null;
    }

    /// <summary>Whether <paramref name="ex"/> is a bus, or a service on it, that didn't answer.</summary>
    internal static bool Unanswered(Exception ex) =>
        ex is DBusExceptionBase or ObjectDisposedException or IOException or InvalidOperationException or ArgumentException;
}
