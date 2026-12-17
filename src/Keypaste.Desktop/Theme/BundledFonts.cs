using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Keypaste.Desktop.Theme;

/// <summary>Makes the bundled Gantari the font Avalonia falls back to, so text no style names a face for draws as the app's does on every system.</summary>
public static class BundledFonts
{
    /// <summary>The bundled Gantari, as <c>KpSans</c> in Theme/Tokens.axaml names it.</summary>
    public const string Sans = "avares://keypaste-app/Assets/Fonts#Gantari";

    /// <summary>Sets the bundled Gantari as the default family, and on macOS draws text unhinted.</summary>
    /// <remarks>
    /// On macOS Skia rasterizes hinted text through Core Graphics' font smoothing, which thickens every stroke; the design is drawn
    /// with smoothing off (<c>-webkit-font-smoothing: antialiased</c>), and Skia draws unhinted text without it.
    /// </remarks>
    /// <param name="builder">The app being configured.</param>
    /// <returns>The same builder.</returns>
    public static AppBuilder WithBundledFonts(this AppBuilder builder)
    {
        if (OperatingSystem.IsMacOS())
        {
            TemplatedControl.TemplateAppliedEvent.AddClassHandler<TopLevel>((topLevel, _) =>
            {
                TextOptions.SetTextRenderingMode(topLevel, TextRenderingMode.Antialias);
                TextOptions.SetTextHintingMode(topLevel, TextHintingMode.None);
            });
        }

        return builder.With(new FontManagerOptions { DefaultFamilyName = Sans });
    }
}
