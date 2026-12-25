using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

[Trait("Level", "UI")]
public sealed class VaultChoiceSampleTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_vault_sheet_from_sample_selects_the_preview_and_leaves_both_choices_reachable(bool all) => HeadlessSession.On(() =>
    {
        var choices = all
            ? """
              "radios":[{"name":"All vaults","chosen":true},{"name":"Only these"}]
              """
            : """
              "radios":[{"name":"All vaults"},{"name":"Only these","chosen":true}],
              "checks":[{"name":"Example","chosen":true},{"name":"Other"}]
              """;
        using var data = JsonDocument.Parse("""
        {"states":[{"id":"preview","file":"states/main-window.html","sample":{
            "vault":"Example",
            "sidebar":[{"place":"All items","count":"1"},{"place":"Agents","selected":true}],
            "list":{"title":"Agents","rows":[{"name":"Claude Code","sub":"Connected","selected":true}]},
            "item":{"title":"Claude Code","icon":"cpu"},
            "tables":["Vaults | Example | Change…"],
            "sheet":{"title":"Vaults Claude Code can reach","actions":["Cancel","Save"],
        """ + choices + "}}}]}");
        var sample = Assert.Single(DrawnSample.Read(data.RootElement));
        Assert.Equal(all, sample.Sample!.Sheet!.Radios![0].Chosen);
        var checkedFrame = false;
        var missing = ScreenDrawing.DrawSamples([sample], ScreenDrawing.NoExport, ScreenDrawing.DrawingWidth, 1, (window, _) =>
        {
            var radios = window.GetVisualDescendants().OfType<RadioButton>().Where(option => option.IsEffectivelyVisible).ToList();
            var every = Assert.Single(radios, option => option.Name == "ReachAllVaults");
            var limited = Assert.Single(radios, option => option.Name == "ReachOnlyThese");
            var pane = Assert.IsType<ConnectClientViewModel>(every.DataContext);
            Assert.True(every.IsEffectivelyEnabled);
            Assert.True(limited.IsEffectivelyEnabled);
            Assert.Equal(all, every.IsChecked);
            Assert.Equal(!all, limited.IsChecked);
            Assert.Equal(all, pane.ReachesAll);
            if (!all)
            {
                Assert.Equal(["Example", "Other"], pane.Vaults.Select(vault => vault.Name));
                Assert.True(pane.Vaults[0].IsChosen);
                Assert.False(pane.Vaults[1].IsChosen);
            }

            var other = all ? limited : every;
            Assert.True(other.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            WindowInput.Drain();
            Assert.Equal(!all, pane.ReachesAll);
            Assert.True(other.IsChecked);
            checkedFrame = true;
        });
        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Fact]
    public Task A_preview_without_a_supported_choice_is_missing() => HeadlessSession.On(() =>
    {
        var sheet = new DrawnSheet("Vaults Claude Code can reach", null, null);
        var preview = new DrawnSample("Example", [new("Agents", null, null, false, true)], null, new("Claude Code", null, null, null),
            null, null, null, null, null, Sheet: sheet);
        var modes = new DrawnChoice[] { new("All vaults", true), new("Only these", false) };
        var missing = ScreenDrawing.DrawSamples([
            ("absent", "preview", preview),
            ("one", "preview", preview with { Sheet = sheet with { Radios = [new("Example", true), new("Other", false)] } }),
            ("both", "preview", preview with { Sheet = sheet with { Radios = [modes[0], modes[1] with { Chosen = true }] } }),
            ("wider", "preview", preview with { Sheet = sheet with { Radios = modes, Note = "Changed command" } }),
        ], ScreenDrawing.NoExport, ScreenDrawing.DrawingWidth, 1, (_, _) => Assert.Fail("unsupported choices were drawn"));
        Assert.Equal(4, missing.Count);
        Assert.Contains("single-vault", missing["one"], StringComparison.Ordinal);
        Assert.Contains("exposure", missing["wider"], StringComparison.Ordinal);
    });
}
