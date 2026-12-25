using Tmds.DBus.Protocol;

namespace Keypaste.Desktop.Platform;

/// <summary>Picks this platform's sleep and screen lock signals.</summary>
internal static class PlatformAway
{
    /// <summary>macOS's power and session notices, Windows's, or Linux's login manager and screen lockers.</summary>
    internal static ISystemAway ForThisProcess() =>
        OperatingSystem.IsMacOS() ? new MacSystemAway()
        : OperatingSystem.IsWindows() ? new WindowsSystemAway()
        : OperatingSystem.IsLinux() ? new LinuxSystemAway(DBusAddress.System, DBusAddress.Session)
        : new NoSystemAway();
}
