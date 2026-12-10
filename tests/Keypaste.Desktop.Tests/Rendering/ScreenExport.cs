using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Writes every screen of the app to a PNG with a demo vault, for comparing against the design and for
/// <c>scripts/export-screenshots.py</c>. It runs only when KEYPASTE_SCREENS_OUT names a folder, and is skipped otherwise:
/// <code>
/// KEYPASTE_SCREENS_OUT=/tmp/screens bash scripts/verify.sh test Keypaste.Desktop.Tests.Rendering.ScreenExport
/// </code>
/// (PowerShell: <c>$env:KEYPASTE_SCREENS_OUT="$env:TEMP\screens"</c> first.) It writes every screen
/// four times, into <c>dark</c>, <c>light</c>, <c>high-contrast-dark</c> and <c>high-contrast-light</c>
/// folders, with the system set to each and no theme chosen, as the app starts, and fails a frame holding more than one accent element. Dark and light
/// are also drawn at 150% and 200%, into <c>zoom-150</c> and <c>zoom-200</c>, where the 200% folders add <c>s-</c> frames on small screens,
/// and in pseudo-locales into a folder each. <see cref="ScreenRenderer"/> checks the same frames' layout without a folder.
/// </summary>
// One collection with ScreenRenderer, since both set the walk state ScreenDrawing.Save reads.
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ScreenExport
{
    private const string _variable = "KEYPASTE_SCREENS_OUT";

    /// <summary>Makes the palette's folder and sets the system to it; skips the test unless a folder is named.</summary>
    private static string Prepare(string palette, int percent = 100)
    {
        var root = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(root), $"{_variable} is not set");
        InterfaceZoom.Set(percent);
        var output = percent == 100 ? Path.Combine(root!, palette) : Path.Combine(root!, $"zoom-{percent}", palette);
        Directory.CreateDirectory(output);
        PlatformTheme.Set(
            palette.EndsWith("light", StringComparison.Ordinal) ? Avalonia.Platform.PlatformThemeVariant.Light : Avalonia.Platform.PlatformThemeVariant.Dark,
            palette.StartsWith("high-contrast", StringComparison.Ordinal) ? Avalonia.Platform.ColorContrastPreference.High : Avalonia.Platform.ColorContrastPreference.NoPreference);
        return output;
    }

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    [InlineData("high-contrast-dark")]
    [InlineData("high-contrast-light")]
    public Task Every_screen_is_drawn_to_a_file(string palette) => HeadlessSession.On(() => ScreenDrawing.DrawEveryScreen(Prepare(palette)));

    [Theory]
    [InlineData(150, "dark")]
    [InlineData(150, "light")]
    [InlineData(200, "dark")]
    [InlineData(200, "light")]
    public Task Every_screen_is_drawn_to_a_file_at_each_zoom(int percent, string palette) => HeadlessSession.On(async () =>
    {
        var output = Prepare(palette, percent);
        ScreenDrawing.DrawEveryScreen(output);
        await ScreenDrawing.DrawAgents(output);
    });

    /// <summary>The whole app in a language that does not exist: right to left, and every word half as long again.</summary>
    [Theory]
    [InlineData("rtl", 100, "dark")]
    [InlineData("rtl", 100, "light")]
    [InlineData("rtl", 200, "dark")]
    [InlineData("rtl", 200, "light")]
    [InlineData("long", 100, "dark")]
    [InlineData("long", 100, "light")]
    [InlineData("long", 200, "dark")]
    [InlineData("long", 200, "light")]
    [InlineData("en-US", 100, "dark")]
    [InlineData("en-US", 100, "light")]
    [InlineData("de-DE", 100, "dark")]
    public Task Every_screen_is_drawn_in_a_pseudo_locale(string locale, int percent, string palette) => HeadlessSession.On(() =>
    {
        using var pseudo = PseudoLocale.Named(locale);
        ScreenDrawing.DrawEveryScreen(Directory.CreateDirectory(Path.Combine(Prepare(palette, percent), locale)).FullName);
    });

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    [InlineData("high-contrast-dark")]
    [InlineData("high-contrast-light")]
    public Task The_agents_screen_is_drawn_with_grants_clients_and_tokens(string palette) => HeadlessSession.On(() => ScreenDrawing.DrawAgents(Prepare(palette)));
}
