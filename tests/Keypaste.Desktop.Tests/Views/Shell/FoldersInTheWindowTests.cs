using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>Folders and saved searches as drawn: the sidebar's rows and their menus, the item's Move to folder, and the dialogs, which take the keyboard.</summary>
[Trait("Level", "UI")]
public sealed class FoldersInTheWindowTests
{
    private static RenderedShell WithFolders(string prefix) =>
        new(prefix, vault =>
        {
            vault.CreateGroup(string.Empty, "Work", out _);
            vault.AddEntry(new VaultEntry { Title = "console", Username = "ops", Password = "aws", GroupPath = "Work/AWS" });
        });

    [Fact]
    public Task The_sidebar_draws_each_folder_under_its_label_and_the_vault_headings_menu_opens_the_saved_search_editor() => HeadlessSession.On(() =>
    {
        using var shell = WithFolders("keypaste-folders-sidebar-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var nav = shell.Named<ListBox>("Nav");

        Assert.Equal(["Work", "Work / AWS"], nav.GetVisualDescendants().OfType<ListBoxItem>().Select(item => item.DataContext).OfType<FolderRow>().Select(row => row.Name));
        var label = nav.GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.DataContext is SectionRow { IsPlace: false });
        Assert.False(label.Focusable);

        var heading = shell.Named<Button>("VaultHeading");
        Assert.IsType<VaultRow>(heading.DataContext);
        var entries = shell.Commands.ContextMenu(heading.DataContext)!;
        entries.OfType<AppCommand>().Single(command => command.Header == Strings.NewSmartGroupLabel).Run();
        RenderedShell.Drain();

        Assert.True(shell.Shell.HasSmartGroupEditor);
        Assert.True(shell.Named<SheetBox>("SmartGroupDialog").IsEffectivelyVisible);
        Assert.True(shell.Named<TextBox>("SmartGroupName").IsFocused, "the editor did not take the keyboard");
        shell.Tap(shell.Named<Button>("CancelSmartGroup"));
        RenderedShell.Drain();
        Assert.False(shell.Shell.HasSmartGroupEditor);
    });

    /// <summary>
    /// The item's ⋯ › Move to… opens DESIGN's Move popover under ⋯ with its query holding the keyboard: the vault's folders and No folder,
    /// narrowed by name as the query is typed, then New folder…; a folder's row moves the open item there and closes the popover.
    /// </summary>
    [Fact]
    public Task The_items_Move_popover_lists_the_vaults_folders_narrows_them_and_moves_the_open_item() => HeadlessSession.On(() =>
    {
        using var shell = WithFolders("keypaste-folders-item-menu-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();

        var (more, _) = shell.OpenMenu("EntryMenu");
        var move = Menus.Item(more, "MoveToFolderFromPane");
        Assert.Equal(Strings.MoveToEllipsis, move.Header);
        move.Command!.Execute(null);
        more.Hide();
        shell.Settle();

        var popover = shell.Named<Avalonia.Controls.Primitives.Popup>("MovePopover");
        Assert.True(popover.IsOpen, "Move to… opened no popover");
        var drawn = ((Control)popover.Child!).GetVisualDescendants().ToList();
        var query = drawn.OfType<Keypaste.Desktop.Controls.SearchField>().Single(box => box.Name == "MoveQuery");
        Assert.True(query.IsFocused, "the popover's query did not take the keyboard");
        Assert.DoesNotContain(":keyboard", query.Classes);
        Assert.Equal("Move github to…", entries.MoveTitle);
        Assert.Equal([Strings.NoFolder, "Work", "Work / AWS"], entries.MoveMatches.Select(choice => choice.Name));
        Assert.Equal([Strings.NoFolder], entries.MoveMatches.Where(choice => choice.IsCurrent).Select(choice => choice.Name));
        Assert.Equal(Strings.NoFolder, entries.Detail!.LocationLine);

        // Each folder's number is the sidebar's beside the same folder, which shows none for an empty one.
        var counted = shell.Shell.SidebarRows.OfType<FolderRow>().ToDictionary(row => row.Name, row => row.Count);
        Assert.Contains(string.Empty, counted.Values);
        Assert.Contains(counted.Values, count => count.Length > 0);
        Assert.Equal([(Strings.NoFolder, string.Empty), .. counted.OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => (row.Key, row.Value))], drawn.OfType<Button>()
            .Where(row => row.DataContext is ListOrderChoice)
            .Select(row => (((ListOrderChoice)row.DataContext!).Name, row.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text => text.Classes.Contains("place-count") && text.IsEffectivelyVisible)?.Text ?? string.Empty)));

        entries.MoveQuery = "aws";
        Assert.Equal(["Work / AWS"], entries.MoveMatches.Select(choice => choice.Name));

        entries.MoveQuery = "wor";
        RenderedShell.Drain();
        var first = ((Control)popover.Child!).GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("menu-row"));
        Assert.True(first.Focus(NavigationMethod.Tab));
        WindowInput.Enter(TopLevel.GetTopLevel(first)!);
        shell.Settle();

        Assert.False(entries.IsChoosingMove);
        Assert.False(popover.IsOpen);
        Assert.Null(entries.Error);
        Assert.Equal("Work", entries.Selected?.GroupPath);
        Assert.Equal("1", shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work").Count);
        Assert.Equal("Folders › Work", entries.Detail!.LocationLine);

        // No folder, first under Folders, moves the item out of every folder; the folder it is in is checked.
        entries.BeginMoveCommand.Execute(null);
        shell.Settle();
        Assert.Equal(["Work"], entries.MoveMatches.Where(choice => choice.IsCurrent).Select(choice => choice.Name));
        RenderedShell.Drain();
        Assert.True(entries.IsChoosingMove);
        popover = shell.Named<Avalonia.Controls.Primitives.Popup>("MovePopover");
        Assert.True(popover.IsOpen, "Move to… opened no popover the second time");
        var noFolder = ((Control)popover.Child!).GetVisualDescendants().OfType<ItemsControl>().Single(rows => rows.Name == "MoveMatches")
            .GetVisualDescendants().OfType<Button>().First();
        Assert.Equal(Strings.NoFolder, AutomationProperties.GetName(noFolder));
        WindowInput.Tap(TopLevel.GetTopLevel(noFolder)!, noFolder);
        shell.Settle();

        Assert.Null(entries.Error);
        Assert.Equal(string.Empty, entries.Selected?.GroupPath);
        Assert.Equal(Strings.NoFolder, entries.Detail!.LocationLine);
        Assert.Equal(entries.Detail.KindLabel, entries.Detail.Subtitle);
    });

    [Fact]
    public Task Chosen_items_dragged_onto_a_sidebar_folder_move_there() => HeadlessSession.On(() =>
    {
        using var shell = WithFolders("keypaste-folders-drag-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var github = entries.Rows.Single(row => row.Title == "github");
        entries.Selected = github;
        entries.Chosen = [github];
        RenderedShell.Drain();
        var folder = shell.Named<ListBox>("Nav").GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.DataContext is FolderRow { Name: "Work / AWS" });

        using var drag = EntriesView.ChosenItemsDrag();
        WindowDrag.Drop(shell.Window, WindowDrag.Centre(shell.Window, folder), drag);
        shell.Settle();

        Assert.Null(entries.Error);
        Assert.Equal("Work/AWS", entries.Rows.Single(row => row.Title == "github").GroupPath);
    });

    // The 1.0.0 crash on macOS: an item with only an in-process format put a dragging item over an empty pasteboard, and AppKit aborted the app.
    [Fact]
    public void Each_item_of_a_drag_of_items_writes_to_the_system_pasteboard_and_carries_no_value()
    {
        using var drag = EntriesView.ChosenItemsDrag();

        var item = Assert.Single(drag.Items);
        Assert.True(item.Formats.Any(format => format.Kind != DataFormatKind.InProcess), $"the drag's item has only in-process formats: {string.Join(", ", item.Formats)}");
        Assert.All(item.Formats.OfType<DataFormat<string>>(), format => Assert.Equal(string.Empty, item.TryGetValue(format)));
        Assert.Equal(item.Formats.Count, item.Formats.OfType<DataFormat<string>>().Count());
    }

    [Fact]
    public Task A_folders_menu_renames_it_in_a_dialog_that_takes_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = WithFolders("keypaste-folders-menu-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var folder = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work / AWS");

        var menu = shell.Commands.ContextMenu(folder)!.OfType<AppCommand>().ToList();
        Assert.Equal([Strings.RenameFolderLabel, Strings.DeleteFolderLabel], menu.Select(command => command.Header));

        menu[0].Run();
        RenderedShell.Drain();

        Assert.True(shell.Named<SheetBox>("FolderDialog").IsEffectivelyVisible);
        var name = shell.Named<TextBox>("FolderName");
        Assert.True(name.IsFocused, "the dialog did not take the keyboard");
        Assert.Equal(34, name.Bounds.Height);
        name.Text = "Work/Cloud";
        shell.Tap(shell.Named<Button>("ConfirmFolder"));
        RenderedShell.Drain();
        Assert.True(shell.Shell.HasFolderPrompt);
        Assert.Contains(":error", name.Classes);
        Assert.Equal("Work/Cloud", name.Text);
        name.Text = "Cloud";
        RenderedShell.Drain();
        Assert.DoesNotContain(":error", name.Classes);
        shell.Tap(shell.Named<Button>("ConfirmFolder"));
        RenderedShell.Drain();

        Assert.False(shell.Shell.HasFolderPrompt);
        Assert.Contains(shell.Shell.SidebarRows.OfType<FolderRow>(), row => row.Name == "Work / Cloud");
    });

    [Fact]
    public Task Deleting_a_folder_asks_first_with_Cancel_holding_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = WithFolders("keypaste-folders-delete-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var folder = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");

        shell.Shell.DeleteFolder(folder);
        RenderedShell.Drain();

        Assert.True(shell.Named<Button>("CancelFolder").IsFocused, "Cancel did not hold the keyboard");
        Assert.Contains("danger", shell.Named<Button>("ConfirmFolder").Classes);
        Assert.False(shell.Named<Button>("ConfirmFolder").IsDefault);
        Assert.False(shell.Named<TextBox>("FolderName").IsEffectivelyVisible);
        shell.Tap(shell.Named<Button>("CancelFolder"));
        RenderedShell.Drain();

        Assert.Contains(shell.Shell.SidebarRows.OfType<FolderRow>(), row => row.Name == "Work");
    });
}
