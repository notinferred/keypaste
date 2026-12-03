using Keypaste.App.Views;
using Xunit;

namespace Keypaste.App.Tests.Rendering;

/// <summary>
/// Every screen of the app drawn with a demo vault, checked rather than kept: each control within reach at each zoom
/// and in a long and a right-to-left language, at most one accent element a frame, and the security prompts the same
/// under right to left. A row is one group of screens, so a failure names its screen. <see cref="ScreenExport"/>
/// writes the same frames to files.
/// </summary>
// One collection with ScreenExport, since both set the walk state ScreenDrawing.Save reads.
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ScreenRenderer
{
    public static TheoryData<int, string> ScreensAtEachZoom() =>
        [.. from percent in new[] { 100, 150, 200 }
            from screen in ScreenDrawing.ScreenNames.Append(ScreenDrawing.Agents)
            select (percent, screen)];

    public static TheoryData<string, int, string> ScreensInEachPseudoLocale() =>
        [.. from locale in new[] { ("long", 100), ("long", 200), ("rtl", 100), ("rtl", 200), ("en-US", 100), ("de-DE", 100) }
            from screen in ScreenDrawing.ScreenNames
            select (locale.Item1, locale.Item2, screen)];

    public static TheoryData<string, string> PromptsInEachPalette() =>
        [.. from palette in new[] { "dark", "light" }
            from prompt in ScreenDrawing.Prompts.Keys
            select (palette, prompt)];

    [Theory]
    [MemberData(nameof(ScreensAtEachZoom))]
    public Task Every_screen_keeps_every_control_within_reach(int percent, string screen) => HeadlessSession.On(async () =>
    {
        InterfaceZoom.Set(percent);
        await WalkForReach($"reach at {percent}%", screen);
    });

    /// <summary>A long language must not push a control out of reach or a right-to-left one out of the window, at the sizes people use.</summary>
    [Theory]
    [MemberData(nameof(ScreensInEachPseudoLocale))]
    public Task Every_screen_keeps_every_control_within_reach_in_a_pseudo_locale(string locale, int percent, string screen) => HeadlessSession.On(async () =>
    {
        using var pseudo = PseudoLocale.Named(locale);
        InterfaceZoom.Set(percent);
        await WalkForReach($"reach in {locale} at {percent}%", screen);
    });

    [Theory]
    [MemberData(nameof(PromptsInEachPalette))]
    public Task Every_security_prompt_draws_the_same_under_right_to_left(string palette, string prompt) => HeadlessSession.On(() =>
    {
        var draw = ScreenDrawing.Prompts[prompt];
        var english = Directory.CreateTempSubdirectory("keypaste-prompts-").FullName;
        var rightToLeft = Directory.CreateTempSubdirectory("keypaste-prompts-rtl-").FullName;

        try
        {
            PlatformTheme.Set(
                palette == "light" ? Avalonia.Platform.PlatformThemeVariant.Light : Avalonia.Platform.PlatformThemeVariant.Dark,
                Avalonia.Platform.ColorContrastPreference.NoPreference);
            draw(english);

            using (PseudoLocale.RightToLeft())
            {
                draw(rightToLeft);
            }

            var names = Directory.GetFiles(english, "*.png").Select(Path.GetFileName).ToList();
            Assert.NotEmpty(names);
            Assert.All(names, name => Assert.True(
                File.ReadAllBytes(Path.Combine(english, name!)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(rightToLeft, name!))),
                name + " changed under right to left"));
        }
        finally
        {
            Directory.Delete(english, recursive: true);
            Directory.Delete(rightToLeft, recursive: true);
        }
    });

    /// <summary>Draws one group of screens keeping no file, and fails naming every control a frame cuts off.</summary>
    private static async Task WalkForReach(string walk, string screen)
    {
        ScreenDrawing.CutOff = [];

        try
        {
            if (screen == ScreenDrawing.Agents)
            {
                await ScreenDrawing.DrawAgents(walk);
            }
            else
            {
                ScreenDrawing.DrawScreen(screen, walk);
            }

            Assert.True(ScreenDrawing.CutOff.Count == 0, string.Join('\n', ScreenDrawing.CutOff.Distinct()));
        }
        finally
        {
            ScreenDrawing.CutOff = null;
        }
    }
}
