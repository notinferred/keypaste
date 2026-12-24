using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace Keypaste.Desktop.Platform;

/// <summary>Linux's sleep notice from the login manager, held off until keypaste has locked, and the screen lock from it or from the desktop's own locker.</summary>
/// <remarks>
/// The login manager is systemd's or elogind's <c>org.freedesktop.login1</c>; without one Linux says nothing about sleep. It passes a screen
/// lock on only when the desktop reports one to it, and says nothing about whether this desktop does, so <see cref="TellsScreenLock"/> can be
/// true where no lock is ever heard. Cinnamon, MATE and Xfce say so on the session bus themselves. A bus that drops, or a login manager that
/// restarts, is listened to again; nothing is heard in between, and both properties say so.
/// </remarks>
internal sealed class LinuxSystemAway : ISystemAway
{
    private const string _login = "org.freedesktop.login1";
    private const string _loginPath = "/org/freedesktop/login1";
    private const string _manager = "org.freedesktop.login1.Manager";
    private const string _session = "org.freedesktop.login1.Session";
    private const string _properties = "org.freedesktop.DBus.Properties";
    private const string _lockedHint = "LockedHint";
    // The login manager waits 5 seconds unless a computer sets InhibitDelayMaxSec, and sleeps then whoever still holds it.
    private static readonly TimeSpan _holdsSleepFor = TimeSpan.FromSeconds(4);

    private const string _why = "Locking the open vaults";

    private static readonly (string Service, string Path)[] _lockers =
    [
        ("org.cinnamon.ScreenSaver", "/org/cinnamon/ScreenSaver"),
        ("org.mate.ScreenSaver", "/org/mate/ScreenSaver"),
        ("org.xfce.ScreenSaver", "/org/xfce/ScreenSaver"),
    ];

    private readonly BusLine _systemBus;
    private readonly BusLine _sessionBus;
    private readonly Action<Action> _post;
    private readonly SleepHold _hold = new();
    private volatile bool _loginTellsSleep = true;
    private volatile bool _loginTellsLock = true;
    private volatile bool _lockerTellsLock;

    /// <param name="systemBus">The system bus's address, or null for none.</param>
    /// <param name="sessionBus">The session bus's address, or null for none.</param>
    /// <param name="post">The hop to the UI thread; the running app's unless a test gives another.</param>
    internal LinuxSystemAway(string? systemBus, string? sessionBus, Action<Action>? post = null)
    {
        _systemBus = new BusLine(systemBus, HearLoginAsync, OnLoginSilent);
        _sessionBus = new BusLine(sessionBus, HearLockersAsync, () => _lockerTellsLock = false);
        _post = post ?? UiThread.Post;
    }

    public bool TellsSleep => _loginTellsSleep;

    public bool TellsScreenLock => _loginTellsLock || _lockerTellsLock;

    /// <summary>Completes once both buses have answered or failed to.</summary>
    internal Task Listening { get; private set; } = Task.CompletedTask;

    public event Func<Task>? Sleeping;

    public event Action? ScreenLocked;

    public void Start() => Listening = ListenAsync();

    public void Dispose()
    {
        _hold.Dispose();
        _systemBus.Dispose();
        _sessionBus.Dispose();
    }

    // The session bus first, so a screen lock only it tells of isn't denied while it is still being asked.
    private async Task ListenAsync()
    {
        await _sessionBus.StartAsync().ConfigureAwait(false);
        await _systemBus.StartAsync().ConfigureAwait(false);
    }

    private async Task<bool> HearLoginAsync(DBusConnection connection)
    {
        _loginTellsSleep = await AnswersAsync(() => HearSleepAsync(connection)).ConfigureAwait(false);
        _loginTellsLock = await AnswersAsync(() => HearSessionAsync(connection)).ConfigureAwait(false);
        return _loginTellsSleep || _loginTellsLock;
    }

    private async Task<bool> HearLockersAsync(DBusConnection connection)
    {
        var tells = false;

        foreach (var (service, path) in _lockers)
        {
            tells |= await AnswersAsync(() => HearLockerAsync(connection, service, path)).ConfigureAwait(false);
        }

        // Kept with none there too, since a locker can start after keypaste.
        _lockerTellsLock = tells;
        return true;
    }

    // With no sleep to hear of, a hold would only make the computer wait for nothing.
    private void OnLoginSilent()
    {
        _loginTellsSleep = false;
        _loginTellsLock = false;
        _ = _hold.LetGoAfterAsync(null, TimeSpan.Zero);
    }

    private static async Task<bool> AnswersAsync(Func<Task<bool>> listen)
    {
        try
        {
            return await listen().ConfigureAwait(false);
        }
        catch (Exception ex) when (BusLine.Unanswered(ex))
        {
            return false;
        }
    }

    private async Task<bool> HearSleepAsync(DBusConnection connection)
    {
        await connection.WatchSignalAsync(
            _login, _loginPath, _manager, "PrepareForSleep", ReadBool, signal => OnPrepareForSleep(connection, signal), ObserverFlags.EmitOnOwnerChanged, false, null).ConfigureAwait(false);
        await HoldSleepAsync(connection).ConfigureAwait(false);
        return true;
    }

    private void OnPrepareForSleep(DBusConnection connection, Notification<bool> signal)
    {
        if (!signal.HasValue)
        {
            // A login manager that restarts forgets the hold it gave, so the bus is let go of and listened to anew.
            _ = Task.Run(connection.Dispose);
            return;
        }

        if (signal.Value)
        {
            _post(() => _ = _hold.LetGoAfterAsync(Sleeping, _holdsSleepFor));
        }
        else
        {
            _ = AnswersAsync(async () =>
            {
                await HoldSleepAsync(connection).ConfigureAwait(false);
                return true;
            });
        }
    }

    // Closing the handle the login manager gives is what lets the computer sleep; each wake takes another.
    private async Task HoldSleepAsync(DBusConnection connection) => _hold.Take(await InhibitAsync(connection).ConfigureAwait(false));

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

        await connection.WatchSignalAsync(_login, path, _session, "Lock", signal => OnScreenLock(!signal.IsCompletion), ObserverFlags.None, false, null).ConfigureAwait(false);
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

    // A reader that throws ends its watch, so each looks first whether the signal carries what it reads.
    private static bool ReadBool(Message message, object? state)
    {
        if (message.SignatureAsString != "b")
        {
            return false;
        }

        var reader = message.GetBodyReader();
        return reader.ReadBool();
    }

    private static bool ReadLockedHint(Message message, object? state)
    {
        if (message.SignatureAsString != "sa{sv}as")
        {
            return false;
        }

        var reader = message.GetBodyReader();
        return reader.ReadString() == _session
            && reader.ReadDictionaryOfStringToVariantValue().TryGetValue(_lockedHint, out var hint)
            && hint.Type == VariantValueType.Bool
            && hint.GetBool();
    }
}
