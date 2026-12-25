using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Writes every screen of the app to a PNG with a demo vault, for comparing against the design and for
/// <c>scripts/export-screenshots.py</c>. It runs only when KEYPASTE_SCREENS_OUT names a folder, and is skipped otherwise:
/// <code>
/// KEYPASTE_SCREENS_OUT=/tmp/screens bash scripts/verify.sh test Keypaste.Desktop.Tests.Rendering.ScreenExport
/// </code>
/// (PowerShell: <c>$env:KEYPASTE_SCREENS_OUT="$env:TEMP\screens"</c> first.) It writes every screen into a <c>dark</c> folder, as
/// the app starts, and fails a frame holding more than one accent element. Dark is also drawn at 150% and 200%, into <c>zoom-150</c> and <c>zoom-200</c>, where the 200% folders
/// add <c>s-</c> frames on small screens, and in pseudo-locales into a folder each. <see cref="StateExport"/> writes the drawn states
/// a comparison with the design reads. <see cref="ScreenRenderer"/> checks the same frames' layout without a folder.
/// </summary>
// One collection with ScreenRenderer, since both set the walk state ScreenDrawing.Save reads.
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ScreenExport
{
    private const string _variable = "KEYPASTE_SCREENS_OUT";

    private const string _palette = "dark";

    /// <summary>Makes the zoom's folder and sets the system to dark; skips the test unless a folder is named.</summary>
    private static string Prepare(int percent = 100)
    {
        var root = Root();
        InterfaceZoom.Set(percent);
        var output = percent == 100 ? Path.Combine(root, _palette) : Path.Combine(root, $"zoom-{percent}", _palette);
        Directory.CreateDirectory(output);
        SetSystem();
        return output;
    }

    private static string Root()
    {
        var root = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(root), $"{_variable} is not set");
        return root!;
    }

    private static void SetSystem() => PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);

    [Fact]
    public Task Every_screen_is_drawn_to_a_file() => HeadlessSession.On(() => ScreenDrawing.DrawEveryScreen(Prepare()));

    [Theory]
    [InlineData(150)]
    [InlineData(200)]
    public Task Every_screen_is_drawn_to_a_file_at_each_zoom(int percent) => HeadlessSession.On(async () =>
    {
        var output = Prepare(percent);
        ScreenDrawing.DrawEveryScreen(output);
        await ScreenDrawing.DrawAgents(output);
    });

    /// <summary>The whole app in a language that does not exist: right to left, and every word half as long again.</summary>
    [Theory]
    [InlineData("rtl", 100)]
    [InlineData("rtl", 200)]
    [InlineData("long", 100)]
    [InlineData("long", 200)]
    [InlineData("en-US", 100)]
    [InlineData("de-DE", 100)]
    public Task Every_screen_is_drawn_in_a_pseudo_locale(string locale, int percent) => HeadlessSession.On(() =>
    {
        using var pseudo = PseudoLocale.Named(locale);
        ScreenDrawing.DrawEveryScreen(Directory.CreateDirectory(Path.Combine(Prepare(percent), locale)).FullName);
    });

    [Fact]
    public Task The_agents_screen_is_drawn_with_grants_clients_and_tokens() => HeadlessSession.On(() => ScreenDrawing.DrawAgents(Prepare()));
}
