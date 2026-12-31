using System.Reflection;
using Avalonia;
using Avalonia.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The operating system's light or dark setting as the headless platform reports it; the app stays dark under either.
/// </summary>
/// <remarks>
/// Raised the way a platform raises it, through the settings' own change notification, so the
/// application takes it up by the path a real desktop's setting takes. The session starts dark.
/// </remarks>
internal static class PlatformTheme
{
    /// <param name="variant">Light or dark.</param>
    /// <param name="contrast">Whether the system asks for high contrast.</param>
    internal static void Set(PlatformThemeVariant variant, ColorContrastPreference contrast = ColorContrastPreference.NoPreference)
    {
        var settings = Application.Current?.PlatformSettings;
        Assert.True(settings is not null, "the application has no platform settings yet");

        var raise = settings.GetType().GetMethod(
            "OnColorValuesChanged",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            [typeof(PlatformColorValues)]);

        Assert.True(raise is not null, "Avalonia's platform settings no longer raise OnColorValuesChanged; raise the change another way");
        var values = new PlatformColorValues { ThemeVariant = variant, ContrastPreference = contrast };
        raise.Invoke(settings, [values]);
    }
}
