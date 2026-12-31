using Avalonia.Platform;
using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>Draws the generator's window in each state to files, at 100% and 200% and on a system set to high contrast, when <c>KEYPASTE_GENERATOR_SCREENS_OUT</c> names a folder.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class GeneratorScreensExport
{
    private const string _variable = "KEYPASTE_GENERATOR_SCREENS_OUT";

    [Theory]
    [InlineData("100", 100, ColorContrastPreference.NoPreference)]
    [InlineData("200", 200, ColorContrastPreference.NoPreference)]
    [InlineData("high-contrast", 100, ColorContrastPreference.High)]
    public Task The_generators_states_are_drawn_to_files(string folder, int percent, ColorContrastPreference contrast) => HeadlessSession.On(() =>
    {
        var root = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(root), $"{_variable} is not set");
        InterfaceZoom.Set(percent);
        PlatformTheme.Set(PlatformThemeVariant.Dark, contrast);

        try
        {
            ScreenDrawing.DrawGenerator(Directory.CreateDirectory(Path.Combine(root!, folder)).FullName);
        }
        finally
        {
            PlatformTheme.Set(PlatformThemeVariant.Dark);
            InterfaceZoom.ActualSize();
        }
    });
}
