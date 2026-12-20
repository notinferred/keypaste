using System.Text.Json;
using Avalonia.Controls;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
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
    [Theory]
    [InlineData(false, null, 0, "Clears in 14 s", 14)]
    [InlineData(true, null, 3, "Clears in 24 s", 15)]
    [InlineData(false, "Access until lock", 3, null, 15)]
    public Task A_recent_list_keeps_its_marks_and_the_copy_counts_down_to_a_reachable_time(
        bool firstMarked, string? strip, int requests, string? countdown, int seconds) => HeadlessSession.On(() =>
    {
        var sample = new DrawnSample(
            Vault: "Example",
            Sidebar: [new("All items", null, "12", false, true), new("Agents", null, "3", false, false)],
            List: new("All items", "12", "Recent", "All kinds",
                [new("First", "globe", null, firstMarked, true, false), new("Second", "globe", null, !firstMarked, false, false)]),
            Item: new("First", "Login", "globe", null),
            Fields: [new("Password", "••••••••••••", false, false, false, false), new("Key", "••••••••••••", false, false, false, false)],
            Tables: null,
            Menus: null,
            Search: null,
            Strip: strip,
            Toast: new("other", "Key copied", null, "Clear now"))
        {
            Text = countdown is null ? [] : [countdown],
        };

        var checkedFrame = false;
        var missing = ScreenDrawing.DrawSamples([("copy", "states/main-window.html", sample)], ScreenDrawing.NoExport, ScreenDrawing.DrawingWidth, 1, (window, _) =>
        {
            var root = window.FindControl<ContentControl>("Root")!;
            var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);
            var rows = Assert.IsType<EntriesViewModel>(shell.Content).Rows;
            Assert.Equal(requests, shell.Authority!.Activity.InLine);
            Assert.Equal("3", shell.FootPlaces.Single(place => place.Title == "Agents").Count);
            Assert.Equal(firstMarked ? "First" : "Second", Assert.Single(rows, row => row.HasAgentMark).Title);
            if (requests == 0)
            {
                Assert.Equal(["First", "Second"], rows.Select(row => row.Title));
                Assert.True(rows[1].IsRecent);
            }

            Assert.Equal(1, shell.Clipboard.Landings);
            Assert.Equal(seconds, shell.Clipboard.SecondsLeft);
            Assert.Contains($"Clears in {seconds} s", ShownText.Runs(window));
            checkedFrame = true;
        });

        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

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
