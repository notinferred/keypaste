using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Writes every screen of the app to a PNG with a demo vault, for comparing against the design and for
/// <c>scripts/export-screenshots.py</c>. It runs only when KEYPASTE_SCREENS_OUT names a folder, and is skipped otherwise:
/// <code>
/// KEYPASTE_SCREENS_OUT=/tmp/screens bash scripts/verify.sh test Keypaste.Desktop.Tests.Rendering.ScreenExport
/// </code>
/// (PowerShell: <c>$env:KEYPASTE_SCREENS_OUT="$env:TEMP\screens"</c> first.) It writes every screen into a <c>dark</c> and a
/// <c>high-contrast-dark</c> folder, with the system's contrast preference set to each, as the app starts, and fails a frame holding
/// more than one accent element. Dark is also drawn at 150% and 200%, into <c>zoom-150</c> and <c>zoom-200</c>, where the 200% folders
/// add <c>s-</c> frames on small screens, and in pseudo-locales into a folder each. <c>design</c> holds the frames of the design's
/// shots under the shots' names (<see cref="DesignShots"/>), a window drawn at the design's reference 1280 by 800, and each
/// window the design never drew with the part it was built from, for <c>scripts/compare-screens.py</c>. <see cref="ScreenRenderer"/> checks the same frames' layout without a folder.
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
        var root = Root();
        InterfaceZoom.Set(percent);
        var output = percent == 100 ? Path.Combine(root, palette) : Path.Combine(root, $"zoom-{percent}", palette);
        Directory.CreateDirectory(output);
        SetSystem(palette);
        return output;
    }

    private static string Root()
    {
        var root = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(root), $"{_variable} is not set");
        return root!;
    }

    private static void SetSystem(string palette) =>
        PlatformTheme.Set(
            Avalonia.Platform.PlatformThemeVariant.Dark,
            palette == "high-contrast-dark" ? Avalonia.Platform.ColorContrastPreference.High : Avalonia.Platform.ColorContrastPreference.NoPreference);

    [Theory]
    [InlineData("dark")]
    [InlineData("high-contrast-dark")]
    public Task Every_screen_is_drawn_to_a_file(string palette) => HeadlessSession.On(() => ScreenDrawing.DrawEveryScreen(Prepare(palette)));

    [Theory]
    [InlineData(150)]
    [InlineData(200)]
    public Task Every_screen_is_drawn_to_a_file_at_each_zoom(int percent) => HeadlessSession.On(async () =>
    {
        var output = Prepare("dark", percent);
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
        ScreenDrawing.DrawEveryScreen(Directory.CreateDirectory(Path.Combine(Prepare("dark", percent), locale)).FullName);
    });

    [Theory]
    [InlineData("dark")]
    [InlineData("high-contrast-dark")]
    public Task The_agents_screen_is_drawn_with_grants_clients_and_tokens(string palette) => HeadlessSession.On(() => ScreenDrawing.DrawAgents(Prepare(palette)));

    /// <summary>Each design shot the app draws, under the shot's name, so a comparison pairs it with the design by name alone.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("high-contrast-dark")]
    public Task The_design_shots_are_drawn_under_their_names(string palette) => HeadlessSession.On(async () =>
    {
        var output = Directory.CreateDirectory(Path.Combine(Root(), "design", palette)).FullName;
        var frames = Directory.CreateTempSubdirectory("keypaste-design-frames-").FullName;

        try
        {
            InterfaceZoom.Set(100);
            SetSystem(palette);
            ScreenDrawing.DrawEveryScreen(frames);
            await ScreenDrawing.DrawAgents(frames);
            FieldScreensExport.DrawFieldRows(frames);
            await RuleScreensExport.Draw(frames);
            ImportScreensExport.Draw(frames);

            var missing = DesignShots.Frames.Select(shot => (Name: shot.Key, Frame: shot.Value))
                .Concat(DesignShots.Undrawn.Select(window => (Name: window.Key, window.Value.Frame)))
                .Where(shot => !File.Exists(Path.Combine(frames, shot.Frame + ".png"))).Select(shot => $"{shot.Name}: {shot.Frame}").ToList();
            Assert.True(missing.Count == 0, "frames the design's shots name that the renderer no longer draws:\n" + string.Join('\n', missing));

            foreach (var (shot, frame) in DesignShots.Frames)
            {
                File.Copy(Path.Combine(frames, frame + ".png"), Path.Combine(output, shot + ".png"), overwrite: true);
            }

            // An undrawn window has no design to pair with, so its note, after the "--" compare-screens.py reads, says what it was built from.
            foreach (var (window, (frame, part)) in DesignShots.Undrawn)
            {
                File.Copy(Path.Combine(frames, frame + ".png"), Path.Combine(output, $"{window}--undrawn, built from {part}.png"), overwrite: true);
            }
        }
        finally
        {
            Directory.Delete(frames, recursive: true);
        }
    });
}
