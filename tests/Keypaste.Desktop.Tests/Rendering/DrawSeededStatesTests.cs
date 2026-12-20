using System.Text.Json;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The seeder reads every state the design lists, including a narrow window's (410, 411), whose rail marks its selected row without a
/// place's words: such a state is not a sectioned place's, and is listed missing with its reason rather than stopping the run. A state
/// it can't show as drawn, such as a page with a sheet open over it, is listed missing too, never drawn without the sheet.
/// </summary>
[Trait("Level", "UI")]
public sealed class DrawSeededStatesTests
{
    [Fact]
    public void A_rail_uses_only_an_unambiguous_sidebar_of_the_same_page_and_sample()
    {
        using var list = JsonDocument.Parse("""
            {"states": [
              {"id":"rail","file":"items","window":[860,800],"text":["Rail"],"sample":{"sidebar":[{"selected":true}],"item":{"title":"One"}}},
              {"id":"wide","file":"items","sample":{"vault":"Work","sidebar":[{"place":"All items","selected":true}],"item":{"title":"One"}}},
              {"id":"other","file":"other","sample":{"vault":"Home","sidebar":[{"place":"Favorites"}],"item":{"title":"One"}}},
              {"id":"different","file":"items","sample":{"vault":"Other","sidebar":[{"place":"Favorites"}],"item":{"title":"One"},"search":"query"}},
              {"id":"unclear","file":"items","window":[850,720],"sample":{"sidebar":[{"selected":true}],"item":{"title":"Two"}}},
              {"id":"first","file":"items","sample":{"vault":"Work","sidebar":[{"place":"All items"}],"item":{"title":"Two"}}},
              {"id":"second","file":"items","sample":{"vault":"Work","sidebar":[{"place":"Favorites"}],"item":{"title":"Two"}}}
            ]}
            """);

        var states = DrawnSample.Read(list.RootElement);
        var rail = states.Single(state => state.Id == "rail").Sample!;
        Assert.Equal((860, 800), rail.Window.GetValueOrDefault());
        Assert.Equal("Work", rail.Vault);
        Assert.Equal("All items", Assert.Single(rail.Sidebar!).Place);
        Assert.Equal("Rail", Assert.Single(rail.Text));
        Assert.Null(states.Single(state => state.Id == "wide").Sample!.Window);
        Assert.Null(states.Single(state => state.Id == "unclear").Sample!.Vault);
    }

    [Fact]
    public Task A_selected_rail_row_with_no_place_is_listed_missing_not_thrown() => HeadlessSession.On(() =>
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-seeded-states-").FullName;

        try
        {
            var list = Path.Combine(directory, "states.json");
            File.WriteAllText(list, """
                {"states": [
                  {"id": "410-narrow-1100", "file": "final-2026-12-13/screens/410-narrow-1100.html", "sample": {"vault": "Personal", "sidebar": [{"selected": true}, {"place": "Settings"}]}},
                  {"id": "411-narrow-820", "file": "final-2026-12-13/screens/411-narrow-820.html", "sample": {"vault": "Personal", "sidebar": [{"selected": true}]}}
                ]}
                """);

            var missing = ScreenDrawing.DrawSeededStates(list, Path.Combine(directory, "out"));

            Assert.Equal(["410-narrow-1100", "411-narrow-820"], missing.Keys.Order(StringComparer.Ordinal));
            Assert.All(missing.Values, reason => Assert.StartsWith("the seeder doesn't show ", reason, StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    });

    [Fact]
    public Task A_settings_page_drawn_under_a_sheet_the_seeder_does_not_open_is_listed_missing_not_drawn_without_it() => HeadlessSession.On(() =>
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-seeded-states-").FullName;

        try
        {
            var list = Path.Combine(directory, "states.json");
            File.WriteAllText(list, """
                {"states": [
                  {"id": "121-sign-in", "file": "final-2026-12-13/screens/121-sign-in.html", "sample": {"vault": "Personal",
                    "sidebar": [{"place": "Settings", "selected": true}], "list": {"title": "Settings", "rows": [{"name": "Account", "selected": true}]},
                    "sheet": {"title": "Sign in to keypaste", "actions": ["Cancel", "Sign in"]}}}
                ]}
                """);
            var output = Path.Combine(directory, "out");
            Directory.CreateDirectory(output);

            var missing = ScreenDrawing.DrawSeededStates(list, output);

            Assert.Equal("its sheet, \"Sign in to keypaste\", isn't one the seeder opens", Assert.Single(missing).Value);
            Assert.False(File.Exists(Path.Combine(output, "121-sign-in.png")), "the page was drawn without its sheet");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    });
}
