using Microsoft.Win32;
using Tmds.DBus.Protocol;

namespace Keypaste.Desktop;

/// <summary>Whether the tray icon takes the dark ink, because the taskbar or panel it sits on is light.</summary>
/// <remarks>
/// The mark sits unboxed in the tray, so its ink follows the system: on Windows the taskbar's own theme,
/// <c>SystemUsesLightTheme</c>, which can differ from the apps' theme; on Linux the settings portal's <c>color-scheme</c>, where only
/// "prefer light" asks for the dark ink. No preference, no portal and GNOME's top bar, which stays dark whatever the setting, keep
/// the light ink. macOS inks its menu bar's template image itself.
/// </remarks>
internal static class TrayInk
{
    private const string _personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string _service = "org.freedesktop.portal.Desktop";
    private const string _path = "/org/freedesktop/portal/desktop";
    private const string _interface = "org.freedesktop.portal.Settings";
    private const uint _preferLight = 2;

    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(2);

    /// <summary>Reads the system's setting.</summary>
    /// <param name="linuxBus">The session bus on Linux, or null.</param>
    /// <returns>Whether the tray is light, so the icon takes the dark ink; false where the system does not say.</returns>
    internal static async Task<bool> IsDarkAsync(string? linuxBus)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsTaskbarIsLight();
        }

        return OperatingSystem.IsLinux() && linuxBus is not null && await LinuxPrefersLightAsync(linuxBus).ConfigureAwait(false);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool WindowsTaskbarIsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_personalize);
        return key?.GetValue("SystemUsesLightTheme") is int light && light == 1;
    }

    private static async Task<bool> LinuxPrefersLightAsync(string address)
    {
        try
        {
            using var connection = new DBusConnection(address);
            await connection.ConnectAsync().ConfigureAwait(false);
            return await ColorSchemeAsync(connection).WaitAsync(_bound).ConfigureAwait(false) == _preferLight;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or ObjectDisposedException or IOException or TimeoutException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private static Task<uint> ColorSchemeAsync(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(_service, _path, _interface, "Read", "ss");
        writer.WriteString("org.freedesktop.appearance");
        writer.WriteString("color-scheme");

        return connection.CallMethodAsync(
            writer.CreateMessage(),
            static (Message message, object? _) => ReadUInt(message.GetBodyReader().ReadVariantValue()),
            null);
    }

    // Read wraps the value in a second variant.
    private static uint ReadUInt(VariantValue value) =>
        value.Type == VariantValueType.Variant ? ReadUInt(value.GetVariantValue()) : value.GetUInt32();
}
