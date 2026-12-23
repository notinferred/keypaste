using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace Keypaste.Desktop.Platform;

/// <summary>Linux's sleep notice from the login manager, held off until keypaste has locked, and the screen lock from it or from the desktop's own locker.</summary>
/// <remarks>
/// The login manager is systemd's or elogind's <c>org.freedesktop.login1</c>; without one Linux says nothing about sleep. GNOME and
/// KDE tell it when their screens lock; Cinnamon, MATE and Xfce say so on the session bus themselves. A locker that tells neither, such as one
/// started by a window manager's own shortcut, is one keypaste never hears.
/// </remarks>
internal sealed class LinuxSystemAway : ISystemAway
{
    private const string _login = "org.freedesktop.login1";
    private const string _loginPath = "/org/freedesktop/login1";
    private const string _manager = "org.freedesktop.login1.Manager";
    private const string _session = "org.freedesktop.login1.Session";
    private const string _properties = "org.freedesktop.DBus.Properties";
    private const string _lockedHint = "LockedHint";
    private const string _why = "Locking the open vaults";

    private static readonly (string Service, string Path)[] _lockers =
    [
        ("org.cinnamon.ScreenSaver", "/org/cinnamon/ScreenSaver"),
        ("org.mate.ScreenSaver", "/org/mate/ScreenSaver"),
        ("org.xfce.ScreenSaver", "/org/xfce/ScreenSaver"),
    ];

    private readonly string? _systemBus;
    private readonly string? _sessionBus;
    private readonly Action<Action> _post;
    private readonly Lock _gate = new();
    private DBusConnection? _onSystem;
    private DBusConnection? _onSession;
    private SafeFileHandle? _hold;
    private bool _disposed;

    /// <param name="systemBus">The system bus's address, or null for none.</param>
    /// <param name="sessionBus">The session bus's address, or null for none.</param>
    /// <param name="post">The hop to the UI thread; the running app's unless a test gives another.</param>
    internal LinuxSystemAway(string? systemBus, string? sessionBus, Action<Action>? post = null)
    {
        _systemBus = systemBus;
        _sessionBus = sessionBus;
        _post = post ?? UiThread.Post;
    }

    public bool TellsSleep { get; private set; } = true;

    public bool TellsScreenLock { get; private set; } = true;

    /// <summary>Completes once both buses have answered or failed to.</summary>
    internal Task Listening { get; private set; } = Task.CompletedTask;

    public event Action? Sleeping;

    public event Action? ScreenLocked;

    public void Start() => Listening = ListenAsync();

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _hold?.Dispose();
            _hold = null;
            _onSystem?.Dispose();
            _onSession?.Dispose();
        }
    }

    private async Task ListenAsync()
    {
        var sleep = false;
        var screen = false;

        if (await ConnectAsync(_systemBus, connection => _onSystem = connection).ConfigureAwait(false) is { } system)
        {
            sleep = await AnswersAsync(() => HearSleepAsync(system)).ConfigureAwait(false);
            screen = await AnswersAsync(() => HearSessionAsync(system)).ConfigureAwait(false);
        }

        if (await ConnectAsync(_sessionBus, connection => _onSession = connection).ConfigureAwait(false) is { } session)
        {
            foreach (var (service, path) in _lockers)
            {
                screen |= await AnswersAsync(() => HearLockerAsync(session, service, path)).ConfigureAwait(false);
            }
        }

        TellsSleep = sleep;
        TellsScreenLock = screen;
    }

    private async Task<DBusConnection?> ConnectAsync(string? address, Action<DBusConnection> keep)
    {
        if (string.IsNullOrEmpty(address))
        {
            return null;
        }

        try
        {
            var connection = new DBusConnection(address);

            lock (_gate)
            {
                if (_disposed)
                {
                    connection.Dispose();
                    return null;
                }

                keep(connection);
            }

            await connection.ConnectAsync().ConfigureAwait(false);
            return connection;
        }
        catch (Exception ex) when (Unanswered(ex))
        {
            return null;
        }
    }

    private static async Task<bool> AnswersAsync(Func<Task<bool>> listen)
    {
        try
        {
            return await listen().ConfigureAwait(false);
        }
        catch (Exception ex) when (Unanswered(ex))
        {
            return false;
        }
    }

    private static bool Unanswered(Exception ex) =>
        ex is DBusExceptionBase or ObjectDisposedException or IOException or InvalidOperationException or ArgumentException;

    private async Task<bool> HearSleepAsync(DBusConnection connection)
    {
        await connection.WatchSignalAsync(
            _login, _loginPath, _manager, "PrepareForSleep", ReadBool, OnPrepareForSleep, ObserverFlags.None, false, null).ConfigureAwait(false);
        await HoldSleepAsync(connection).ConfigureAwait(false);
        return true;
    }

    private void OnPrepareForSleep(Notification<bool> signal)
    {
        if (!signal.HasValue)
        {
            return;
        }

        if (signal.Value)
        {
            _post(LockThenLetSleep);
        }
        else if (_onSystem is { } connection)
        {
            _ = AnswersAsync(async () =>
            {
                await HoldSleepAsync(connection).ConfigureAwait(false);
                return true;
            });
        }
    }

    private void LockThenLetSleep()
    {
        try
        {
            Sleeping?.Invoke();
        }
        finally
        {
            lock (_gate)
            {
                _hold?.Dispose();
                _hold = null;
            }
        }
    }

    // Closing the handle the login manager gives is what lets the computer sleep; each wake takes another.
    private async Task HoldSleepAsync(DBusConnection connection)
    {
        var hold = await InhibitAsync(connection).ConfigureAwait(false);

        lock (_gate)
        {
            _hold?.Dispose();
            _hold = hold;

            if (_disposed)
            {
                _hold?.Dispose();
                _hold = null;
            }
        }
    }

    private static Task<SafeFileHandle> InhibitAsync(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(_login, _loginPath, _manager, "Inhibit", "ssss");
        writer.WriteString("sleep");
        writer.WriteString("keypaste");
        writer.WriteString(_why);
        writer.WriteString("delay");

        return connection.CallMethodAsync(
            writer.CreateMessage(),
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                return reader.ReadHandle<SafeFileHandle>()!;
            },
            null);
    }

    private async Task<bool> HearSessionAsync(DBusConnection connection)
    {
        var path = await SessionPathAsync(connection).ConfigureAwait(false);

        await connection.WatchSignalAsync(_login, path, _session, "Lock", signal => OnScreenLock(signal.Exception is null), ObserverFlags.None, false, null).ConfigureAwait(false);
        await connection.WatchSignalAsync(_login, path, _properties, "PropertiesChanged", ReadLockedHint, OnLocked, ObserverFlags.None, false, null).ConfigureAwait(false);
        return true;
    }

    // An app started by the desktop's own service manager runs outside its login session, where only "auto" still finds the person's.
    private static Task<string> SessionPathAsync(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(_login, _loginPath, _manager, "GetSession", "s");
        writer.WriteString(Environment.GetEnvironmentVariable("XDG_SESSION_ID") is { Length: > 0 } id ? id : "auto");

        return connection.CallMethodAsync(
            writer.CreateMessage(),
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                return reader.ReadObjectPathAsString();
            },
            null);
    }

    private async Task<bool> HearLockerAsync(DBusConnection connection, string service, string path)
    {
        await connection.WatchSignalAsync(service, path, service, "ActiveChanged", ReadBool, OnLocked, ObserverFlags.None, false, null).ConfigureAwait(false);
        return await HasOwnerAsync(connection, service).ConfigureAwait(false);
    }

    private static Task<bool> HasOwnerAsync(DBusConnection connection, string service)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner", "s");
        writer.WriteString(service);
        return connection.CallMethodAsync(writer.CreateMessage(), ReadBool, null);
    }

    private void OnLocked(Notification<bool> signal) => OnScreenLock(signal.HasValue && signal.Value);

    private void OnScreenLock(bool locked)
    {
        if (locked)
        {
            _post(() => ScreenLocked?.Invoke());
        }
    }

    private static bool ReadBool(Message message, object? state)
    {
        var reader = message.GetBodyReader();
        return reader.ReadBool();
    }

    private static bool ReadLockedHint(Message message, object? state)
    {
        var reader = message.GetBodyReader();
        return reader.ReadString() == _session
            && reader.ReadDictionaryOfStringToVariantValue().TryGetValue(_lockedHint, out var hint)
            && hint.GetBool();
    }
}
