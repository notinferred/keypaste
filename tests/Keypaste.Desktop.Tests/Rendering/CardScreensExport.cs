using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Draws the card family under the design's shot numbers, for comparing the built cards with the drawn ones. It runs only when
/// KEYPASTE_CARD_SCREENS_OUT names a folder:
/// <code>
/// KEYPASTE_CARD_SCREENS_OUT=/tmp/cards bash scripts/verify.sh test Keypaste.Desktop.Tests.Rendering.CardScreensExport
/// </code>
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class CardScreensExport
{
    private const string _variable = "KEYPASTE_CARD_SCREENS_OUT";

    [Fact]
    public Task Every_card_is_drawn_under_its_shot_number() => HeadlessSession.On(() =>
    {
        var root = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(root), $"{_variable} is not set");
        Directory.CreateDirectory(root!);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark, Avalonia.Platform.ColorContrastPreference.NoPreference);
        ScreenDrawing.DrawCards(root!);
    });
}
