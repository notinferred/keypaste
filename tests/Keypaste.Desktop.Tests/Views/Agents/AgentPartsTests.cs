using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.Views.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Agents;

/// <summary>The parts of an agent's two pages, from the keyboard, to a screen reader and with more rows than fit.</summary>
[Trait("Level", "UI")]
public sealed class AgentPartsTests
{
    [Fact]
    public Task Arrow_keys_move_between_the_pages_and_a_screen_reader_says_which_is_chosen() => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new();
        Button after = new() { Content = "After" };
        on.Draw(new AgentTabsView { DataContext = on.Tabs }, after);
        var strip = on.App.Window.GetVisualDescendants().OfType<TabStrip>().Single();
        var tabs = strip.GetVisualDescendants().OfType<TabStripItem>().ToList();
        Assert.Equal(["Scope", "Access"], tabs.Select(tab => Peer(tab).GetName()));
        Assert.Equal(AutomationControlType.Tab, Peer(strip).GetAutomationControlType());
        Assert.All(tabs, tab => Assert.Equal(AutomationControlType.TabItem, Peer(tab).GetAutomationControlType()));
        Assert.Equal([true, false], tabs.Select(IsSaidChosen));

        tabs[0].Focus(NavigationMethod.Tab);
        Press(on, PhysicalKey.ArrowRight);
        Assert.True(on.Tabs.ShowsAccess);
        Assert.Same(tabs[1], Focused(on));
        Assert.Equal([false, true], tabs.Select(IsSaidChosen));
        Press(on, PhysicalKey.Tab);
        Assert.Same(after, Focused(on));
        Press(on, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(tabs[1], Focused(on));
        Press(on, PhysicalKey.ArrowLeft);
        Assert.True(on.Tabs.ShowsScope);

        static bool IsSaidChosen(TabStripItem tab) => ((ISelectionItemProvider)Peer(tab)).IsSelected;
    });

    [Fact]
    public Task A_switch_moves_only_once_its_change_is_made() => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new();
        var asked = 0;
        ScopeRow row = new("globe", "Logins") { About = "Searched by name", Turn = () => asked++ };
        on.DrawScope([row]);
        var button = on.View<ScopeRowView>(row).GetVisualDescendants().OfType<HeldSwitch>().Single();
        button.Focus(NavigationMethod.Tab);
        Press(on, PhysicalKey.Space);
        Assert.Equal((1, false), (asked, button.IsChecked));

        // A drag of the knob asks as a press does.
        var from = button.TranslatePoint(new Point(8, 12), on.App.Window)!.Value;
        on.App.Window.MouseDown(from, MouseButton.Left);
        on.App.Window.MouseMove(from + new Vector(12, 0), RawInputModifiers.LeftMouseButton);
        on.App.Window.MouseUp(from + new Vector(12, 0), MouseButton.Left);
        RenderedShell.Drain();
        Assert.Equal((2, false), (asked, button.IsChecked));

        // A screen reader turns it, which reaches no key and no pointer.
        ((IToggleProvider)Peer(button)).Toggle();
        RenderedShell.Drain();
        Assert.Equal((3, false), (asked, button.IsChecked));

        Assert.Equal("Logins", Peer(button).GetName());
        Assert.Equal("Searched by name", AutomationProperties.GetHelpText(button));

        foreach (var (held, said) in new (bool?, ToggleState)[] { (true, ToggleState.On), (null, ToggleState.Indeterminate), (false, ToggleState.Off) })
        {
            row.IsOn = held;
            RenderedShell.Drain();
            Assert.Equal(said, ((IToggleProvider)Peer(button)).ToggleState);
        }
    });

    [Fact]
    public Task Projects_has_one_stop_to_open_and_one_to_switch_and_opens_to_its_list() => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new();
        var projects = AgentPartsSample.ProjectSwitch();
        var logins = AgentPartsSample.Switch("globe", "Logins", "Searched by name", false);
        on.DrawScope([projects, logins]);
        var view = on.View<ScopeRowView>(projects);
        var opener = view.GetVisualDescendants().OfType<OpeningButton>().Single();
        var expands = (IExpandCollapseProvider)Peer(opener);
        Assert.Equal(("Projects: 2 of 3", ExpandCollapseState.Collapsed), (Peer(opener).GetName(), expands.ExpandCollapseState));

        opener.Focus(NavigationMethod.Tab);
        Press(on, PhysicalKey.Tab);
        Assert.Same(view.GetVisualDescendants().OfType<HeldSwitch>().Single(), Focused(on));
        Press(on, PhysicalKey.Tab);
        Assert.Same(on.View<ScopeRowView>(logins).GetVisualDescendants().OfType<HeldSwitch>().Single(), Focused(on));

        opener.Focus(NavigationMethod.Tab);
        Press(on, PhysicalKey.Space);
        Assert.Same(opener, Focused(on));
        Assert.Equal(ExpandCollapseState.Expanded, expands.ExpandCollapseState);
        var list = view.GetVisualDescendants().OfType<TickList>().Single();
        Assert.Equal(4, list.GetRealizedContainers().Count());
        Assert.Equal("Projects", Peer(list).GetName());
    });

    [Fact]
    public Task A_picked_row_is_removed_by_its_own_name_and_the_next_takes_the_keyboard() => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new();
        System.Collections.ObjectModel.ObservableCollection<ScopeRow> picked = [];

        foreach (var name in new[] { "Host", "northwind.dev", "imports" })
        {
            ScopeRow? row = null;
            row = new ScopeRow("folder", name) { About = "Folder, 8 items", Remove = () => picked.Remove(row!) };
            picked.Add(row);
        }

        on.Draw(new ScopeRowsView { DataContext = picked });
        Assert.Equal(["Remove Host", "Remove northwind.dev", "Remove imports"], Removers().Select(button => Peer(button).GetName()));
        Removers()[1].Focus(NavigationMethod.Tab);
        Press(on, PhysicalKey.Space);
        Assert.Equal(["Host", "imports"], picked.Select(row => row.Name));
        Assert.Equal("Remove imports", Peer(Focused(on)).GetName());
        Press(on, PhysicalKey.Space);
        Assert.Equal("Remove Host", Peer(Focused(on)).GetName());

        List<Button> Removers() => [.. on.App.Window.GetVisualDescendants().OfType<Button>().Where(button => button.Name == "TakeOut" && button.IsEffectivelyVisible)];
    });

    [Fact]
    public Task Opening_a_row_keeps_the_keyboard_and_what_it_holds_comes_next_in_every_order() => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new();
        on.DrawAccess();
        var (opener, answer) = (on.ButtonsOf("keypaste-services")[0], on.ButtonsOf("keypaste-services")[1]);
        Assert.Equal("keypaste-services", Peer(opener).GetName());
        Assert.Equal("keypaste-services: Some ask", Peer(answer).GetName());
        opener.Focus(NavigationMethod.Tab);
        Press(on, PhysicalKey.Space);
        Assert.Same(opener, Focused(on));
        Assert.Equal(ExpandCollapseState.Expanded, ((IExpandCollapseProvider)Peer(opener)).ExpandCollapseState);

        Assert.Equal("chevron-down", opener.GetVisualDescendants().OfType<KpIcon>().First().Icon);
        List<string?> walked = [];

        for (var step = 0; step < 5; step++)
        {
            Press(on, PhysicalKey.Tab);
            walked.Add(Peer(Focused(on)).GetName());
        }

        Assert.Equal(["keypaste-services: Some ask", "keypaste-services dev: Without asking, until keypaste locks", "keypaste-services prod: Asks", "shopfront", "shopfront: Some ask"], walked);
        AssertInOrder(on);
        opener.Focus(NavigationMethod.Tab);
        Press(on, PhysicalKey.Space);
        Assert.Same(opener, Focused(on));
        Assert.DoesNotContain(on.Rows, row => row.Words.Key == "keypaste-services/dev");
        Assert.False(answer.Flyout!.IsOpen);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task A_project_that_moves_keeps_the_keyboard_as_other_projects_come_and_go(int button) => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new();
        on.DrawAccess();
        var project = on.Row("shopfront");
        Assert.True(on.ButtonsOf("shopfront")[button].Focus(NavigationMethod.Tab));

        on.Projects = ["shopfront", "orders", "keypaste-services"];
        on.Refresh();
        RenderedShell.Drain();

        Assert.Equal(["projects", "production", "shopfront", "orders", "keypaste-services", "logins"], on.Rows.Select(row => row.Words.Key));
        Assert.Same(project, on.Row("shopfront"));
        Assert.Same(on.ButtonsOf("shopfront")[button], Focused(on));
        AssertInOrder(on);
    });

    [Fact]
    public Task A_kind_opens_to_its_folders_and_a_folder_to_its_items() => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new();
        on.DrawAccess();
        Tap("logins");
        Tap("host");
        Assert.Equal(["logins", "cv", "host", "item northwind.dev"], on.Rows.Skip(5).Select(row => row.Words.Key));
        Assert.Equal("Some never", on.Row("host").Value);
        Assert.Equal((true, false, true), (on.Row("host").Signs.IsFree, on.Row("host").Signs.IsAsk, on.Row("host").Signs.IsNo));
        AssertInOrder(on);

        void Tap(string key)
        {
            WindowInput.Reveal(on.App.Window, on.ButtonsOf(key)[0]);
            WindowInput.Tap(on.App.Window, on.ButtonsOf(key)[0]);
        }
    });

    [Fact]
    public Task Only_the_rows_near_the_view_are_made_and_Tab_goes_through_all_of_them() => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new()
        {
            Projects = [.. Enumerable.Range(1, 300).Select(at => $"project-{at}")],
            Items = [.. Enumerable.Range(1, 3000).Select(at => $"site-{at}.example")],
        };
        on.Open.UnionWith(["logins", "host"]);
        on.DrawAccess();
        Assert.True(on.Rows.Count > 3300);
        Assert.InRange(Made(), 5, 60);

        on.ButtonsOf("project-1")[0].Focus(NavigationMethod.Tab);

        for (var step = 1; step <= 80; step++)
        {
            Press(on, PhysicalKey.Tab);
            var project = $"project-{1 + (step / 2)}";
            Assert.Equal(step % 2 == 0 ? project : $"{project}: Some ask", Peer(Focused(on)).GetName());
        }

        for (var step = 79; step >= 0; step--)
        {
            Press(on, PhysicalKey.Tab, RawInputModifiers.Shift);
            Assert.StartsWith($"project-{1 + (step / 2)}", Peer(Focused(on)).GetName(), StringComparison.Ordinal);
        }

        Assert.InRange(Made(), 5, 60);
        AssertInOrder(on);

        int Made() => on.App.Window.GetVisualDescendants().OfType<SettingRowView>().Count();
    });

    [Theory]
    [InlineData("Everything Claude Code can see, and what you add later")]
    [InlineData("The 2 projects ticked now. One you tick later asks")]
    public Task An_answers_menu_says_what_it_covers_how_long_and_what_still_asks(string covers) => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new();
        var row = on.Everything([new Word(covers)], string.Empty, asking: 9);
        on.Draw(new SettingRowsView { DataContext = new[] { row } });
        var button = on.View<SettingRowView>(row).GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible);
        button.Focus(NavigationMethod.Tab);
        var (menu, drawn) = Menus.Open(button);
        Assert.Equal(covers, Peer(Menus.Presenter(menu)).GetName());
        Assert.Contains(covers, ShownText.Runs(drawn));
        Assert.Contains("Until you change it", ShownText.Runs(drawn));
        Assert.Contains("and 6 more", ShownText.Runs(drawn));
        var rows = Menus.Rows(menu).Where(item => item.Focusable && item.IsEffectivelyEnabled).ToList();
        Assert.Equal(["Asks", "Without asking, Until you change it", "Never", "Stop asking there too"], rows.Select(item => Peer(item).GetName()));
        const string asking = "keypaste-services prod, project-1 prod, project-2 prod and 6 more";
        Assert.Equal(asking, AutomationProperties.GetHelpText(rows[^1]));
        Assert.EndsWith(asking, AutomationProperties.GetHelpText(rows[1]), StringComparison.Ordinal);
        Assert.Same(rows[1], drawn.FocusManager?.GetFocusedElement());
        Menus.Choose(menu, rows[^1]);
        Assert.Same(button, Focused(on));
    });

    [Theory]
    [InlineData(1280, 800, 100)]
    [InlineData(720, 520, 100)]
    [InlineData(1280, 800, 200)]
    [InlineData(720, 520, 200)]
    public Task Nothing_is_cut_with_long_names(int width, int height, int zoom) => HeadlessSession.On(() =>
    {
        using AgentPartsSample on = new(width, height) { Projects = [AgentPartsSample.LongProject], Items = [AgentPartsSample.LongName] };

        try
        {
            InterfaceZoom.Set(zoom);
            on.Open.UnionWith([AgentPartsSample.LongProject, "logins", "host"]);
            on.DrawAccess();
            AssertWhole(on);
            var projects = AgentPartsSample.ProjectSwitch(name: AgentPartsSample.LongProject);
            projects.IsOpen = true;
            on.DrawScope([projects], AgentPartsSample.Picked("folder", AgentPartsSample.LongName, "Folder, 8 items"));
            AssertWhole(on);
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    private static void AssertWhole(AgentPartsSample on)
    {
        Assert.Empty(ReachableControls.Problems(on.App.Window).Concat(LabelledFields.Problems(on.App.Window)).Concat(RepeatedViews.Problems(on.App.Window)).Concat(ButtonRoom.Problems(on.App.Window)));
        var names = on.App.Window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("may-name") || text.Classes.Contains("may-value") || text.Classes.Contains("may-small")).ToList();
        Assert.NotEmpty(names);
        Assert.All(names, text => Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed));
    }

    // The order a screen reader walks is that of the panel's children, and what is drawn goes down the page.
    private static void AssertInOrder(AgentPartsSample on)
    {
        var panel = on.App.Window.GetVisualDescendants().OfType<RowsInOrder>().Last();
        var keys = panel.Children.Where(row => row.IsVisible).Select(row => ((AgentSettingRow)row.DataContext!).Words.Key).ToList();
        Assert.Equal(on.Rows.Select(row => row.Words.Key).Where(keys.Contains), keys);
    }

    private static AutomationPeer Peer(Control control) => ControlAutomationPeer.CreatePeerForElement(control);

    private static Control Focused(AgentPartsSample on) => Assert.IsAssignableFrom<Control>(on.App.Window.FocusManager?.GetFocusedElement());

    private static void Press(AgentPartsSample on, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        on.App.Window.KeyPressQwerty(key, modifiers);
        on.App.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }
}
