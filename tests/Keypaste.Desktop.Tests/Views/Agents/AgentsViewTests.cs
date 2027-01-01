using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Agents;

/// <summary>The Agents screen from the keyboard and to a screen reader.</summary>
[Trait("Level", "UI")]
public sealed class AgentsViewTests
{
    [Fact]
    public Task Every_control_of_every_page_and_sheet_has_a_name_of_its_own() => HeadlessSession.On(() =>
    {
        foreach (var (name, open) in new (string, Action<AgentsViewModel>)[]
        {
            ("access", _ => { }),
            ("access-open", screen =>
            {
                Row(screen, "keypaste-services").TurnCommand.Execute(null);
                Row(screen, "Logins").TurnCommand.Execute(null);
                Row(screen, "Read values into the conversation").TurnCommand.Execute(null);
                Row(screen, "Add and change items").PressCommand.Execute(null);
            }),
            ("scope", screen => screen.Tabs.Chosen = AgentTab.Scope),
            ("scope-open", screen =>
            {
                screen.Tabs.Chosen = AgentTab.Scope;
                screen.Page!.Scope.Kinds[0].OpenCommand.Execute(null);
            }),
            ("tools", screen => screen.StartConnectCommand.Execute(null)),
            ("changes", screen => OpenConnect(screen)),
            ("choice", screen =>
            {
                screen.ShowAllCommand.Execute(null);
                screen.Page!.Access.Everything[0].Choices.Single(choice => choice.Label == "Without asking").Command!.Execute(null);
                Assert.True(OpenConnect(screen, 1).OffersMore);
            }),
            ("repair", screen => screen.Page!.RepairCommand.Execute(null)),
            ("disconnect", screen => screen.Page!.DisconnectCommand.Execute(null)),
            ("question", screen => screen.Page!.Access.Also[^1].PressCommand.Execute(null)),
            ("question-stopped", screen =>
            {
                screen.Page!.Access.Also[^1].PressCommand.Execute(null);
                screen.OwnQuestion!.ChangeCommand.Execute(null);
                screen.Page.Access.Also[^1].PressCommand.Execute(null);
                Assert.True(screen.OwnQuestion!.IsStopped);
            }),
            ("pick", screen =>
            {
                screen.Tabs.Chosen = AgentTab.Scope;
                screen.Page!.Scope.AddPickCommand.Execute(null);
            }),
            ("connected", screen => OpenConnect(screen).ConnectCommand.Execute(null)),
            ("add", screen => screen.Page!.Access.AddItemCommand.Execute(null)),
            ("refused", screen =>
            {
                _ = screen.SaveAsync(access => access.With(new AccessSentence(AccessStatement.NewId(), Who.Unnamed, AgentAccessTree.Every, new AccessPlace { Vault = access.Vault }, null, AccessRule.Block)));
                screen.Open(Assert.Single(screen.Rows.OfType<RefusedTool>()));
            }),
        })
        {
            using var on = new AgentsSample("shopfront") { IsQuestionStopped = true }.WithClaude().WithDeeds();
            on.Holding(ItemKind.Login, "Host", "northwind.dev").Scope(Who.Agent(AgentsSample.Claude), page => page.Turn(ScopeKind.Everything, isOn: true)).Scope(Who.Agent(AgentsSample.Claude), page => page.Turn(ScopeKind.ReadValues, isOn: true)).Scope(Who.Agent(AgentsSample.Claude), page => page.Pick([], [page.Projects.Count > 0 ? on.Contents.Items[^1].Id : string.Empty]));
            on.Question = AgentsSample.OwnQuestion with
            {
                ChangeAsync = () =>
                {
                    on.Question = AgentsSample.StoppedQuestion;
                    return Task.FromResult<string?>(null);
                },
            };
            using var app = Shown(on, out var screen);
            open(screen);
            RenderedShell.Drain();
            var problems = ReachableControls.Problems(app.Window).Concat(LabelledFields.Problems(app.Window)).Concat(RepeatedViews.Problems(app.Window)).ToList();
            Assert.True(problems.Count == 0, $"{name}: {string.Join("; ", problems)}");
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_sheet_says_its_title_as_it_opens(bool picks) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var app = Shown(on, out var screen);
        (picks ? screen.Page!.Scope.AddPickCommand : screen.Page!.Access.AddItemCommand).Execute(null);
        RenderedShell.Drain();
        Assert.Single(app.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && Announcer.GetSays(text) == screen.Sheet!.Title);
    });

    [Theory]
    [InlineData("AddAnAgent")]
    [InlineData("AddItem")]
    [InlineData("AddPick")]
    public Task A_sheet_takes_the_keyboard_and_gives_it_back(string opener) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out var screen);
        screen.Tabs.Chosen = opener == "AddPick" ? AgentTab.Scope : AgentTab.Access;
        RenderedShell.Drain();
        var button = app.Named<Button>(opener);
        button.Focus(NavigationMethod.Tab);
        app.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        app.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.NotNull(screen.Sheet);
        Assert.Contains(Focused(app).GetSelfAndVisualAncestors(), parent => parent is SheetBox);
        WindowInput.Escape(app.Window);
        RenderedShell.Drain();
        Assert.Null(screen.Sheet);
        Assert.Same(button, Focused(app));
    });

    [Fact]
    public Task The_last_agent_can_follow_the_shared_scope_and_reading_setting_separately() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").WithThree();
        var agent = Who.Agent(AgentsSample.Claude);
        on.Scope(Who.AllAgents, page => page.Turn(ScopeKind.ReadValues, isOn: true));
        on.Scope(agent, page => page.Choose([on.Access.Place(AgentsSample.Services, "dev").ProjectId]));
        on.Scope(agent, page => page.Turn(ScopeKind.ReadValues, isOn: false));
        using var app = Shown(on, out var screen);
        screen.OpenAgent(AgentsSample.Claude);
        screen.Tabs.Chosen = AgentTab.Scope;
        RenderedShell.Drain();
        var scope = screen.Page!.Scope;
        var follow = app.Named<Button>("FollowAll");
        var reading = app.Named<Button>("FollowReading");
        Assert.Equal("Follow All agents", follow.Content);
        Assert.Equal("Follow All agents", reading.Content);

        on.Drop("codex");
        on.Drop("cursor");
        RenderedShell.Drain();
        Assert.False(screen.OffersAll);
        Assert.True(follow.IsEffectivelyVisible);
        Assert.True(reading.IsEffectivelyVisible);
        Assert.Equal("Use shared settings", follow.Content);
        Assert.Equal("Use shared settings", reading.Content);
        Assert.Equal("1 of 2", scope.Kinds[0].Count);
        Assert.False(scope.Values[0].IsOn);

        Assert.True(follow.Focus(NavigationMethod.Tab));
        Press(app, PhysicalKey.Space);
        Assert.False(follow.IsEffectivelyVisible);
        Assert.False(on.Current.HasOwnScope(agent));
        Assert.Equal("All", scope.Kinds[0].Count);
        Assert.True(on.Current.HasOwnReading(agent));
        Assert.False(scope.Values[0].IsOn);

        Assert.True(reading.Focus(NavigationMethod.Tab));
        Press(app, PhysicalKey.Space);
        Assert.False(reading.IsEffectivelyVisible);
        Assert.False(on.Current.HasOwnReading(agent));
        Assert.True(scope.Values[0].IsOn);
    });

    [Fact]
    public Task Space_ticks_a_project_and_an_arrow_only_moves() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var app = Shown(on, out var screen);
        screen.Tabs.Chosen = AgentTab.Scope;
        var projects = screen.Page!.Scope.Kinds[0];
        projects.OpenCommand.Execute(null);
        RenderedShell.Drain();
        var list = app.Named<TickList>("Ticks");
        list.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
        Press(app, PhysicalKey.Space);
        Assert.False(projects.List![0].IsOn);
        Press(app, PhysicalKey.ArrowDown);
        Assert.True(projects.List[1].IsOn);
        Press(app, PhysicalKey.Space);
        Assert.False(projects.List[1].IsOn);
        Assert.True(projects.List[2].IsOn);
        Assert.Same(list.ContainerFromIndex(1), Focused(app));
    });

    /// <summary>A press on a switch leaves the keyboard on it, and the last picked row that goes gives it to what adds one.</summary>
    [Fact]
    public Task The_keyboard_stays_on_the_Scope_page_after_every_change() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        on.Holding(ItemKind.Login, string.Empty, "one.example", "two.example").Scope(Who.Agent(AgentsSample.Claude), page => page.Pick([], [.. on.Contents.Items.Where(item => item.Projects.Count == 0).Select(item => item.Id)]));
        using var app = Shown(on, out var screen);
        screen.Tabs.Chosen = AgentTab.Scope;
        RenderedShell.Drain();
        var logins = app.Window.GetVisualDescendants().OfType<HeldSwitch>().Single(each => AutomationProperties.GetName(each) == "Logins");
        logins.Focus(NavigationMethod.Tab);
        Press(app, PhysicalKey.Space);
        Assert.True(logins.IsChecked);
        Assert.Same(logins, Focused(app));

        var remove = app.Window.GetVisualDescendants().OfType<Button>().First(each => each.Name == "TakeOut" && each.IsEffectivelyVisible);
        Assert.Equal("Remove one.example", AutomationProperties.GetName(remove));
        remove.Focus(NavigationMethod.Tab);
        Press(app, PhysicalKey.Space);
        Assert.Equal("Remove two.example", AutomationProperties.GetName(Focused(app)));
        Press(app, PhysicalKey.Space);
        Assert.False(screen.Page!.Scope.HasPicked);
        Assert.Same(app.Named<Button>("AddPick"), Focused(app));
    });

    /// <summary>From the pages to the end of each, Tab reaches every control once, in the order they are read.</summary>
    [Fact]
    public Task Tab_goes_down_each_page_in_the_order_it_is_read() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var app = Shown(on, out var screen);
        app.Window.Height = 1400;
        Row(screen, "keypaste-services").TurnCommand.Execute(null);
        RenderedShell.Drain();
        Assert.Equal(["Access", "Add an item", "Everything: Asks", "All projects: Asks", "Production, in every project: Asks", "keypaste-services", "keypaste-services: Asks", "keypaste-services dev: Asks", "keypaste-services prod: Asks", "shopfront", "shopfront: Asks", "Values in one request: Up to 4", "Add and change items: Asks, opens its parts"], Order(13));
        Chosen().Focus(NavigationMethod.Tab);
        Press(app, PhysicalKey.ArrowLeft);
        Assert.True(screen.Tabs.ShowsScope);
        Assert.Equal(["Scope", "Everything", "Projects: All", "Projects", "Logins", "Notes", "Cards", "Other items", "Private keys and passkeys", "Add a folder or item", "Read values"], Order(11));

        Avalonia.Controls.Primitives.TabStripItem Chosen() => app.Window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.TabStripItem>().Single(tab => tab.IsSelected);

        List<string?> Order(int count)
        {
            Chosen().Focus(NavigationMethod.Tab);
            List<string?> order = [];

            for (var at = 0; at < count; at++)
            {
                order.Add(ControlAutomationPeer.CreatePeerForElement(Focused(app)).GetName());
                Press(app, PhysicalKey.Tab);
            }

            return order;
        }
    });

    /// <summary>Both pages are as wide as the header over them, so nothing moves as the person goes from one to the other, and no line runs into its switch.</summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task Both_pages_tables_are_as_wide_as_the_header(int width) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var app = Shown(on, out var screen);
        app.Window.Width = width;
        screen.ShowsDetail = true;

        foreach (var tab in AgentTab.All)
        {
            screen.Tabs.Chosen = tab;
            RenderedShell.Drain();
            var head = Across(app.Window.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Classes.Contains("place-head") && grid.IsEffectivelyVisible));
            var tables = app.Window.GetVisualDescendants().OfType<BoxedTable>().Where(table => table.IsEffectivelyVisible).ToList();
            Assert.NotEmpty(tables);
            Assert.All(tables, table => Assert.Equal(head, Across(table)));

            foreach (var row in app.Window.GetVisualDescendants().OfType<ScopeRowView>().Where(view => view.IsEffectivelyVisible))
            {
                var about = row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && text.Classes.Contains("may-except")).Select(text => Across(text).Right).Max();
                Assert.True(about + 8 <= Across(row.GetVisualDescendants().OfType<HeldSwitch>().Single()).Left, $"{((ScopeRow)row.DataContext!).Name} reaches its switch");
            }
        }

        (double Left, double Right) Across(Control control)
        {
            var left = Math.Round(control.TranslatePoint(default, app.Window)!.Value.X);
            return (left, Math.Round(left + control.Bounds.Width));
        }
    });

    /// <summary>The page in view is the person's choice, which an agent that goes and comes back doesn't undo.</summary>
    [Fact]
    public Task The_page_in_view_outlasts_the_agents() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out var screen);
        on.Drop(AgentsSample.Claude);
        RenderedShell.Drain();
        Assert.True(screen.IsEmpty);
        on.WithClaude();
        RenderedShell.Drain();
        Assert.True(screen.Tabs.ShowsAccess);
        Assert.True(app.Window.GetVisualDescendants().OfType<AgentAccessView>().Single().IsEffectivelyVisible);
    });

    [Fact]
    public Task A_row_says_its_answer_and_its_menu_changes_it_from_the_keyboard_and_gives_the_keyboard_back() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out var screen);
        var row = screen.Page!.Access.Everything[0];
        var button = ButtonOf(app, row);
        Assert.Equal("Everything: Asks", AutomationProperties.GetName(button));
        button.Focus(NavigationMethod.Tab);
        var (menu, _) = Menus.Open(button);
        Assert.Equal(["Asks", "Without asking", "Never"], row.Choices.Where(choice => choice.IsChoice).Select(choice => choice.Label));
        Menus.Choose(menu, Menus.Rows(menu).Single(item => item.DataContext is AgentSettingChoice { Label: "Never" }));
        Assert.Equal("Everything: Never", AutomationProperties.GetName(button));
        Assert.Same(button, ButtonOf(app, screen.Page.Access.Everything[0]));
        Assert.Same(button, Focused(app));
    });

    [Fact]
    public Task The_chevron_of_a_row_with_parts_points_up_while_they_show() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out var screen);
        Assert.Equal("chevron-down", Chevron());
        Row(screen, "Add and change items").PressCommand.Execute(null);
        RenderedShell.Drain();
        Assert.Equal("chevron-up", Chevron());

        string? Chevron() => ButtonOf(app, Row(screen, "Add and change items")).GetVisualDescendants().OfType<KpIcon>().Last().Icon;
    });

    [Fact]
    public Task Access_distinguishes_folders_with_the_same_start_in_the_list_and_its_answers() => HeadlessSession.On(() =>
    {
        var prefix = "keypaste " + new string('w', 80);
        string[] folders = [prefix + "-east", prefix + "-west"];
        using var on = new AgentsSample().WithClaude();
        on.Holding(ItemKind.Login, folders[0], "one").Holding(ItemKind.Login, folders[1], "two")
            .Scope(Who.Agent(AgentsSample.Claude), page => page.Turn(ScopeKind.Logins, isOn: true));
        using var app = Shown(on, out var screen);
        Row(screen, "Logins").TurnCommand.Execute(null);
        RenderedShell.Drain();

        var rows = screen.Page!.Access.Outside.Where(row => row.Icon == "folder").ToArray();
        Assert.Equal(folders.Select(folder => $"“{folder}”"), rows.Select(row => Word.Join(row.Name)));
        foreach (var row in rows)
        {
            var button = ButtonOf(app, row);
            Assert.Equal($"Logins {Word.Join(row.Name)}", ControlAutomationPeer.CreatePeerForElement(button).GetName());
            Assert.Contains(Word.Join(row.Name), row.MenuName, StringComparison.Ordinal);
            var label = Assert.Single(button.GetVisualDescendants().OfType<WordsText>());
            Assert.True(label.TextLayout.TextLines.Count > 1);
            Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
            Assert.True(label.TranslatePoint(default, button)!.Value.Y + label.Bounds.Height <= button.Bounds.Height);
        }

        on.Scope(Who.Agent(AgentsSample.Claude), page => page.Pick([.. on.Contents.Folders.Where(folder => folders.Contains(folder.Name, StringComparer.Ordinal)).Select(folder => folder.Id)], []));
        screen.Tabs.Chosen = AgentTab.Scope;
        RenderedShell.Drain();
        Assert.Equal(folders.Select(folder => $"“{folder}”"), screen.Page!.Scope.Picked.Select(row => row.Name));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Project_and_folder_choices_show_and_say_the_ends_of_long_names(bool projects) => HeadlessSession.On(() =>
    {
        var prefix = new string('w', 90);
        string[] names = [prefix + "-east", prefix + "-west"];
        using var on = new AgentsSample(projects ? names : []).WithClaude();
        if (!projects)
        {
            on.Holding(ItemKind.Login, names[0], "one").Holding(ItemKind.Login, names[1], "two");
        }

        using var app = Shown(on, out var screen);
        if (projects)
        {
            screen.Tabs.Chosen = AgentTab.Scope;
            screen.Page!.Scope.Kinds[0].OpenCommand.Execute(null);
        }
        else
        {
            screen.Page!.Access.AddItemCommand.Execute(null);
        }

        RenderedShell.Drain();
        var list = app.Named<TickList>(projects ? "Ticks" : "PlaceRows");
        var choices = list.Items.OfType<SeenRow>().Where(row => row.Name.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        Assert.Equal(names, choices.Select(row => row.Name));
        foreach (var row in choices)
        {
            list.ScrollIntoView(row);
            RenderedShell.Drain();
            var choice = Assert.IsType<ListBoxItem>(list.ContainerFromItem(row));
            Assert.Equal(row.Name, ControlAutomationPeer.CreatePeerForElement(choice).GetName());
            var label = Assert.Single(choice.GetVisualDescendants().OfType<MatchText>());
            Assert.Equal(row.Name, label.Whole);
            Assert.True(label.TextLayout.TextLines.Count > 1);
            Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
            Assert.True(label.TranslatePoint(default, choice)!.Value.Y + label.Bounds.Height <= choice.Bounds.Height);
        }
    });

    [Fact]
    public Task A_long_project_name_wraps_before_the_answer_and_the_chevron() => HeadlessSession.On(() =>
    {
        const string project = "customer-notifications-gateway";
        const string environment = "integration-testing-europe-west";
        using var on = new AgentsSample().WithClaude();
        on.Access.Key(project, environment, "PORT");
        on.WithThree().Keep(Who.Agent("cursor"), environment, AccessRule.Allow, project: project);
        using var app = Shown(on, out var screen);
        app.Window.Width = 560;
        screen.Open(screen.Agents[0]);
        RenderedShell.Drain();
        screen.OpenAgent("cursor");
        RenderedShell.Drain();
        var row = Assert.Single(screen.Page!.Access.Own);
        var button = ButtonOf(app, row);
        var name = button.GetVisualDescendants().OfType<WordsText>().Single();
        var others = button.GetVisualDescendants().OfType<Control>().Where(control => control is KpIcon or TextBlock && control != name && control.IsEffectivelyVisible && !control.GetVisualAncestors().OfType<StackPanel>().Any(panel => panel.Classes.Contains("may-about"))).ToList();
        var end = name.TranslatePoint(default, button)!.Value.X + name.Bounds.Width;
        Assert.NotEmpty(others);
        Assert.All(others, control => Assert.True(control.TranslatePoint(default, button)!.Value.X >= end));
        Assert.True(name.TextLayout.TextLines.Count > 1);
        Assert.DoesNotContain(name.TextLayout.TextLines, line => line.HasCollapsed);
        Assert.True(name.TranslatePoint(default, button)!.Value.Y + name.Bounds.Height <= button.Bounds.Height);
        Assert.StartsWith($"{project} {environment}", AutomationProperties.GetName(button), StringComparison.Ordinal);
    });

    [Fact]
    public Task Values_stay_out_of_every_name_a_screen_reader_gets() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out _);
        var names = app.Window.GetVisualDescendants().OfType<Control>().Select(control => ControlAutomationPeer.CreatePeerForElement(control).GetName()).ToList();
        Assert.All(RenderedShell.Secrets, secret => Assert.DoesNotContain(names, name => name?.Contains(secret, StringComparison.Ordinal) == true));
    });

    [Fact]
    public Task A_narrow_window_shows_the_list_or_the_page_and_carries_the_keyboard() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithThree();
        using var app = Shown(on, out var screen);
        app.Window.Width = 560;
        RenderedShell.Drain();
        Assert.True(app.Named<ListBox>("AgentRows").IsEffectivelyVisible);
        screen.Open(screen.Agents[1]);
        RenderedShell.Drain();
        Assert.True(app.Named<Button>("BackToList").IsEffectivelyVisible);
        app.Tap(app.Named<Button>("BackToList"));
        Assert.False(screen.ShowsDetail);
    });

    /// <summary>The arrows go from the agents over the heading to what is set to Never, and Asks gives the keyboard to the row that takes its place.</summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(560)]
    public Task What_is_set_to_Never_is_reached_and_taken_back_with_the_keys(int width) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude().Refusing(Who.Agent("gemini-cli"), Who.Unnamed);
        using var app = Shown(on, out var screen);
        app.Window.Width = width;
        RenderedShell.Drain();
        var list = app.Named<ListBox>("AgentRows");
        list.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
        Press(app, PhysicalKey.ArrowDown);
        Assert.Equal("Gemini CLI", screen.Refused?.Name);
        Assert.Same(list.ContainerFromIndex(2), Focused(app));
        Press(app, PhysicalKey.Enter);

        TakeBack("Gemini CLI");
        Assert.Equal("Tools with no name", screen.Refused?.Name);
        Assert.Same(list.ContainerFromItem(screen.Chosen!), Focused(app));
        Press(app, PhysicalKey.Enter);

        TakeBack("Tools with no name");
        Assert.Same(screen.Agents[0], screen.Chosen);
        Assert.Same(list.ContainerFromIndex(0), Focused(app));

        void TakeBack(string name)
        {
            Assert.True(screen.ShowsDetail);
            app.Named<Button>("Setting").Focus(NavigationMethod.Tab);
            Press(app, PhysicalKey.Space);
            Press(app, PhysicalKey.ArrowUp);
            Press(app, PhysicalKey.Enter);
            Menus.WaitOutTheEntrance();
            RenderedShell.Drain();
            Assert.Equal($"{name}: Asks", app.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live")).Text);
        }
    });

    /// <summary>Its page becomes an agent's, so the keyboard goes to its row, or to the way back where the page stands in the list's place.</summary>
    [Theory]
    [InlineData(1280, true)]
    [InlineData(560, true)]
    [InlineData(1280, false)]
    [InlineData(560, false)]
    public Task A_refused_tool_that_connects_keeps_the_keyboard(int width, bool isBySheet) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude().Refusing(Who.Agent("gemini-cli"));
        using var app = Shown(on, out var screen);
        app.Window.Width = width;
        screen.Open(Assert.Single(screen.Rows.OfType<RefusedTool>()));
        RenderedShell.Drain();
        app.Named<Button>(isBySheet ? "ConnectRefused" : "Setting").Focus(NavigationMethod.Tab);

        if (isBySheet)
        {
            Press(app, PhysicalKey.Enter);
            Assert.NotNull(screen.Connect);
        }

        on.Set(new ConnectedAgent("gemini-cli", "gemini-cli", AgentPresence.Seen));
        RenderedShell.Drain();
        screen.Show(null);
        RenderedShell.Drain();
        Assert.Equal("gemini-cli", screen.Page?.Agent?.Name);
        Assert.Same(width == 560 ? app.Named<Button>("BackToList") : app.Named<ListBox>("AgentRows").ContainerFromItem(screen.Chosen!), Focused(app));
        Assert.Contains(":focus-visible", Focused(app).Classes);
    });

    [Fact]
    public Task The_first_agent_connected_from_the_empty_list_has_the_keyboard() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront");
        using var app = Shown(on, out var screen);
        app.Named<Button>("ConnectFromEmpty").Focus(NavigationMethod.Tab);
        Press(app, PhysicalKey.Enter);
        Assert.NotNull(screen.Connect);
        on.WithClaude();
        on.Set(on.Agents[0]);
        screen.Show(null);
        RenderedShell.Drain();
        Assert.Same(app.Named<ListBox>("AgentRows").ContainerFromIndex(0), Focused(app));
    });

    [Fact]
    public Task The_last_Never_without_an_agent_gives_the_keyboard_to_Connect() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").Refusing(Who.Agent("gemini-cli"));
        using var app = Shown(on, out var screen);
        var connect = app.Named<Button>("ConnectFromEmpty");
        var list = app.Named<ListBox>("AgentRows");
        Assert.True(connect.IsEffectivelyVisible);
        Assert.True(connect.TranslatePoint(new Point(0, connect.Bounds.Height), app.Window)!.Value.Y <= list.TranslatePoint(default, app.Window)!.Value.Y);
        screen.Open(Assert.Single(screen.Rows.OfType<RefusedTool>()));
        RenderedShell.Drain();
        app.Named<Button>("Setting").Focus(NavigationMethod.Tab);
        screen.Refused!.WhenItAsks[0].Choices[0].Command!.Execute(null);
        RenderedShell.Drain();
        Assert.False(list.IsVisible);
        Assert.Same(connect, Focused(app));
    });

    /// <summary>A long name is cut before Never in the list and whole on its page, and what its row says wraps rather than being cut.</summary>
    [Theory]
    [InlineData(1280, 800, 100)]
    [InlineData(720, 520, 100)]
    [InlineData(1280, 800, 200)]
    [InlineData(720, 520, 200)]
    public Task A_long_refused_name_is_cut_in_the_list_and_whole_on_its_page(int width, int height, int zoom) => HeadlessSession.On(() =>
    {
        try
        {
            InterfaceZoom.Set(zoom);
            var name = string.Concat(Enumerable.Repeat("gateway-", AgentNames.MaximumLength / 8));
            using var on = new AgentsSample().WithClaude().Refusing(Who.Agent(name));
            using var app = Shown(on, out var screen);
            (app.Window.Width, app.Window.Height) = (width, height);
            RenderedShell.Drain();
            var list = app.Named<ListBox>("AgentRows");
            var row = list.ContainerFromIndex(2)!;
            var texts = row.GetVisualDescendants().OfType<TextBlock>().ToList();
            var never = texts.Single(text => text.Text == "Never");
            Assert.DoesNotContain(never.TextLayout.TextLines, line => line.HasCollapsed);
            Assert.True(never.TranslatePoint(new Point(never.Bounds.Width, 0), row)!.Value.X <= row.Bounds.Width);

            if (list.Bounds.Width < 400)
            {
                Assert.Contains(texts.Single(text => text.Text == name).TextLayout.TextLines, line => line.HasCollapsed);
            }

            screen.Open((IAgentsRow)list.Items[2]!);
            RenderedShell.Drain();
            var page = app.Window.GetVisualDescendants().OfType<RefusedToolView>().Single();

            foreach (var text in page.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible))
            {
                Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.True(text.TranslatePoint(new Point(text.TextLayout.Width, 0), page)!.Value.X <= page.Bounds.Width, text.Text);
            }
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    [Theory]
    [InlineData(800, 100)]
    [InlineData(720, 100)]
    [InlineData(800, 200)]
    public Task Picking_a_tool_shows_both_choices_without_taking_the_keyboard(int height, int zoom) => HeadlessSession.On(() =>
    {
        string[] projects = ["shopfront", "billing", "reports", "warehouse", "support"];
        using var on = new AgentsSample(projects) { NotConnectedHere = ["cursor"] }.WithClaude();

        foreach (var project in projects)
        {
            on.Keep(Who.AllAgents, "dev", AccessRule.Allow, project: project);
        }

        using var app = Shown(on, out var screen);
        (app.Window.Width, app.Window.Height) = (1280, height);
        InterfaceZoom.Set(zoom);

        try
        {
            screen.StartConnectCommand.Execute(null);
            RenderedShell.Drain();
            var sheet = screen.Connect!;
            var tools = app.Named<ItemsControl>("Tools");
            var cursor = tools.GetVisualDescendants().OfType<RadioButton>().Single(tile => tile.DataContext is ChoiceTile { Name: "Cursor" });
            Assert.False(sheet.OffersMore);
            Assert.True(cursor.Focus(NavigationMethod.Tab));
            Press(app, PhysicalKey.Space);

            Assert.Equal(projects.Length, sheet.More.Count);
            Assert.Same(cursor, Focused(app));
            ChoiceInView(app);
            var scroll = tools.FindAncestorOfType<ScrollViewer>()!;
            Assert.True(scroll.Offset.Y > 0, $"the choice already fit in {scroll.Viewport} at the top");
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    [Fact]
    public Task The_sheet_leaves_the_scroll_alone_until_a_choice_appears_or_its_lines_change() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront") { NotConnectedHere = ["cursor"] }.WithClaude();
        using var app = Shown(on, out var screen);
        (app.Window.Width, app.Window.Height) = (1280, 520);
        screen.OpenConnect("cursor");
        RenderedShell.Drain();
        var sheet = screen.Connect!;
        var scroll = app.Named<ItemsControl>("Tools").FindAncestorOfType<ScrollViewer>()!;
        Assert.True(sheet.ConnectsHere);
        Assert.False(sheet.OffersMore);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        Assert.Equal(0, scroll.Offset.Y);

        on.Keep(Who.AllAgents, "dev", AccessRule.Allow);
        RenderedShell.Drain();
        ChoiceInView(app);
        scroll.Offset = default;
        RenderedShell.Drain();
        Assert.Equal(0, scroll.Offset.Y);

        on.Keep(Who.AllAgents, "dev", AccessRule.Allow, project: "shopfront");
        RenderedShell.Drain();
        Assert.Equal(2, sheet.More.Count);
        ChoiceInView(app);
    });

    /// <summary>The choice of what a second tool gets is made with the keys, its words are said as they show, and none is cut in a narrow window or at the largest text.</summary>
    [Theory]
    [InlineData(1280, 100)]
    [InlineData(560, 100)]
    [InlineData(1280, 200)]
    public Task What_a_second_tool_gets_is_read_whole_and_chosen_with_the_keys(int width, int zoom) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample { NotConnectedHere = ["cursor"] }.WithClaude().Keep(Who.AllAgents, "dev", AccessRule.Allow);
        using var app = Shown(on, out var screen);
        app.Window.Width = width;
        InterfaceZoom.Set(zoom);

        try
        {
            screen.OpenConnect("cursor");
            RenderedShell.Drain();
            var sheet = screen.Connect!;
            Assert.Single(app.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && Announcer.GetSays(text) == sheet.MoreSpoken);
            var tiles = ChoiceInView(app);
            Assert.Equal(["Ask each time", "Same as your other tools"], tiles.Select(tile => AutomationProperties.GetName(tile)));
            Assert.All(tiles.SelectMany(tile => tile.GetVisualDescendants().OfType<TextBlock>()), text => Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed));
            tiles[0].Focus(NavigationMethod.Tab);
            Press(app, PhysicalKey.Tab);
            Press(app, PhysicalKey.Space);
            Assert.Same(tiles[1], Focused(app));
            Assert.Equal((false, true), (sheet.MoreTiles[0].IsTaken, sheet.MoreTiles[1].IsTaken));
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    /// <summary>One row's menu opens with the keyboard in it; of several rows, the first takes the keyboard and nothing opens.</summary>
    [Theory]
    [InlineData(1, 1100)]
    [InlineData(2, 1100)]
    [InlineData(1, 560)]
    public Task Settings_opened_for_a_request_are_in_view_with_the_keyboard_there(int count, int width) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample([.. Enumerable.Range(1, 30).Select(number => $"made-up-{number:00}"), "shopfront", "zebra"]).WithClaude();
        using var app = Shown(on, out var screen);
        app.Window.Width = width;
        app.Window.Height = 600;
        app.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();
        app.Shell.OpenAgents(app.Session, page => page.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Access = [.. new[] { "shopfront", "zebra" }.Take(count).Select(project => Use(on, project))] }));
        RenderedShell.Drain();
        screen = Assert.IsType<AgentsViewModel>(app.Shell.Content);
        var button = ButtonOf(app, Row(screen, "shopfront dev"));
        Assert.Equal(count == 1, button.Flyout!.IsOpen);
        Assert.Equal(count == 1, Focused(app) is MenuItem);
        var top = button.TranslatePoint(default, app.Window)!.Value.Y;
        Assert.InRange(top, 0, app.Window.Height - button.Bounds.Height);

        if (count == 1)
        {
            Press(app, PhysicalKey.Escape);
        }

        Assert.Same(button, Focused(app));
        Assert.Equal(count, app.Window.GetVisualDescendants().OfType<Border>().Count(border => border.Classes.Contains("may-mark") && border.IsEffectivelyVisible));
        Assert.Equal("Decides the request", AutomationProperties.GetHelpText(button));
    });

    /// <summary>A card is another window, so the menu waits for keypaste's own to come forward, and for a person who went elsewhere meanwhile it stays closed.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_rows_menu_opens_only_once_the_window_is_in_front(bool hasMoved) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var app = Shown(on, out var screen);
        WindowInput.Deactivate(app.Window);

        app.Shell.OpenAgents(app.Session, page => page.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Access = [Use(on, "shopfront")] }));
        RenderedShell.Drain();

        screen = Assert.IsType<AgentsViewModel>(app.Shell.Content);
        var button = ButtonOf(app, Row(screen, "shopfront dev"));
        Assert.Same(button, Focused(app));
        Assert.False(button.Flyout!.IsOpen);

        if (hasMoved)
        {
            ButtonOf(app, screen.Page!.Access.Everything[0]).Focus(NavigationMethod.Tab);
        }

        WindowInput.ActivateFromAnotherApp(app.Window);
        RenderedShell.Drain();
        Assert.Equal(!hasMoved, button.Flyout.IsOpen);
    });

    [Fact]
    public Task A_row_opened_for_a_request_is_shown_whole() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var app = Shown(on, out _);
        app.Window.Height = 600;
        RenderedShell.Drain();
        app.Shell.OpenAgents(app.Session, page => page.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Scope = [new ScopeSetting(ScopeKind.ReadValues)] }));
        RenderedShell.Drain();

        var row = Assert.IsAssignableFrom<Control>(Focused(app)).FindAncestorOfType<ScopeRowView>()!;
        var page = row.FindAncestorOfType<ScrollViewer>()!;
        Assert.True(page.Offset.Y > 0);
        Assert.InRange(row.TranslatePoint(new Point(0, row.Bounds.Height), page)!.Value.Y, 0, page.Bounds.Height + 0.5);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Scope_opened_for_a_request_puts_the_keyboard_on_what_hides_it(bool isProject) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample([.. Enumerable.Range(1, 30).Select(number => $"made-up-{number:00}"), "zebra"]).WithClaude();
        using var app = Shown(on, out var screen);
        var project = isProject ? on.Access.Place("zebra", "dev").ProjectId : null;
        app.Shell.OpenAgents(app.Session, page => page.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Scope = [new ScopeSetting(ScopeKind.Projects, project)] }));
        RenderedShell.Drain();
        screen = Assert.IsType<AgentsViewModel>(app.Shell.Content);
        var focused = Focused(app);

        if (isProject)
        {
            Assert.Equal(project, Assert.IsType<SeenRow>(Assert.IsType<ListBoxItem>(focused).DataContext).Id);
        }
        else
        {
            Assert.Same(screen.Page!.Scope.Kinds[0], Assert.IsType<HeldSwitch>(focused).DataContext);
        }

        Assert.InRange(focused.TranslatePoint(default, app.Window)!.Value.Y, 0, app.Window.Height - focused.Bounds.Height);
        Assert.Single(app.Window.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("may-mark") && border.IsEffectivelyVisible);
    });

    /// <summary>The notice is said as it shows and as it ends, never as minutes pass, and a button that goes with the keyboard hands it on.</summary>
    [Fact]
    public Task A_request_over_the_page_is_said_twice_and_keeps_the_keyboard() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out var screen);
        using var notice = Notice(on);
        app.Shell.OpenAgents(app.Session, page => page.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Access = [Use(on, AgentsSample.Services), Use(on, AgentsSample.Services) with { Actions = AccessActions.Save }] }, notice));
        RenderedShell.Drain();
        Assert.StartsWith("Claude Code wants to use your keypaste-services dev keys", Live(), StringComparison.Ordinal);
        var said = Live();
        on.Clock.Advance(TimeSpan.FromMinutes(5));
        RenderedShell.Drain();
        Assert.Contains("53 minutes", app.Named<WordsText>("RequestAbout").Inlines!.Text, StringComparison.Ordinal);
        Assert.Equal(said, Live());
        Assert.Empty(ReachableControls.Problems(app.Window));

        app.Named<Button>("BackToRequest").Focus(NavigationMethod.Tab);
        Press(app, PhysicalKey.Enter);
        Assert.Equal("back", Assert.Single(on.Asked));
        notice.End(RequestEnd.Refused);
        RenderedShell.Drain();
        Assert.Equal("This request was refused. Nothing was given. Later ones are refused too", Live());
        Assert.Equal("DismissRequest", Focused(app).Name);
        Assert.Empty(ReachableControls.Problems(app.Window));
        Press(app, PhysicalKey.Enter);
        Assert.False(Assert.IsType<AgentsViewModel>(app.Shell.Content).Page!.HasRequest);
        Assert.IsType<TabStripItem>(Focused(app));

        string? Live() => app.Window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("live")).Text;
    });

    [Theory]
    [InlineData(560, 100)]
    [InlineData(1100, 200)]
    public Task A_request_over_the_page_wraps_beside_its_button(int width, int zoom) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out _);
        app.Window.Width = width;
        using var notice = Notice(on);
        InterfaceZoom.Set(zoom);

        try
        {
            app.Shell.OpenAgents(app.Session, page => page.OpenSettings(new DecidingSettings(AgentsSample.Claude), notice));
            RenderedShell.Drain();

            foreach (var end in new RequestEnd?[] { null, RequestEnd.GoesThroughWhenAskedAgain })
            {
                if (end is { } how)
                {
                    notice.End(how);
                    RenderedShell.Drain();
                }

                var button = app.Named<Button>(end is null ? "BackToRequest" : "DismissRequest");
                var about = app.Named<WordsText>("RequestAbout");
                var right = about.TranslatePoint(new Point(about.Bounds.Width, 0), app.Window)!.Value.X;
                var left = button.TranslatePoint(default, app.Window)!.Value.X;
                Assert.InRange(left, right, app.Window.Bounds.Width - button.Bounds.Width);
                Assert.DoesNotContain(about.TextLayout.TextLines, line => line.HasCollapsed);
            }
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    private static List<RadioButton> ChoiceInView(RenderedShell app)
    {
        var choices = app.Named<ItemsControl>("MoreTiles");
        var scroll = choices.FindAncestorOfType<ScrollViewer>()!;
        var tiles = choices.GetVisualDescendants().OfType<RadioButton>().ToList();
        Assert.Equal(2, tiles.Count);
        Assert.All(tiles, Whole);
        Whole(app.Named<ItemsControl>("More").GetVisualDescendants().OfType<TextBlock>().Last());
        return tiles;

        void Whole(Control control)
        {
            var bounds = new Rect(control.TranslatePoint(default, scroll)!.Value, control.Bounds.Size);
            Assert.True(control.IsEffectivelyVisible && bounds.Width > 0 && bounds.Height > 0 && new Rect(scroll.Viewport).Contains(bounds),
                $"{control.DataContext} at {bounds} is not wholly in {scroll.Viewport} at {scroll.Offset}");
        }
    }

    private static AgentSettingRow Row(AgentsViewModel screen, string name)
    {
        var access = screen.Page!.Access;
        return access.Everything.Concat(access.Projects).Concat(access.Outside).Concat(access.Also).First(row => row.FullName == name);
    }

    private static AccessSetting Use(AgentsSample on, string project)
    {
        var place = on.Access.Place(project, "dev");
        return new(AccessActions.Use, new AccessPlace { Vault = on.Current.Vault, Project = place.ProjectId, Stage = place.EnvironmentId });
    }

    private static RequestNoticeViewModel Notice(AgentsSample on)
    {
        AgentAsk ask = new(Who.Agent(AgentsSample.Claude), "Claude Code", AskedFor.Command, [on.Database]) { Tool = AgentsSample.Claude, What = "npm run migrate", In = on.Access.Place(AgentsSample.Services, "dev"), At = AgentsSample.Now };
        return new(new AgentQuestion(ask), AgentsSample.Now.AddMinutes(58), on.Clock, () => on.Asked.Add("back"), run => run());
    }

    private static ConnectAgentViewModel OpenConnect(AgentsViewModel screen, int tile = 0)
    {
        screen.StartConnectCommand.Execute(null);
        screen.Connect!.Tiles[tile].IsTaken = true;
        screen.Connect!.ContinueCommand.Execute(null);
        return screen.Connect;
    }

    private static Button ButtonOf(RenderedShell app, AgentSettingRow row) =>
        app.Window.GetVisualDescendants().OfType<SettingRowView>().Single(view => view.DataContext == row).GetVisualDescendants().OfType<Button>().First();

    private static Control Focused(RenderedShell app) => Assert.IsAssignableFrom<Control>(app.Window.FocusManager?.GetFocusedElement());

    private static void Press(RenderedShell app, PhysicalKey key)
    {
        app.Window.KeyPressQwerty(key, RawInputModifiers.None);
        app.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }

    private static RenderedShell Shown(AgentsSample on, out AgentsViewModel screen)
    {
        RenderedShell app = new();
        app.Shell.AgentsOf = _ => (on, on);
        screen = app.Show<AgentsViewModel>(DestinationKind.AgentActivity);
        screen.Tabs.Chosen = AgentTab.Access;
        RenderedShell.Drain();
        return app;
    }
}
