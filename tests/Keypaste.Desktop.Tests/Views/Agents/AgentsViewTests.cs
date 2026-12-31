using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Agents;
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
            ("page", _ => { }),
            ("reading", screen => screen.Page!.Others.Single(row => row.Words.Key == "reading").PressCommand.Execute(null)),
            ("changing", screen => screen.Page!.Others.Single(row => row.Words.Key == "changing").PressCommand.Execute(null)),
            ("tools", screen => screen.StartConnectCommand.Execute(null)),
            ("changes", screen => OpenConnect(screen)),
            ("choice", screen =>
            {
                screen.Page!.Uses[0].Choices.Single(choice => choice.Label == "Without asking").Command!.Execute(null);
                Assert.True(OpenConnect(screen, 1).OffersMore);
            }),
            ("repair", screen => screen.Page!.RepairCommand.Execute(null)),
            ("disconnect", screen => screen.Page!.DisconnectCommand.Execute(null)),
            ("question", screen => screen.Page!.Others[^1].PressCommand.Execute(null)),
            ("question-stopped", screen =>
            {
                screen.Page!.Others[^1].PressCommand.Execute(null);
                screen.OwnQuestion!.ChangeCommand.Execute(null);
                screen.Page.Others[^1].PressCommand.Execute(null);
                Assert.True(screen.OwnQuestion!.IsStopped);
            }),
            ("projects", screen => OpenSee(screen, "Projects…")),
            ("picker", screen => OpenSee(screen, "You pick…")),
            ("connected", screen => OpenConnect(screen).ConnectCommand.Execute(null)),
            ("when", screen => screen.Page!.ChangeWhenCommand.Execute(null)),
            ("add", screen => screen.Page!.AddPlaceCommand.Execute(null)),
        })
        {
            using var on = new AgentsSample("shopfront") { IsQuestionStopped = true }.WithClaude().WithDeeds();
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
    [InlineData("when")]
    [InlineData("add")]
    [InlineData("see")]
    public Task A_sheet_says_its_title_as_it_opens(string name) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var app = Shown(on, out var screen);

        if (name == "see")
        {
            OpenSee(screen, "Projects…");
        }
        else
        {
            (name == "when" ? screen.Page!.ChangeWhenCommand : screen.Page!.AddPlaceCommand).Execute(null);
        }

        RenderedShell.Drain();
        Assert.Single(app.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && Announcer.GetSays(text) == screen.Sheet!.Title);
    });

    [Theory]
    [InlineData("AddAnAgent")]
    [InlineData("ChangeWhen")]
    [InlineData("AddPlace")]
    public Task A_sheet_takes_the_keyboard_and_gives_it_back(string opener) => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out var screen);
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
    public Task Space_ticks_a_row_and_an_arrow_only_moves() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var app = Shown(on, out var screen);
        OpenSee(screen, "Projects…");
        RenderedShell.Drain();
        var list = app.Named<TickList>("SeenProjects");
        var picker = screen.See!.Picker;
        list.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
        Press(app, PhysicalKey.Space);
        Assert.False(picker.ProjectRows[0].IsOn);
        Press(app, PhysicalKey.ArrowDown);
        Assert.True(picker.ProjectRows[1].IsOn);
        Press(app, PhysicalKey.Space);
        Assert.False(picker.ProjectRows[1].IsOn);
        Assert.True(picker.ProjectRows[2].IsOn);
        Assert.Same(list.ContainerFromIndex(1), Focused(app));
    });

    [Fact]
    public Task A_row_says_its_answer_and_its_menu_changes_it_from_the_keyboard_and_gives_the_keyboard_back() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out var screen);
        var row = screen.Page!.Uses[0];
        var button = ButtonOf(app, row);
        Assert.Equal("Development: Asks once", AutomationProperties.GetName(button));
        button.Focus(NavigationMethod.Tab);
        var (menu, _) = Menus.Open(button);
        Assert.Equal(["Asks", "Without asking", "Never"], row.Choices.Select(choice => choice.Label));
        Menus.Choose(menu, Menus.Rows(menu).Single(item => item.DataContext is AgentSettingChoice { Label: "Never" }));
        Assert.Equal("Development: Never", AutomationProperties.GetName(button));
        Assert.Same(button, ButtonOf(app, screen.Page.Uses[0]));
        Assert.Same(button, Focused(app));
    });

    [Fact]
    public Task The_chevron_of_a_row_with_parts_points_up_while_they_show() => HeadlessSession.On(() =>
    {
        using var on = new AgentsSample().WithClaude();
        using var app = Shown(on, out var screen);
        Assert.Equal("chevron-down", Chevron());
        screen.Page!.Others.Single(row => row.Words.Key == "changing").PressCommand.Execute(null);
        RenderedShell.Drain();
        Assert.Equal("chevron-up", Chevron());

        string? Chevron() => ButtonOf(app, screen.Page!.Others.Single(row => row.Words.Key == "changing")).GetVisualDescendants().OfType<KpIcon>().Last().Icon;
    });

    [Fact]
    public Task A_long_project_name_wraps_before_the_answer_and_the_chevron() => HeadlessSession.On(() =>
    {
        const string project = "customer-notifications-gateway";
        const string environment = "integration-testing-europe-west";
        using var on = new AgentsSample().WithClaude();
        on.Access.Key(project, environment, "PORT");
        on.Keep(Who.AllAgents, environment, AccessRule.Allow, project: project);
        using var app = Shown(on, out var screen);
        app.Window.Width = 560;
        screen.Open(screen.Agents[0]);
        RenderedShell.Drain();
        var row = screen.Page!.Uses.Single(row => row.Spoken.StartsWith(project, StringComparison.Ordinal));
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
        using var on = new AgentsSample { NotConnectedHere = ["cursor"] }.WithClaude();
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

        on.Keep(Who.AllAgents, "prod", AccessRule.Allow);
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

    private static void OpenSee(AgentsViewModel screen, string choice) =>
        screen.Page!.Others.Concat(screen.Page.Uses).Single(row => Access.Word.Join(row.Name) == "Can see").Choices.Single(each => each.Label == choice).Command!.Execute(null);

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
        return app;
    }
}
