using Avalonia.Styling;

namespace Keypaste.Desktop.Platform;

/// <summary>The palette for the system's contrast preference, inheriting every resource it does not change from dark.</summary>
internal static class HighContrast
{
    public static readonly ThemeVariant Dark = new("HighContrastDark", ThemeVariant.Dark);
}
