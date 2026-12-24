using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Writes each drawn state the app renders to <c>&lt;state ID&gt;.png</c> at the design's 1280 by 800, for
/// <c>scripts/visual-diff.py</c> to score against the drawing of the same state, and <c>scripts/compare-screens.py</c> to set
/// beside it on one page. It runs only when KEYPASTE_STATES_OUT names a
/// folder:
/// <code>
/// KEYPASTE_STATES_OUT=/tmp/states KEYPASTE_STATES=&lt;states.json&gt; bash scripts/verify.sh test Keypaste.Desktop.Tests.Rendering.StateExport
/// </code>
/// With KEYPASTE_STATES naming the list of drawn states, it also draws each state the seeder shows from the drawing's own sample,
/// writes <c>missing.txt</c>, each listed state the app can't render yet with the reason, and fails on a state the list doesn't hold,
/// so a state renders only under an ID a drawing has. A state whose drawing goes wrong is written there too, the rest are still drawn, and
/// the run fails at the end naming each one.
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class StateExport
{
    [Fact]
    public Task The_drawn_states_are_drawn_under_their_ids() => HeadlessSession.On(() =>
    {
        var root = Environment.GetEnvironmentVariable("KEYPASTE_STATES_OUT");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "KEYPASTE_STATES_OUT is not set");
        var output = Directory.CreateDirectory(root!).FullName;
        InterfaceZoom.Set(100);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);

        foreach (var (_, _, draw) in DrawnStates.Groups)
        {
            draw(output);
        }

        var drawn = DrawnStates.Ids.ToList();
        Assert.All(drawn, id => Assert.True(File.Exists(Path.Combine(output, id + ".png")), id + " was not drawn"));

        if (Environment.GetEnvironmentVariable("KEYPASTE_STATES") is { Length: > 0 } list)
        {
            var listed = DrawnStates.Listed(list);
            Assert.True(drawn.All(listed.Contains), "states the list doesn't hold: " + string.Join(", ", drawn.Except(listed)));
            Dictionary<string, string> failures = new(StringComparer.Ordinal);
            var unseeded = ScreenDrawing.DrawSeededStates(list, output, failures: failures);
            File.WriteAllLines(
                Path.Combine(output, "missing.txt"),
                listed.Except(drawn).Where(unseeded.ContainsKey).Select(id => $"{id}: {unseeded[id]}")
                    .Concat(failures.Select(failure => $"{failure.Key}: failed: {failure.Value.ReplaceLineEndings(" ")}")));
            Assert.True(failures.Count == 0, "states whose drawing went wrong:\n" + string.Join('\n', failures.Select(failure => $"{failure.Key}: {failure.Value}")));
        }
    });

    /// <summary>
    /// Each shared part alone, under the ID the design's components page gives it, into KEYPASTE_COMPONENTS_OUT, with
    /// <c>missing.txt</c> naming each drawn part the theme has no single style for.
    /// </summary>
    [Fact]
    public Task The_components_are_drawn_under_their_ids() => HeadlessSession.On(() =>
    {
        var root = Environment.GetEnvironmentVariable("KEYPASTE_COMPONENTS_OUT");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "KEYPASTE_COMPONENTS_OUT is not set");
        var output = Directory.CreateDirectory(root!).FullName;
        InterfaceZoom.Set(100);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);

        ComponentSheet.Draw(output);

        Assert.All(ComponentSheet.Parts, part => Assert.True(File.Exists(Path.Combine(output, part.Id + ".png")), part.Id + " was not drawn"));
        File.WriteAllLines(Path.Combine(output, "missing.txt"), ComponentSheet.Missing.Select(part => $"{part.Key}: {part.Value}"));
    });
}
