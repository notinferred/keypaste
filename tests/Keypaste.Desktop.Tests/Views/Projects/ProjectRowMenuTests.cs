using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A project's sidebar row offers what the ⋯ beside its title does, and acts on that row's project, whichever is in view.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ProjectRowMenuTests
{
    private const string _siteValue = "made-up-site-value";

    [Fact]
    public Task It_offers_what_the_title_does_and_opens_nothing_by_itself() => HeadlessSession.On(() =>
    {
        using var shell = Two();
        shell.OpenProject();

        var (more, _) = shell.OpenMenu("ProjectMore");
        var title = more.Items.OfType<Control>().Select(Looks).ToList();
        more.Hide();
        RenderedShell.Drain();

        var menu = RightClick(shell, "website");
        Assert.Equal(title, menu.Items.OfType<Control>().Select(Looks));
        Assert.Equal(["dev", "prod"], Item(menu, "Copy as .env").Items.OfType<MenuItem>().Select(item => item.Header));
        Assert.All(menu.Items.OfType<MenuItem>(), item => Assert.True(item.IsEffectivelyEnabled, $"{item.Header} is off"));
        Assert.Equal("billing", InView(shell)?.Name);

        menu.Hide();
        WindowInput.Tap(shell.Window, RowOf(shell, "website"));
        shell.Settle();
        Assert.Equal("website", InView(shell)?.Name);
    });

    /// <summary>From the keyboard, on a row whose project isn't open: the name is typed in that row, and only that project is renamed.</summary>
    [Theory]
    [InlineData(PhysicalKey.F10, RawInputModifiers.Shift)]
    [InlineData(PhysicalKey.ContextMenu, RawInputModifiers.None)]
    public Task Rename_from_the_keyboard_renames_the_rows_project(PhysicalKey key, RawInputModifiers modifiers) => HeadlessSession.On(() =>
    {
        using var shell = Two();
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        var menu = FromTheKeyboard(shell, "website", key, modifiers);
        Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Menus.Choose(menu, Item(menu, "Rename project…"));
        shell.Settle();

        Assert.True(InView(shell) is { Name: "website", IsRenaming: true });
        var box = shell.Named<TextBox>("RenameTo");
        Assert.True(box.IsFocused, "the name to type didn't take the keyboard");
        Assert.NotNull(box.FindAncestorOfType<ListBoxItem>());

        box.SelectAll();
        WindowInput.Type(shell.Window, "homepage");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal(["billing", "homepage"], Names(shell.Session));
    });

    [Fact]
    public Task Delete_asks_about_the_rows_project() => HeadlessSession.On(async () =>
    {
        using var shell = Two();
        shell.OpenProject();

        var menu = RightClick(shell, "website");
        Menus.Choose(menu, Item(menu, "Delete project…"));
        shell.Settle();

        Assert.Equal(UseText.DeleteEnvironment("website"), InView(shell)?.Removal?.Question);
        Assert.Equal(["billing", "website"], Names(shell.Session));
        await InView(shell)!.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();
        Assert.Equal(["billing"], Names(shell.Session));
    });

    /// <summary>Copy as .env copies the row's project, and asks first for a protected environment, as the title's does.</summary>
    [Fact]
    public Task Copy_copies_the_rows_project_and_asks_first_for_a_protected_environment() => HeadlessSession.On(() =>
    {
        using var shell = Two();
        shell.OpenProject();

        var menu = RightClick(shell, "website");
        Menus.Choose(menu, Item(menu, "Copy as .env").Items.OfType<MenuItem>().Single(item => Equals(item.Header, "dev")));
        shell.Settle();
        var copied = shell.Clipboard.Content;
        Assert.Contains(_siteValue, copied, StringComparison.Ordinal);
        Assert.DoesNotContain(RenderedShell.EnvValue, copied, StringComparison.Ordinal);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);

        menu = RightClick(shell, "website");
        Menus.Choose(menu, Item(menu, "Copy as .env").Items.OfType<MenuItem>().Single(item => Equals(item.Header, "prod")));
        shell.Settle();
        Assert.True(shell.Named<WindowSheet>("CopySheet").IsOpen, "Copy as .env on prod asked nothing");
        Assert.Equal(copied, shell.Clipboard.Content);
    });

    /// <summary>Work not saved in the project in view is asked about before the row's opens, and staying leaves both as they were.</summary>
    [Fact]
    public Task Unsaved_work_in_the_project_in_view_is_asked_about_first() => HeadlessSession.On(() =>
    {
        using var shell = Two();
        var billing = shell.OpenProject();
        billing.Table.Type("STRIPE_KEY", "dev", "made-up-unsaved");
        Assert.True(billing.Table.HasChanges);

        var menu = RightClick(shell, "website");
        Assert.False(shell.Shell.HasDiscardPrompt);
        Menus.Choose(menu, Item(menu, "Delete project…"));
        shell.Settle();
        Assert.True(shell.Shell.HasDiscardPrompt);

        shell.Shell.KeepDraftCommand.Press();
        shell.Settle();
        Assert.Same(billing, InView(shell));
        Assert.True(billing.Table.HasChanges);
        Assert.Null(billing.Removal);
    });

    /// <summary>A New project form left empty gives way to what the menu asks; one with a name typed is asked about first, and stays when kept.</summary>
    [Theory]
    [InlineData("Rename project…", "")]
    [InlineData("Delete project…", "")]
    [InlineData("Copy as .env", "")]
    [InlineData("Delete project…", "half-typed")]
    public Task An_open_New_project_form_does_not_swallow_the_choice(string action, string typed) => HeadlessSession.On(() =>
    {
        using var shell = Two();
        shell.OpenProject();
        var projects = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        projects.BeginAddCommand.Press();
        projects.NewProject = typed;
        shell.Settle();

        var menu = RightClick(shell, "website");
        var item = Item(menu, action);
        Menus.Choose(menu, item.Items.OfType<MenuItem>().FirstOrDefault() ?? item);
        shell.Settle();

        if (typed.Length > 0)
        {
            Assert.True(shell.Shell.HasDiscardPrompt);
            shell.Shell.KeepDraftCommand.Press();
            shell.Settle();
            Assert.Equal((true, typed), (projects.IsAdding, projects.NewProject));
            return;
        }

        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.True(shell.Shell.Content is EnvSetsViewModel { ShowsProject: true, IsAdding: false });
        Assert.Equal("website", InView(shell)?.Name);
        Assert.Equal(action == "Rename project…", InView(shell)!.IsRenaming);
        Assert.Equal(action == "Delete project…", InView(shell)!.Removal is not null);
        Assert.Equal(action == "Copy as .env", shell.Clipboard.Content?.Contains(_siteValue, StringComparison.Ordinal) == true);
    });

    /// <summary>A menu open on screen as its vault locks goes, and the environments it named with it.</summary>
    [Fact]
    public Task A_menu_on_screen_goes_as_its_vault_locks() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        shell.Window.Width = 1400;
        shell.Settle();
        var menu = RightClick(shell, "shop");
        var copy = Item(menu, "Copy as .env");
        copy.Open();
        RenderedShell.Drain();
        Assert.Equal(["dev"], copy.Items.OfType<MenuItem>().Select(item => item.Header));

        shell.Shell.Vaults!.LockAlone(acme);
        shell.Clock.Advance(TimeSpan.FromSeconds(1));
        shell.Settle();
        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen, "the menu of a locked vault's project is still on screen");

        // A click already on its way as the menu went gives nothing either.
        copy.Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        shell.Settle();
        Assert.Null(shell.Clipboard.Content);
        return Task.CompletedTask;
    });

    /// <summary>With two vaults holding a project of one name, the row's own vault's is the one acted on.</summary>
    [Fact]
    public Task With_two_vaults_it_acts_in_the_rows_vault() => ImportWithTwoVaultsTests.WithAcmeInView(async (shell, acme, _) =>
    {
        shell.Window.Width = 1400;
        shell.Settle();
        var menu = RightClick(shell, "billing");
        Menus.Choose(menu, Item(menu, "Delete project…"));
        shell.Settle();
        await InView(shell)!.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.Equal(["shop"], Names(acme.Session));
        Assert.Equal(["billing"], Names(shell.Session));
    });

    /// <summary>A menu still open as its vault locks does nothing: not in that vault, nor to the other's project of the same name.</summary>
    [Fact]
    public Task A_menu_left_open_past_a_lock_acts_on_nothing() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        shell.Window.Width = 1400;
        shell.Settle();
        var row = shell.Shell.ProjectRowNamed("billing");
        var commands = shell.Commands.ContextMenu(row)!;
        var actions = commands.OfType<AppCommand>().Concat(commands.OfType<AppSubmenu>().SelectMany(menu => menu.Entries()).OfType<AppCommand>()).ToList();
        Assert.Equal(3, actions.Count);
        Assert.All(actions, action => Assert.True(action.CanRun(), action.Header));

        shell.Shell.Vaults!.LockAlone(acme);
        shell.Shell.CountWhenAVaultChanged();
        shell.Shell.ShowVaultOf(shell.Session);
        shell.Settle();
        var before = shell.Shell.Content;

        Assert.Empty(commands.OfType<AppSubmenu>().Single().Entries());
        Assert.All(actions, action =>
        {
            Assert.False(action.CanRun(), action.Header);
            action.Run();
        });
        shell.Settle();
        Assert.Same(before, shell.Shell.Content);
        Assert.Null(shell.Clipboard.Content);
        Assert.Equal(["billing"], Names(shell.Session));
        return Task.CompletedTask;
    });

    private static RenderedShell Two()
    {
        var shell = new RenderedShell("keypaste-project-row-", vault =>
        {
            new EnvStore(vault).Set("website", "dev", "SITE_KEY", _siteValue);
            new EnvStore(vault).Set("website", "prod", "SITE_KEY", "made-up-prod");
        });
        shell.Window.Width = 1400;
        shell.Settle();
        return shell;
    }

    private static EnvProjectViewModel? InView(RenderedShell shell) => (shell.Shell.Content as EnvSetsViewModel)?.OpenProject;

    private static IReadOnlyList<string> Names(AppVaultSession session) => session.Read(vault => ProjectCatalog.Read(vault).Names, []);

    private static (string? Header, string? Icon, bool Danger) Looks(Control entry) =>
        entry is MenuItem item ? (item.Header as string, (item.Icon as KpIcon)?.Icon, item.Classes.Contains("danger")) : ("-", null, false);

    private static MenuItem Item(MenuFlyout menu, string header) => menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

    private static Control RowOf(RenderedShell shell, string project)
    {
        var nav = shell.Named<ListBox>("Nav");
        var row = shell.Shell.SidebarRows.OfType<Keypaste.Desktop.ViewModels.Shell.ProjectRow>().Single(each => each.Name == project);
        nav.ScrollIntoView(row);
        RenderedShell.Drain();
        return Assert.IsAssignableFrom<Control>(nav.ContainerFromItem(row));
    }

    private static MenuFlyout RightClick(RenderedShell shell, string project)
    {
        var row = RowOf(shell, project);
        var centre = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(centre, MouseButton.Right);
        shell.Window.MouseUp(centre, MouseButton.Right);
        RenderedShell.Drain();
        return Opened(row);
    }

    private static MenuFlyout FromTheKeyboard(RenderedShell shell, string project, PhysicalKey key, RawInputModifiers modifiers)
    {
        var row = RowOf(shell, project);
        row.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
        return Opened(row);
    }

    private static MenuFlyout Opened(Control row)
    {
        var menu = row.GetSelfAndVisualAncestors().Concat(row.GetVisualDescendants()).OfType<Control>().Select(FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>().FirstOrDefault(menu => menu.IsOpen);
        Assert.NotNull(menu);
        return menu;
    }
}
