using System.Reflection;
using Avalonia;
using Avalonia.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The operating system's light or dark setting and contrast preference as the headless platform reports them; the app stays
/// dark under either setting and follows the contrast preference.
/// </summary>
/// <remarks>
/// Raised the way a platform raises it, through the settings' own change notification, so the
/// application takes it up by the path a real desktop's setting takes. The session starts dark with no contrast preference.
/// </remarks>
internal static class PlatformTheme
{
    /// <param name="variant">Light or dark.</param>
    /// <param name="contrast">The contrast preference.</param>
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
