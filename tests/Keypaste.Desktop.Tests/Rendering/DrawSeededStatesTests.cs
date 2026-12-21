using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The seeder opens each supported sample at the drawn size and reports why it can't show the others.
/// </summary>
[Trait("Level", "UI")]
public sealed class DrawSeededStatesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Only_an_opened_custom_note_draws_its_lines_and_keeps_them_off_text_and_automation(bool open) => HeadlessSession.On(() =>
    {
        const string lines = "First example line\nSecond example line\nLast example line";
        var sample = WithNote(open ? new DrawnSheet("Steps", null, null, NoteText: lines) : null);
        var checkedFrame = false;
        var missing = ScreenDrawing.DrawSamples([("notes", "states/main-window.html", sample)], ScreenDrawing.NoExport, ScreenDrawing.DrawingWidth, 1, (window, _) =>
        {
            var copies = window.GetVisualDescendants().OfType<CopyableValue>().Where(cell => cell.IsEffectivelyVisible).ToList();
            var field = Assert.Single(copies, cell => cell.Subject == "Steps");
            var note = Assert.IsType<EntryFieldRow>(field.DataContext);
            Assert.True(note.IsMasked);
            var mask = Assert.IsType<RevealedValue>(field.Content);
            Assert.Equal(new string('•', 12), mask.Rendered);
            Assert.Null(mask.Source);
            Assert.False(field.RevealToggle.IsVisible);
            Assert.Null(field.RevealToggle.Target);
            Assert.Same(note.OpenNoteCommand, field.CommandClick);
            Assert.Same(note.CopyValueCommand, field.Command);
            var plain = Assert.Single(copies, cell => cell.Subject == "Region");
            Assert.False(plain.Masked);
            Assert.Equal("Example", Assert.IsType<SelectableValueText>(plain.Content).Text);
            var hidden = Assert.Single(copies, cell => cell.Subject == "Other");
            Assert.True(hidden.Masked);
            Assert.Null(hidden.CommandClick);
            var opened = window.GetVisualDescendants().OfType<RevealedValue>().Where(value => value.IsRevealed).ToList();
            if (open)
            {
                var shown = Assert.Single(opened);
                Assert.Equal("Steps", Assert.IsType<OpenedNote>(shown.DataContext).Name);
                Assert.True(shown.Rendered == lines);
            }
            else
            {
                Assert.Empty(opened);
            }

            foreach (var line in lines.Split('\n'))
            {
                AutomationSurface.AssertNothingExposes(window, line);
                Assert.DoesNotContain(ShownText.Runs(window), run => run.Contains(line, StringComparison.Ordinal));
            }

            checkedFrame = true;
        });

        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Fact]
    public Task A_note_sheet_needs_one_matching_masked_note_field_with_a_body() => HeadlessSession.On(() =>
    {
        var sample = WithNote(new DrawnSheet("Steps", null, null, NoteText: "A synthetic line"));
        var note = sample.Fields![0];
        var unsupported = new[]
        {
            sample with { Fields = [] },
            sample with { Fields = [note, note] },
            sample with { Fields = [note with { Name = "Different" }] },
            sample with { Fields = [note with { Type = null }] },
            sample with { Fields = [note with { Type = "Secret" }] },
            sample with { Fields = [note with { Plain = true }] },
            sample with { Sheet = sample.Sheet! with { NoteText = string.Empty } },
        };
        foreach (var item in unsupported)
        {
            var missing = ScreenDrawing.DrawSamples([("notes", "states/main-window.html", item)], ScreenDrawing.NoExport, ScreenDrawing.DrawingWidth, 1, (_, _) => Assert.Fail("an unmatched note was drawn"));
            Assert.Contains("a single masked Note field", Assert.Single(missing).Value, StringComparison.Ordinal);
        }
    });

    private static DrawnSample WithNote(DrawnSheet? sheet) => new(
        Vault: "Example",
        Sidebar: [new("All items", null, "1", false, true)],
        List: new("All items", "1", "Recent", "All kinds", [new("First", "globe", null, false, true, false)]),
        Item: new("First", "Login", "globe", null),
        Fields:
        [
            new("Steps", "••••••••••••", false, false, false, false, Type: "Note"),
            new("Region", "Example", false, true, false, false),
            new("Other", "••••••••••••", false, false, false, false),
        ],
        Tables: null, Menus: null, Search: null, Strip: null, Sheet: sheet);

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
    public Task A_projects_own_rows_lead_a_grouped_list_and_keep_their_access_marks() => HeadlessSession.On(() =>
    {
        var sample = new DrawnSample(
            Vault: "Example",
            Sidebar: [new("All items", null, "2", false, true), new("service", "Projects", "1", false, false), new("Accounts", "Folders", "1", false, false)],
            List: new("All items", "2", "Recent", "All kinds",
                [new(".env", "braces", null, true, false, false, "service"), new("First", "globe", null, false, true, false, "Accounts")],
                [new("service", "1", false), new("Accounts", "1", false)]),
            Item: new("First", "Login", "globe", null),
            Fields: [],
            Tables: ["Location | Folders › Accounts"],
            Menus: null,
            Search: null,
            Strip: null);

        var checkedFrame = false;
        var missing = ScreenDrawing.DrawSamples([("grouped", "states/main-window.html", sample)], ScreenDrawing.NoExport, ScreenDrawing.DrawingWidth, 1, (window, _) =>
        {
            var root = window.FindControl<ContentControl>("Root")!;
            var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);
            var list = Assert.IsType<EntriesViewModel>(shell.Content);
            Assert.Equal(["service", "Accounts"], list.ListedRows.OfType<ListSection>().Select(section => section.Title));
            Assert.True(list.ListedRows.OfType<ListSection>().First().IsProject);
            var headers = window.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("section-fold")).ToList();
            Assert.Equal(2, headers.Count);
            foreach (var header in headers)
            {
                var container = header.FindAncestorOfType<ListBoxItem>()!;
                var section = Assert.IsType<ListSection>(container.DataContext);
                var title = Assert.Single(header.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == section.Title);
                Assert.Equal((28d, 28d, 8d, section.IsProject ? 12.5 : 11.5),
                    (container.Bounds.Height, header.Bounds.Height, header.Padding.Top, title.FontSize));
            }

            Assert.Equal("env/service/.env", Assert.Single(list.Rows, row => row.HasAgentMark).Path);
            Assert.Equal("Accounts/First", list.Selected!.Path);
            checkedFrame = true;
        });

        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Fact]
    public Task Empty_agents_draws_the_connect_action_without_an_item_or_a_request() => DrawAgents("""
        {"sidebar":[{"place":"Agents","selected":true}],"list":{"title":"Agents","count":"0","rows":[]}}
        """, (window, shell, agents) =>
    {
        Assert.True(agents.ShowsEmpty);
        Assert.Contains("Connect an AI tool", ShownText.Runs(window));
        Assert.Empty(shell.Authority!.UntilLockedHeld());
        Assert.Equal(0, shell.Authority.Activity.InLine);
    });

    [Fact]
    public Task The_connect_result_draws_without_assuming_a_login_behind_the_access_strip() => DrawAgents("""
        {
          "sidebar":[{"place":"Agents","selected":true}],
          "list":{"title":"Agents","rows":[{"name":"Claude Code","sub":"In session"},{"name":"Cursor","sub":"Set up","selected":true}]},
          "item":{"title":"Cursor"},
          "strip":"Claude Code has access until lock",
          "sheet":{"title":"Connect Cursor","note":"Cursor can reach keypaste.","actions":["Done"]}
        }
        """, (window, shell, agents) =>
    {
        Assert.True(Assert.IsType<ConnectClientViewModel>(agents.Connection).Reaches);
        Assert.Contains("Cursor can reach keypaste.", ShownText.Runs(window));
        Assert.True(shell.AccessStrip.IsShown);
        Assert.Empty(shell.Authority!.UntilLockedHeld());
    });

    [Fact]
    public Task A_sidebar_count_alone_cannot_supply_an_item_for_a_request() => DrawAgents("""
        {
          "sidebar":[{"place":"Agents","selected":true,"count":"2"}],
          "list":{"title":"Agents","rows":[{"name":"Claude Code","sub":"In session","selected":true}]},
          "item":{"title":"Claude Code"}
        }
        """, (_, shell, agents) =>
    {
        Assert.Equal("2", shell.FootPlaces.Single(place => place.Title == "Agents").Count);
        Assert.Empty(agents.Waiting);
        Assert.Empty(shell.Authority!.UntilLockedHeld());
        Assert.Equal(0, shell.Authority.Activity.InLine);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_drawn_request_waits_whether_or_not_another_field_is_allowed(bool grant)
    {
        List<string> words = ["Claude Code wants", "RELEASE_KEY", "from", "Deploy"];
        if (grant)
        {
            words.AddRange(["Access right now", "until lock", "End", "Deploy", "used", "BUILD_KEY"]);
        }

        return DrawAgents("""
            {
              "sidebar":[{"place":"Agents","selected":true,"count":"1"}],
              "list":{"title":"Agents","rows":[{"name":"Claude Code","sub":"In session","selected":true}]},
              "item":{"title":"Claude Code"}
            }
            """, (window, shell, agents) =>
        {
            var waiting = Assert.Single(agents.Waiting);
            Assert.Equal("Deploy", waiting.Entry);
            Assert.Equal("RELEASE_KEY", waiting.Field);
            Assert.Contains(waiting.Wants, ShownText.Runs(window));
            Assert.Equal(1, shell.Authority!.Activity.InLine);
            var allowed = shell.Authority.UntilLockedHeld();
            if (grant)
            {
                Assert.Equal("BUILD_KEY", Assert.Single(allowed).Field);
            }
            else
            {
                Assert.Empty(allowed);
            }
        }, words);
    }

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

    [Theory]
    [InlineData(ScreenDrawing.DrawingWidth, 1100, true)]
    [InlineData(860, 860, false)]
    public Task A_narrow_window_keeps_its_drawn_size_unless_a_check_requests_another_width(int width, int expected, bool sidebar) => HeadlessSession.On(() =>
    {
        var state = Assert.Single(new StateChecks.Inputs(StateChecks.Committed()).Named("410-narrow-1100"));
        var checkedFrame = false;
        var missing = ScreenDrawing.DrawSamples([state], ScreenDrawing.NoExport, width, 1, (window, _) =>
        {
            var view = Assert.IsType<ShellView>(window.FindControl<ContentControl>("Root")!.Content);
            var entries = Assert.IsType<EntriesViewModel>(Assert.IsType<ShellViewModel>(view.DataContext).Content);
            Assert.Equal(expected, window.Bounds.Width);
            Assert.Equal(800, window.Bounds.Height);
            Assert.Equal(sidebar, view.FindControl<Border>("Sidebar")!.IsEffectivelyVisible);
            Assert.NotEqual(sidebar, view.FindControl<Border>("Rail")!.IsEffectivelyVisible);
            Assert.Equal(state.Sample!.Item!.Title, entries.Selected!.Title);
            Assert.Contains(entries.Selected.Title, ShownText.Runs(window));
            checkedFrame = true;
        });

        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Fact]
    public Task A_selected_rail_row_with_no_place_is_listed_missing_not_thrown() => HeadlessSession.On(() =>
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-seeded-states-").FullName;

        try
        {
            var list = Path.Combine(directory, "states.json");
            File.WriteAllText(list, """
                {"states": [
                  {"id": "410-narrow-1100", "file": "final-2026-12-13/screens/410-narrow-1100.html", "sample": {"vault": "Personal", "sidebar": [{"selected": true}, {"place": "Settings"}],
                    "list": {"rows": [{"name": "One", "selected": true}]}, "item": {"title": "One"}}},
                  {"id": "411-narrow-820", "file": "final-2026-12-13/screens/411-narrow-820.html", "sample": {"vault": "Personal", "sidebar": [{"selected": true}]}}
                ]}
                """);

            var missing = ScreenDrawing.DrawSeededStates(list, Path.Combine(directory, "out"));

            Assert.Equal(["410-narrow-1100", "411-narrow-820"], missing.Keys.Order(StringComparer.Ordinal));
            Assert.Equal("the icon rail has no matching named sidebar", missing["410-narrow-1100"]);
            Assert.StartsWith("the seeder doesn't show ", missing["411-narrow-820"], StringComparison.Ordinal);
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

    private static Task DrawAgents(string sample, Action<Window, ShellViewModel, AgentActivityViewModel> check, IReadOnlyList<string>? words = null) => HeadlessSession.On(() =>
    {
        using var list = JsonDocument.Parse($$"""{"states":[{"id":"agents","file":"agents","sample":{{sample}},"text":{{JsonSerializer.Serialize(words ?? [])}}}]}""");
        var drawn = false;
        var missing = ScreenDrawing.DrawSamples(DrawnSample.Read(list.RootElement), ScreenDrawing.NoExport, ScreenDrawing.DrawingWidth, 1, (window, _) =>
        {
            var root = window.FindControl<ContentControl>("Root")!;
            var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);
            check(window, shell, Assert.IsType<AgentActivityViewModel>(shell.Content));
            drawn = true;
        });

        Assert.Empty(missing);
        Assert.True(drawn);
    });
}
