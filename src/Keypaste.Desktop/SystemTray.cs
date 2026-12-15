using Tmds.DBus.Protocol;

namespace Keypaste.Desktop;

/// <summary>Whether the desktop shows the app's icon in a menu bar or tray, where keypaste can keep running with its window closed.</summary>
/// <remarks>
/// macOS's menu bar and Windows' notification area always do. A Linux desktop does only while a StatusNotifierWatcher owns its name on the session
/// bus, as KDE and GNOME with the AppIndicator extension do; with none, an icon would never show and a closed window could not come back.
/// </remarks>
internal static class SystemTray
{
    private const string _watcher = "org.kde.StatusNotifierWatcher";
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(2);

    /// <summary>Asks the desktop whether it shows tray icons.</summary>
    /// <param name="linuxBus">The session bus on Linux, or null.</param>
    internal static async Task<bool> HostsIconsAsync(string? linuxBus)
    {
        if (!OperatingSystem.IsLinux())
        {
            return true;
        }

        if (linuxBus is null)
        {
            return false;
        }

        try
        {
            using var connection = new DBusConnection(linuxBus);
            await connection.ConnectAsync().ConfigureAwait(false);
            return await NameHasOwnerAsync(connection).WaitAsync(_bound).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or ObjectDisposedException or IOException or TimeoutException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private static Task<bool> NameHasOwnerAsync(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner", "s");
        writer.WriteString(_watcher);

        return connection.CallMethodAsync(writer.CreateMessage(), static (Message message, object? _) => message.GetBodyReader().ReadBool(), null);
    }
}
