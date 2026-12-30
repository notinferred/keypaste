using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Search;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// The title bar's New adds an item, a project, a folder or an import, and its menu is the File menu's own commands; the sidebar's heading names the
/// vault in view and its menu switches vaults, creates one or opens a KeePass file.
/// </summary>
[Trait("Level", "UI")]
public sealed class SidebarAddTests
{
    private const string _newName = "NewButton";

    private const string _lockName = "LockButton";

    [Fact]
    // New's menu lists the kinds themselves (310): choosing one opens new item as that kind, with no grid of templates between.
    public Task New_in_the_title_bar_opens_new_items_templates() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sidebar-new-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        Assert.Equal(Strings.NewLabel, AutomationProperties.GetName(shell.Named<Button>(_newName)));

        var (menu, _) = shell.OpenMenu(_newName);
        Menus.Choose(menu, menu.Items.OfType<MenuItem>().First(row => row.IsVisible && Equals(row.CommandParameter, ItemTemplate.Note)));
        RenderedShell.Drain();

        var form = Assert.IsType<EntriesViewModel>(shell.Shell.Content).NewItem;
        Assert.Equal(ItemTemplate.Note, form?.Template);
    });

    /// <summary>The search keeps to the window's centre as the window narrows to the breakpoints, giving up width to Generate, New and Lock.</summary>
    [Theory]
    [InlineData(1280, true)]
    [InlineData(1100, true)]
    [InlineData(860, false)]
    public Task The_search_stays_centred_on_the_window_as_it_narrows(int width, bool isWhole) => HeadlessSession.On(() =>
    {
        var was = DrawnSystem.Current;
        DrawnSystem.Current = DesktopSystem.MacOS;

        try
        {
            using var shell = new RenderedShell("keypaste-title-bar-narrow-");
            shell.Window.Width = width;
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
            shell.Frame();

            var field = shell.Named<SearchField>("TitleSearch");
            var left = field.TranslatePoint(default, shell.Window)!.Value.X;
            Assert.InRange(field.Bounds.Width, isWhole ? WindowChrome.SearchWidth - 0.5 : 300, WindowChrome.SearchWidth + 0.5);
            Assert.Equal(!isWhole, field.Bounds.Width < WindowChrome.SearchWidth - 0.5);
            Assert.Equal(width / 2.0, left + (field.Bounds.Width / 2), 0.5);
        }
        finally
        {
            DrawnSystem.Current = was;
        }
    });

    /// <summary>New and Lock sit at the title bar's right on macOS and its left elsewhere, the search at the window's centre between them.</summary>
    [Fact]
    public Task The_title_bar_holds_New_and_Lock_beside_the_centred_search() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-title-bar-");
        shell.Window.Width = 1280;
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();

        double Left(Control control) => control.TranslatePoint(default, shell.Window)!.Value.X;
        var search = shell.Named<SearchBarView>("SearchBar");
        var middle = Left(search) + (search.Bounds.Width / 2);
        Assert.Equal(WindowChrome.SearchWidth + (2 * WindowChrome.SearchRingInset), search.Bounds.Width, 0.5);
        Assert.Equal(640, middle, 0.5);

        var newButton = shell.Named<Button>(_newName);
        var lockButton = shell.Named<Button>(_lockName);
        Assert.True(newButton.IsEffectivelyVisible && lockButton.IsEffectivelyVisible);
        Assert.True(Left(newButton) < Left(lockButton), "New comes before Lock");
        Assert.True(WindowChrome.ActionsAtStart ? Left(lockButton) < Left(search) : Left(newButton) > Left(search) + search.Bounds.Width);
        Assert.Equal(["primary"], newButton.Classes.Where(name => !name.StartsWith(':')));
        Assert.DoesNotContain("primary", lockButton.Classes);
        Assert.Equal(Strings.NewLabel, AutomationProperties.GetName(newButton));
        Assert.Equal(Strings.LockNow, AutomationProperties.GetName(lockButton));
        Assert.Equal(30, newButton.Bounds.Height);
        Assert.Equal(new Thickness(12, 0), newButton.Padding);
        Assert.Equal(7, Assert.IsType<StackPanel>(newButton.Content).Spacing);
        Assert.Equal(new Size(30, 30), lockButton.Bounds.Size);
        var icon = Assert.IsType<KpIcon>(lockButton.Content);
        Assert.Equal("lock", icon.Icon);
        Assert.True(icon.TryFindResource("KpMuted", icon.ActualThemeVariant, out var muted));
        Assert.Equal(((ISolidColorBrush)muted!).Color, ((ISolidColorBrush)icon.Foreground!).Color);
        Assert.Equal(WindowChrome.TitleBarHeight, shell.Named<Border>("TitleBar").Bounds.Height);

        shell.Hover(lockButton);
        Assert.True(icon.TryFindResource("KpInk", icon.ActualThemeVariant, out var ink));
        Assert.Equal(((ISolidColorBrush)ink!).Color, ((ISolidColorBrush)icon.Foreground!).Color);
        shell.Tap(lockButton);
        RenderedShell.Drain();
        Assert.False(shell.Session.IsUnlocked);
    });

    /// <summary>On Windows and Linux New and Lock move to the title bar's left, and the ≡ app menu sits just before the window controls, or at the bar's end on a Linux desktop that draws them in a title bar of its own.</summary>
    [Theory]
    [InlineData("Windows", true)]
    [InlineData("Linux", true)]
    [InlineData("Linux", false)]
    public Task On_Windows_and_Linux_New_and_Lock_sit_at_the_left_and_the_app_menu_before_the_window_controls(string drawnAs, bool inOwnTitleBar) => HeadlessSession.On(() =>
    {
        var system = Enum.Parse<DesktopSystem>(drawnAs);
        var was = DrawnSystem.Current;
        DrawnSystem.Current = system;

        try
        {
            using var shell = new RenderedShell("keypaste-title-bar-system-");
            shell.Window.UseMenuButton(new MenuFlyout());
            DrawnDecorations.SayInOwnTitleBar(shell.Window, inOwnTitleBar);
            var (controls, controlsAt200) = inOwnTitleBar ? (WindowChrome.CaptionButtonsWidthFor(system) + 4, WindowChrome.CaptionButtonsWidthFor(system) + 8) : (WindowChrome.BarPad, WindowChrome.BarPad * 2);
            shell.Window.Width = 1280;
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
            shell.Frame();

            double Left(Control control) => control.TranslatePoint(default, shell.Window)!.Value.X;
            var search = shell.Named<SearchBarView>("SearchBar");
            var newButton = shell.Named<Button>(_newName);
            var lockButton = shell.Named<Button>(_lockName);
            var generate = shell.Named<Button>("GenerateButton");
            Assert.Equal(WindowChrome.BarPad, Left(generate), 0.5);
            Assert.True(Left(generate) < Left(newButton), "Generate comes before New");
            Assert.True(Left(newButton) < Left(lockButton) && Left(lockButton) + lockButton.Bounds.Width < Left(search), "New and Lock are not at the bar's left");
            Assert.Equal(640, Left(search) + (search.Bounds.Width / 2), 0.5);

            var menu = shell.Window.FindControl<Button>("MenuButton")!;
            Assert.True(menu.IsEffectivelyVisible);
            Assert.Equal(1280 - controls, Left(menu) + menu.Bounds.Width, 0.5);

            // At the largest text size the window controls keep their width, so the menu still sits just before them, clear of the search.
            InterfaceZoom.Set(200);
            shell.Window.Width = shell.Window.MinWidth;
            RenderedShell.Drain();
            shell.Frame();
            double Right(Control control) => control.TranslatePoint(new Point(control.Bounds.Width, 0), shell.Window)!.Value.X;
            Assert.Equal(shell.Window.ClientSize.Width - controlsAt200, Right(menu), 0.5);
            Assert.True(Right(search) <= Left(menu), $"the search ends at {Right(search)}, over the menu at {Left(menu)}");
        }
        finally
        {
            InterfaceZoom.ActualSize();
            DrawnSystem.Current = was;
        }
    });

    /// <summary>Generate says its word while there is room and keeps its icon once the list and the item stack, always under its whole name.</summary>
    [Fact]
    public Task Generate_shrinks_to_its_icon_in_a_narrow_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-title-bar-generate-");
        shell.Window.Width = 1280;
        shell.Settle();
        var generate = shell.Named<Button>("GenerateButton");
        var word = generate.GetVisualDescendants().OfType<TextBlock>().Single();
        Assert.Equal((Strings.Generate, true), (word.Text, word.IsEffectivelyVisible));
        Assert.StartsWith(Strings.GeneratePassword, (string)ToolTip.GetTip(generate)!, StringComparison.Ordinal);

        shell.Window.Width = WindowChrome.StackBelow - 1;
        shell.Settle();
        Assert.False(word.IsEffectivelyVisible);
        Assert.Equal(new Size(30, 30), generate.Bounds.Size);
        Assert.Equal(Strings.GeneratePassword, AutomationProperties.GetName(generate));
    });

    [Fact]
    public Task Over_Projects_New_starts_a_project_from_its_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-projects-");
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);

        var (menu, _) = shell.OpenMenu(_newName);
        var visible = menu.Items.OfType<MenuItem>().Where(row => row.IsVisible).ToList();
        Assert.Contains(visible, row => row.Name == "NewProject");
        Menus.Choose(menu, Menus.Item(menu, "NewProject"));
        RenderedShell.Drain();
        Assert.True(projects.IsAdding, "Project… should open the new project's form");
        projects.CancelAddCommand.Execute(null);
        RenderedShell.Drain();

        var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        shell.Window.KeyPressQwerty(PhysicalKey.N, command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.N, command);
        RenderedShell.Drain();
        Assert.True(menu.IsOpen, "⌘N over Projects should open New's menu");
        Assert.Same(projects, shell.Shell.Content);
        Assert.False(projects.IsAdding);
    });

    /// <summary>What the removed toolbar held stays in reach: New's Project…, Folder… and Import… and the title bar's Generate, each the File menu's own command.</summary>
    [Fact]
    public Task News_menu_holds_project_folder_import_and_the_generator() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-rest-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        var (menu, _) = shell.OpenMenu(_newName);
        Assert.Same(shell.Shell.NewProjectCommand, Menus.Item(menu, "NewProject").Command);
        Assert.Same(shell.Shell.ImportCommand, Menus.Item(menu, "Import").Command);
        Menus.Choose(menu, Menus.Item(menu, "NewFolder"));
        RenderedShell.Drain();
        Assert.True(shell.Shell.HasFolderPrompt);
        shell.Shell.FolderPrompt!.CancelCommand.Execute(null);
        RenderedShell.Drain();

        shell.Tap(shell.Named<Button>("GenerateButton"));
        RenderedShell.Drain();
        Assert.True(shell.Shell.HasGenerator);
    });

    [Fact]
    public Task The_vault_menu_on_the_heading_switches_vaults_and_creates_or_opens_one_as_the_file_menu_does() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-vault-menu-", secondVault: "acme");
        var heading = shell.Named<Button>("VaultHeading");
        Assert.Equal(Strings.VaultMenu, AutomationProperties.GetName(heading));
        Assert.Equal(shell.Shell.VaultInView.Title, heading.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "VaultTitle").Text);

        var (menu, _) = shell.OpenMenu("VaultHeading");
        var vaults = menu.Items.OfType<MenuItem>().Where(item => item.Name == "VaultChoice").ToList();
        Assert.Equal(2, vaults.Count);
        Assert.Same(vaults[0], menu.Items[0]);
        Assert.All(vaults, item => Assert.Equal("unlocked", Assert.IsType<Grid>(item.Header).Children.OfType<TextBlock>().Last().Text));
        Assert.NotNull(vaults[0].Icon);
        Assert.Null(vaults[1].Icon);
        Assert.Same(shell.Shell.CreateVaultCommand, Menus.Item(menu, "CreateVault").Command);
        Assert.Same(shell.Shell.OpenVaultCommand, Menus.Item(menu, "OpenVault").Command);

        Menus.Choose(menu, vaults[1]);
        RenderedShell.Drain();
        Assert.Equal("acme", shell.Shell.VaultHeading.Title);
        Assert.Equal("acme", heading.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "VaultTitle").Text);

        // Whichever vault is in view, the menu opens with its row alone lit, and near the name it hangs from.
        (menu, var drawn) = shell.OpenMenu("VaultHeading");
        vaults = [.. menu.Items.OfType<MenuItem>().Where(item => item.Name == "VaultChoice")];
        Assert.Equal([false, true], vaults.Select(item => item.IsFocused));
        Assert.Equal([false, true], vaults.Select(item => item.IsSelected));
        var name = heading.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "VaultTitle");
        var gap = Menus.Presenter(menu).PointToScreen(default).Y - name.PointToScreen(new Point(0, name.Bounds.Height)).Y;
        Assert.InRange(gap, -6, 6);
        menu.Hide();
        RenderedShell.Drain();

        var file = shell.Commands.Menus.Single(group => group.Header == Strings.FileMenu).Entries.OfType<AppCommand>();
        Assert.Contains(file, command => command.Header == Strings.AddVaultLabel);
    });

    [Fact]
    public Task The_file_menu_holds_new_project_new_folder_and_both_imports() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sidebar-import-");
        var file = shell.Commands.Menus.Single(group => group.Header == Strings.FileMenu).Entries.OfType<AppCommand>().ToList();

        Assert.Contains(file, command => command.Header == Strings.ImportFromAnotherAppLabel);
        Assert.Contains(file, command => command.Header == Strings.ImportEnvLabel);
        Assert.Contains(file, command => command.Header == Strings.NewFolderLabel);
        Assert.Contains(shell.Commands.NewProject, file);
    });

    /// <summary>Share acts on one item, so it is a button in the open item's header, beside the star, and never in the sidebar.</summary>
    [Fact]
    public Task Share_is_in_the_open_items_header_and_not_the_sidebar() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-header-share-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var sidebar = shell.Named<Border>("Sidebar");
        Assert.DoesNotContain(
            sidebar.GetVisualDescendants().OfType<Control>(),
            control => Equals(ToolTip.GetTip(control), Strings.Share) || control is MenuItem { Header: var header } && Equals(header, Strings.Share));

        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();

        // The header's buttons at the pane's top right: Edit, Share, the star, then ⋯.
        double X(string name) => shell.Named<Button>(name).TranslatePoint(default, shell.Window)!.Value.X;
        Assert.True(X("EditItem") < X("ShareItem") && X("ShareItem") < X("FavoriteItem") && X("FavoriteItem") < X("EntryMenu"));

        var share = shell.Named<Button>("ShareItem");
        Assert.Equal(Strings.Share, ToolTip.GetTip(share));
        shell.Tap(share);
        RenderedShell.Drain();

        Assert.True(shell.Shell.HasShare);
    });

    /// <summary>
    /// The + beside Projects' label opens New project in the item pane, named for a reader; its name takes the keyboard, no project is chosen in
    /// the sidebar, and each start says its words to a reader, waiting while no name is typed; Blank, from the keyboard, lists the new project.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_plus_beside_Projects_opens_New_project_with_its_name_holding_the_keyboard(bool blank) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sidebar-new-project-", vault => ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", "dev-db"));
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var plus = shell.Named<Button>("NewProjectButton");
        Assert.Equal(Strings.NewProject, AutomationProperties.GetName(plus));
        var projectsLabel = plus.FindAncestorOfType<ListBoxItem>()!.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == Strings.Projects);
        double Middle(Control part) => part.TranslatePoint(new Point(0, part.Bounds.Height / 2), shell.Window)!.Value.Y;
        Assert.Equal(Middle(projectsLabel), Middle(plus), 1.0);

        WindowInput.Press(shell.Window, plus);
        WindowInput.Release(shell.Window, plus);

        var projects = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        Assert.True(projects.IsAdding);
        Assert.Null(shell.Shell.SelectedSidebarRow);
        var name = shell.Named<TextBox>("NewProjectName");
        Assert.True(name.IsFocused);
        Assert.Equal(Strings.ProjectName, AutomationProperties.GetName(name));

        Button[] starts = [shell.Named<Button>("StartBlank"), shell.Named<Button>("StartDotEnv"), shell.Named<Button>("StartFolder")];
        Assert.Equal([Strings.StartBlank, Strings.StartDotEnv, Strings.StartFolder], starts.Select(AutomationProperties.GetName));
        Assert.All(starts, button =>
        {
            Assert.False(button.IsEffectivelyEnabled);
            var face = button.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");
            Assert.Equal(0, face.BoxShadow.Count);
        });

        WindowInput.Type(shell.Window, "billing-api");
        Assert.True(shell.Named<Button>("StartBlank").IsEffectivelyEnabled);

        // Tab leaves the name for Cancel, then the starts in their order; the folder start needs a file picker, which this window has none of.
        List<string?> walked = [];
        for (var i = 0; i < 3; i++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            RenderedShell.Drain();
            walked.Add((TopLevel.GetTopLevel(name)!.FocusManager!.GetFocusedElement() as Control)?.Name);
        }

        Assert.Equal(["CancelNewProject", "StartBlank", "StartDotEnv"], walked);

        // The last Tab landed on Paste. Shift+Tab takes it back to Blank.
        if (blank)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
            RenderedShell.Drain();
            Assert.True(shell.Named<Button>("StartBlank").IsFocused);
        }

        shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Equal("billing-api", projects.OpenProject?.Name);
        Assert.True(projects.OpenProject!.Table.IsEmpty);
        Assert.Equal(new Keypaste.Desktop.ViewModels.Shell.ProjectRow(shell.Shell.VaultInView, "billing-api"), shell.Shell.SelectedSidebarRow);
        Assert.Equal("billing-api", shell.Shell.SelectedSidebarRow?.ToString());
    });
}
