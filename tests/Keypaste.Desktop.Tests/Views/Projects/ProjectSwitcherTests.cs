using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Where the sidebar lists no projects, the open project's name opens a menu of them; beside the sidebar's own list it is plain text.</summary>
[Trait("Level", "UI")]
public sealed class ProjectSwitcherTests
{
    private const string _longName = "a_very_long_project_name_that_no_menu_or_column_in_the_window_can_hold_in_full_at_its_size_however_wide_it_grows";

    private static RenderedShell At(int width, Action<Vault>? seed = null, string? secondVault = null)
    {
        var shell = new RenderedShell("keypaste-switcher-", seed ?? Three, secondVault: secondVault);
        shell.Window.Width = width;
        shell.Frame();
        shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        shell.Frame();
        return shell;
    }

    private static void Three(Vault vault)
    {
        ProjectVariables.Set(vault, "shop_api", "SHOP_KEY", "shop-value");
        ProjectVariables.Set(vault, "website", "SITE_KEY", "site-value");
    }

    private static void NoProject(Vault vault)
    {
        foreach (var entry in vault.ReadEntries().Where(entry => entry.Title != "github").ToList())
        {
            vault.RemoveEntry(new EntryName(entry.GroupPath, entry.Title));
        }
    }

    private static string? OpenIn(RenderedShell shell) => Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject?.Name;

    private static void Key(TopLevel window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);

        // A menu's window is gone once a key has closed it.
        if (window.PlatformImpl is not null)
        {
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
        }

        RenderedShell.Drain();
    }

    private static Button Name(RenderedShell shell) => shell.Named<Button>("ProjectMenu");

    private static MenuFlyout Menu(RenderedShell shell) => (MenuFlyout)Name(shell).Flyout!;

    private static List<MenuItem> Choices(MenuFlyout menu) => [.. Menus.Rows(menu).Where(item => item.Name == "ProjectChoice")];

    private static string? Words(MenuItem item) => AutomationProperties.GetName(item);

    private static void OpenByMouse(RenderedShell shell, string project)
    {
        shell.Tap(Name(shell));
        var menu = Menu(shell);
        Assert.True(menu.IsOpen, "a click on the name opened no menu");
        var row = Choices(menu).Single(item => Words(item) == project);
        WindowInput.Tap(TopLevel.GetTopLevel(row)!, row);
        shell.Settle();
        Assert.False(menu.IsOpen, "choosing a project left the menu open");
    }

    private static void OpenByKeyboard(RenderedShell shell, string project, PhysicalKey opens)
    {
        Assert.True(Name(shell).Focus(NavigationMethod.Tab));
        Key(shell.Window, opens);
        var menu = Menu(shell);
        Assert.True(menu.IsOpen, $"{opens} on the name opened no menu");
        var row = Choices(menu).Single(item => Words(item) == project);
        var drawn = TopLevel.GetTopLevel(row)!;

        for (var step = 0; step <= menu.Items.Count && !row.IsFocused; step++)
        {
            Key(drawn, PhysicalKey.ArrowDown);
        }

        Assert.True(row.IsFocused, $"the arrow keys never reached {project}");
        Key(drawn, PhysicalKey.Enter);
        shell.Settle();
        Assert.False(menu.IsOpen, "choosing a project left the menu open");
    }

    private static void EveryProjectOpensFromTheName(RenderedShell shell)
    {
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "ProjectTitle" && text.IsEffectivelyVisible);

        foreach (var project in new[] { "website", "billing", "shop_api" })
        {
            OpenByMouse(shell, project);
            Assert.Equal(project, OpenIn(shell));
            Assert.True(Name(shell).IsFocused, $"after opening {project} by mouse the keyboard is not on the name");
        }

        foreach (var (project, opens) in new[] { ("website", PhysicalKey.Enter), ("billing", PhysicalKey.Space), ("shop_api", PhysicalKey.Enter) })
        {
            OpenByKeyboard(shell, project, opens);
            Assert.Equal(project, OpenIn(shell));
            Assert.True(Name(shell).IsFocused, $"after opening {project} by keyboard the keyboard is not on the name");
        }
    }

    private static void EveryProjectOpensFromTheSidebar(RenderedShell shell)
    {
        Assert.Equal(OpenIn(shell), shell.Named<TextBlock>("ProjectTitle").Text);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ProjectMenu" && button.IsEffectivelyVisible);
        var nav = shell.Named<ListBox>("Nav");

        foreach (var project in new[] { "website", "billing", "shop_api" })
        {
            shell.Tap(nav.ContainerFromItem(shell.Shell.ProjectRowNamed(project)!)!);
            Assert.Equal(project, OpenIn(shell));
        }

        nav.ContainerFromItem(shell.Shell.ProjectRowNamed("billing")!)!.Focus(NavigationMethod.Directional);
        RenderedShell.Drain();

        foreach (var project in new[] { "shop_api", "website" })
        {
            Key(shell.Window, PhysicalKey.ArrowDown);
            Assert.Equal(project, OpenIn(shell));
        }
    }

    [Theory]
    [InlineData(720)]
    [InlineData(859)]
    [InlineData(860)]
    [InlineData(1000)]
    [InlineData(1099)]
    public Task Over_the_rail_every_project_opens_from_the_name_by_mouse_and_keyboard(int width) => HeadlessSession.On(() =>
    {
        using var shell = At(width);
        Assert.True(shell.Shell.ShowsRail);
        EveryProjectOpensFromTheName(shell);
    });

    [Theory]
    [InlineData(1100)]
    [InlineData(1280)]
    public Task Beside_the_sidebar_the_name_is_text_and_hiding_the_sidebar_makes_it_the_menu(int width) => HeadlessSession.On(() =>
    {
        using var shell = At(width);
        EveryProjectOpensFromTheSidebar(shell);

        shell.Commands.All.Single(command => command.Header == "Hide sidebar").Run();
        shell.Frame();
        EveryProjectOpensFromTheName(shell);

        shell.Commands.All.Single(command => command.Header == "Hide sidebar").Run();
        shell.Frame();
        EveryProjectOpensFromTheSidebar(shell);
    });

    [Theory]
    [InlineData(720)]
    [InlineData(1000)]
    public Task The_menu_lists_the_projects_under_their_heading_with_the_open_one_checked_then_New_project(int width) => HeadlessSession.On(() =>
    {
        using var shell = At(width);
        var (menu, _) = shell.OpenMenu("ProjectMenu");

        Assert.Equal("Projects", Assert.IsType<MenuItem>(menu.Items[0]).Header);
        Assert.False(((MenuItem)menu.Items[0]!).Focusable);
        var projects = Choices(menu);
        Assert.Equal([("billing", true), ("shop_api", false), ("website", false)], projects.Select(item => (Words(item)!, item.IsChecked)));
        Assert.All(projects, item => Assert.Equal("box", Assert.IsType<KpIcon>(item.Icon).Icon));

        // A name is drawn as it is, its underscore no access key, and only the open one draws the check.
        Assert.Equal(["billing", "shop_api", "website"], projects.Select(item => Assert.IsType<Grid>(item.Header).Children.OfType<TextBlock>().Single().Text));
        Assert.Equal([1, 0, 0], projects.Select(item => ((Grid)item.Header!).Children.OfType<KpIcon>().Count(icon => icon.Icon == "check" && icon.IsEffectivelyVisible)));
        Assert.Equal(["Chosen", null, null], projects.Select(AutomationProperties.GetItemStatus));

        Assert.IsType<Separator>(menu.Items[^2]);
        var add = Menus.Item(menu, "NewProject");
        Assert.Same(add, menu.Items[^1]);
        Assert.Equal("New project…", add.Header);
        Menus.Choose(menu, add);
        Assert.True(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).IsAdding);
        Assert.True(shell.Named<TextBox>("NewProjectName").IsFocused, "New project's name did not take the keyboard");
    });

    [Theory]
    [InlineData(859)]
    [InlineData(1000)]
    public Task Widening_the_window_hands_the_keyboard_to_the_projects_row(int narrow) => HeadlessSession.On(() =>
    {
        using var shell = At(narrow);
        Assert.True(Name(shell).Focus());

        shell.Window.Width = 1400;
        shell.Frame();
        shell.Settle();
        var row = shell.Named<ListBox>("Nav").ContainerFromItem(shell.Shell.SelectedSidebarRow!);
        Assert.True(row?.IsFocused, $"the name became text and left the keyboard on {shell.Window.FocusManager!.GetFocusedElement()?.GetType().Name ?? "nothing"}");
    });

    [Fact]
    public Task A_screen_reader_hears_the_project_and_its_menu_and_presses_it_open() => HeadlessSession.On(() =>
    {
        using var shell = At(1000);
        var peer = ControlAutomationPeer.CreatePeerForElement(Name(shell));

        Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
        Assert.Equal("billing, Projects menu", peer.GetName());
        Assert.IsAssignableFrom<Avalonia.Automation.Provider.IInvokeProvider>(peer).Invoke();
        RenderedShell.Drain();
        Assert.True(Menu(shell).IsOpen);
    });

    [Fact]
    public Task Escape_closes_the_menu_and_choosing_the_open_project_keeps_its_environment() => HeadlessSession.On(() =>
    {
        using var shell = At(1000, vault => ProjectVariables.Set(vault, "billing", "prod", "STRIPE_KEY", "live"));
        var project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        project.Table.ShowOnly("prod");
        RenderedShell.Drain();

        Assert.True(Name(shell).Focus(NavigationMethod.Tab));
        Key(shell.Window, PhysicalKey.Enter);
        Key(TopLevel.GetTopLevel(Choices(Menu(shell))[0])!, PhysicalKey.Escape);
        Assert.False(Menu(shell).IsOpen);
        Assert.True(Name(shell).IsFocused);

        OpenByMouse(shell, "billing");
        Assert.Same(project, ((EnvSetsViewModel)shell.Shell.Content!).OpenProject);
        Assert.Equal("prod", project.Table.Only);
    });

    [Theory]
    [InlineData(720)]
    [InlineData(1000)]
    public Task A_long_name_is_cut_inside_the_window_and_many_projects_scroll(int width) => HeadlessSession.On(() =>
    {
        using var shell = At(width, vault =>
        {
            ProjectVariables.Set(vault, _longName, "KEY", "value");

            for (var i = 0; i < 60; i++)
            {
                ProjectVariables.Set(vault, $"project-{i:00}", "KEY", "value");
            }
        });
        Assert.Equal(_longName, OpenIn(shell));
        var name = Name(shell);
        var title = name.GetVisualDescendants().OfType<TextBlock>().Single();
        Assert.All(title.TextLayout.TextLines, line => Assert.True(line.HasCollapsed, "a long name was not cut with an ellipsis"));
        Assert.Equal(_longName, ToolTip.GetTip(name));
        var chevron = name.GetVisualDescendants().OfType<KpIcon>().Single();
        Assert.True(chevron.TranslatePoint(new Point(chevron.Bounds.Width, 0), shell.Window)!.Value.X <= shell.Window.Bounds.Width);

        var (menu, _) = shell.OpenMenu("ProjectMenu");
        Assert.Equal(62, Choices(menu).Count);
        var box = Menus.Presenter(menu);
        Assert.True(box.Bounds.Width <= shell.Window.Bounds.Width, $"the menu is {box.Bounds.Width} wide");
        Assert.True(box.Bounds.Height <= shell.Window.Bounds.Height, $"the menu is {box.Bounds.Height} high");
        var scroller = box.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height, "sixty projects do not scroll");
        menu.Hide();
        RenderedShell.Drain();

        OpenByKeyboard(shell, "project-59", PhysicalKey.Enter);
        Assert.Equal("project-59", OpenIn(shell));
    });

    [Fact]
    public Task With_several_vaults_open_it_lists_only_the_vault_in_views_projects() => HeadlessSession.On(() =>
    {
        using var shell = At(1000, secondVault: "acme");
        var other = shell.Shell.VaultMenuRows[1].Vault.Session;
        ProjectVariables.Set(other.Unlocked!, "acme-only", "KEY", "value");
        other.Unlocked!.Save();
        var (menu, _) = shell.OpenMenu("ProjectMenu");
        Assert.Equal(["billing", "shop_api", "website"], Choices(menu).Select(Words));
        menu.Hide();

        shell.Shell.ShowVaultFromMenuCommand.Execute(shell.Shell.VaultMenuRows[1]);
        shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        shell.Frame();
        (menu, _) = shell.OpenMenu("ProjectMenu");
        Assert.Equal(["acme-only"], Choices(menu).Select(Words));
        menu.Hide();
    });

    /// <summary>A vault with no project keeps the drawn empty state, alone, and the rail's Projects goes to it.</summary>
    [Theory]
    [InlineData(720)]
    [InlineData(1000)]
    [InlineData(1280)]
    public Task With_no_project_the_empty_state_shows_alone(int width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-switcher-none-", NoProject);
        shell.Window.Width = width;
        shell.Frame();

        if (width < 1100)
        {
            var rail = shell.Named<ListBox>("RailNav");
            shell.Tap(rail.ContainerFromItem(shell.Shell.Place(ItemPlace.Environments))!);
        }
        else
        {
            shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        }

        shell.Frame();
        Assert.True(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).IsEmpty);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<ProjectView>(), project => project.IsEffectivelyVisible);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ProjectMenu" && button.IsEffectivelyVisible);
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<EmptyState>(), empty => empty.IsEffectivelyVisible);
    });

    [Fact]
    public Task A_draft_is_asked_about_before_another_project_opens() => HeadlessSession.On(() =>
    {
        using var shell = At(1000);
        var project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        project.Table.AddKey("HALF_TYPED");
        RenderedShell.Drain();

        OpenByMouse(shell, "website");
        Assert.True(shell.Shell.HasDiscardPrompt, "the menu left a draft without asking");
        shell.Shell.KeepDraftCommand.Press();
        RenderedShell.Drain();
        Assert.Equal("billing", OpenIn(shell));
        Assert.Equal("HALF_TYPED", project.Table.NewKey?.Name);
    });
}
