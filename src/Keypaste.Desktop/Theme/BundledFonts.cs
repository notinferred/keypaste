using Avalonia;
using Avalonia.Media;

namespace Keypaste.Desktop.Theme;

/// <summary>Makes the bundled Inter the font Avalonia falls back to, so text no style names a face for draws as the app's does on every system.</summary>
public static class BundledFonts
{
    /// <summary>The bundled Inter, as <c>KpSans</c> in Theme/Tokens.axaml names it.</summary>
    public const string Sans = "avares://keypaste-app/Assets/Fonts#Inter";

    /// <summary>Sets the bundled Inter as the default family.</summary>
    /// <param name="builder">The app being configured.</param>
    /// <returns>The same builder.</returns>
    public static AppBuilder WithBundledFonts(this AppBuilder builder) =>
        builder.With(new FontManagerOptions { DefaultFamilyName = Sans });
}
