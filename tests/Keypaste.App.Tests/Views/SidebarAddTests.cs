using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.App.Controls;
using Keypaste.App.Navigation;
using Keypaste.App.Resources;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Xunit;

namespace Keypaste.App.Tests.Views;

/// <summary>Items' toolbar adds items, New item ▾ being the one add control, and acts on the open item; the sidebar adds vaults with Add vault… at its foot; each is the menus' own command.</summary>
[Trait("Level", "UI")]
public sealed class SidebarAddTests
{
    [Fact]
    public Task New_item_in_the_toolbar_opens_new_items_templates() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sidebar-new-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        Assert.Equal(Strings.NewItem, Avalonia.Automation.AutomationProperties.GetName(shell.Named<Button>("NewItemButton")));

        var (menu, _) = shell.OpenMenu("NewItemMenuButton");
        Menus.Choose(menu, Menus.Item(menu, "MoreTemplates"));
        RenderedShell.Drain();

        Assert.True(Assert.IsType<EntriesViewModel>(shell.Shell.Content).NewItem?.IsChoosingTemplate);
    });

    [Fact]
    public Task The_toolbar_reads_as_Outlooks_over_Items_alone_and_acts_on_the_open_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toolbar-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();

        string[] order = ["NewItemButton", "NewItemMenuButton", "DeleteButton", "MoveToFolderButton", "FavoriteButton", "ShareButton", "GenerateButton", "ToolbarLock", "ToolbarMore"];
        var lefts = order.Select(name => shell.Named<Button>(name).TranslatePoint(default, shell.Window)!.Value.X).ToList();
        Assert.Equal(lefts.Order(), lefts);
        Assert.DoesNotContain(shell.Named<Border>("Sidebar").GetVisualDescendants().OfType<Button>(), button => button.Name == "NewItemButton");
        Assert.All(order, name => Assert.DoesNotContain("primary", shell.Named<Button>(name).Classes));

        // With nothing open, what acts on an item waits for one.
        Assert.False(shell.Named<Button>("DeleteButton").IsEffectivelyEnabled);
        Assert.False(shell.Named<Button>("MoveToFolderButton").IsEffectivelyEnabled);
        Assert.False(shell.Named<Button>("FavoriteButton").IsEffectivelyEnabled);
        Assert.False(shell.Named<Button>("ShareButton").IsEffectivelyEnabled);

        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        Assert.True(shell.Named<Button>("DeleteButton").IsEffectivelyEnabled);
        Assert.True(shell.Named<Button>("MoveToFolderButton").IsEffectivelyEnabled);
        shell.Tap(shell.Named<Button>("FavoriteButton"));
        RenderedShell.Drain();
        Assert.True(entries.Detail!.IsFavorite);

        shell.Show<AgentActivityViewModel>(DestinationKind.AgentActivity);
        Assert.False(shell.Named<Border>("Toolbar").IsEffectivelyVisible);
        shell.Show<TrashViewModel>(DestinationKind.Trash);
        Assert.False(shell.Named<Border>("Toolbar").IsEffectivelyVisible);
    });

    [Fact]
    public Task A_toolbar_without_room_for_its_labels_drops_them_and_keeps_every_action_in_reach() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toolbar-narrow-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var toolbar = shell.Named<ToolbarPanel>("ToolbarActions");

        // Whatever the platform's fonts make of the labels, the narrowest window never cuts a button off.
        shell.Window.Width = WindowChrome.MinimumWidth;
        RenderedShell.Drain();
        AssertEveryButtonInside(toolbar, "the narrowest window");

        // Given ample width, it shows its labels.
        shell.Window.Width = 1600;
        RenderedShell.Drain();
        Assert.DoesNotContain("icons-only", toolbar.Classes);

        // A longer language wants more room than there is.
        toolbar.MaxWidth = 320;
        RenderedShell.Drain();
        Assert.Contains("icons-only", toolbar.Classes);
        AssertEveryButtonInside(toolbar, "320 wide");
        Assert.All(toolbar.Children.OfType<Button>(), button => Assert.False(string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(button))));

        toolbar.MaxWidth = double.PositiveInfinity;
        shell.Window.Width = WindowChrome.DefaultWidth;
        RenderedShell.Drain();
        Assert.DoesNotContain("icons-only", toolbar.Classes);
    });

    private static void AssertEveryButtonInside(ToolbarPanel toolbar, string at) =>
        Assert.All(toolbar.Children.OfType<Button>(), button =>
        {
            var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), toolbar)!.Value.X;
            Assert.True(right <= toolbar.Bounds.Width + 0.5, $"{button.Name} ends at {right} of {toolbar.Bounds.Width} at {at}");
        });

    [Fact]
    public Task A_press_on_the_accounts_heading_chooses_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sidebar-heading-press-", secondVault: "acme");
        var chosen = shell.Shell.SelectedSidebarRow;
        var heading = shell.Window.GetVisualDescendants().OfType<ListBoxItem>().First(item => item.DataContext is AccountRow);

        shell.Tap(heading.GetVisualDescendants().OfType<TextBlock>().First());
        RenderedShell.Drain();

        Assert.Equal(chosen, shell.Shell.SelectedSidebarRow);
        Assert.False(heading.Focusable);
    });

    [Fact]
    public Task Add_vault_at_the_sidebars_foot_opens_or_creates_a_vault_as_the_file_menu_adds_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sidebar-add-vault-");
        var add = shell.Named<Button>("AddVault");
        Assert.Equal(Strings.AddVaultLabel, Avalonia.Automation.AutomationProperties.GetName(add));
        Assert.True(add.IsEffectivelyVisible);

        shell.Tap(add);
        RenderedShell.Drain();

        var menu = Assert.IsType<MenuFlyout>(add.Flyout);
        Assert.Equal([Strings.OpenAVault, Strings.CreateAVault], menu.Items.OfType<MenuItem>().Select(item => item.Header));
        Assert.Same(shell.Shell.OpenVaultCommand, menu.Items.OfType<MenuItem>().First().Command);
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

    [Fact]
    public Task Share_is_in_the_open_items_toolbar_and_not_the_sidebar() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-header-share-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var sidebar = shell.Named<Border>("Sidebar");
        Assert.DoesNotContain(
            sidebar.GetVisualDescendants().OfType<Control>(),
            control => Equals(ToolTip.GetTip(control), Strings.Share) || control is MenuItem { Header: var header } && Equals(header, Strings.Share));

        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();

        // As Passwords' toolbar reads: the star, Share, Edit, then ⋯, at the pane's top right.
        double X(string name) => shell.Named<Button>(name).TranslatePoint(default, shell.Window)!.Value.X;
        Assert.True(X("FavoriteItem") < X("ShareItem"));
        Assert.True(X("ShareItem") < X("EditItem"));
        Assert.True(X("EditItem") < X("EntryMenu"));

        shell.Tap(shell.Named<Button>("ShareItem"));
        RenderedShell.Drain();

        Assert.True(shell.Shell.HasShare);
    });
}
