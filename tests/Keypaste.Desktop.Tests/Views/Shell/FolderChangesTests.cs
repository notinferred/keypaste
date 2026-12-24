using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// After any change to a vault's folders, the window shows where each item is now: the open item's Location, the list, its sections by folder and
/// the sidebar's counts, whichever way the change was made and after its Undo.
/// </summary>
[Trait("Level", "Process")]
public sealed class FolderChangesTests
{
    public static TheoryData<string> Ways => ["drag", "Move to…"];

    private static RenderedShell Shell() => new("keypaste-folders-", vault =>
    {
        vault.AddEntry(new VaultEntry { Title = "console", Username = "ops", Password = "p1", GroupPath = "Work" });
        vault.AddEntry(new VaultEntry { Title = "grafana", Username = "ops", Password = "p2", GroupPath = "Work" });
        vault.AddEntry(new VaultEntry { Title = "deploy", Username = "ops", Password = "p3", GroupPath = "Work/AWS" });
        vault.AddEntry(new VaultEntry { Title = "bank", Username = "me", Password = "p4", GroupPath = "Personal" });
    });

    private static EntriesViewModel Items(RenderedShell shell) => Assert.IsType<EntriesViewModel>(shell.Shell.Content);

    private static ListBoxItem Row(RenderedShell shell, Func<object?, bool> holds) =>
        shell.Window.GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.IsEffectivelyVisible && holds(item.DataContext));

    private static ListBoxItem Folder(RenderedShell shell, string name) => Row(shell, held => held is FolderRow row && row.Name == name);

    private static ListBoxItem Item(RenderedShell shell, string title) => Row(shell, held => held is EntryRow row && row.Title == title);

    /// <summary>The titles the list draws, each under the section heading drawn over it.</summary>
    private static string[] List(RenderedShell shell)
    {
        shell.Frame();
        var section = string.Empty;
        List<string> drawn = [];

        foreach (var item in shell.Window.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(item => item.IsEffectivelyVisible && item.DataContext is EntryRow or ListSection)
            .OrderBy(item => item.TranslatePoint(default, shell.Window)!.Value.Y))
        {
            if (item.DataContext is ListSection heading)
            {
                section = $"{heading.Title} {heading.CountText}: ";
            }
            else
            {
                drawn.Add(section + ((EntryRow)item.DataContext!).Title);
            }
        }

        return [.. drawn];
    }

    private static string[] Folders(RenderedShell shell)
    {
        shell.Frame();
        return [.. shell.Window.GetVisualDescendants().OfType<ListBoxItem>().Where(item => item.IsEffectivelyVisible && item.DataContext is FolderRow)
            .OrderBy(item => item.TranslatePoint(default, shell.Window)!.Value.Y)
            .Select(item => string.Join(' ', item.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).Where(text => text?.Length > 0)))];
    }

    /// <summary>What the open item's Location row draws, or null while no item is open.</summary>
    private static string? Location(RenderedShell shell)
    {
        shell.Frame();
        return shell.Window.GetVisualDescendants().OfType<FieldRow>().SingleOrDefault(row => row.Name == "LocationRow" && row.IsEffectivelyVisible)
            ?.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Inlines?.Text ?? text.Text).Single(text => text?.Contains(' ', StringComparison.Ordinal) == true);
    }

    private static void Move(RenderedShell shell, string way, string title, string to)
    {
        shell.Frame();
        shell.Tap(Item(shell, title));
        Assert.Equal(title, Items(shell).Selected?.Title);

        if (way == "drag")
        {
            using var over = EntriesView.ChosenItemsDrag();
            var at = WindowDrag.Centre(shell.Window, Folder(shell, to));
            WindowDrag.Over(shell.Window, at, over);
            WindowDrag.Drop(shell.Window, at, over);
        }
        else
        {
            var entries = Items(shell);
            entries.BeginMoveCommand.Execute(null);
            entries.MoveQuery = to;
            RenderedShell.Drain();
            entries.MoveToFirstMatchCommand.Execute(null);
        }

        shell.Settle();
        Assert.Null(Items(shell).Error);
    }

    private static void Undo(RenderedShell shell)
    {
        var toast = Assert.Single(shell.Shell.Toasts.Shown);
        toast.ActCommand.Execute(null);
        shell.Settle();
        Assert.Null(Items(shell).Error);
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public Task A_moved_item_shows_its_new_place_and_its_old_one_after_Undo(string way) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;

        Move(shell, way, "console", "Personal");
        Assert.Equal("Folders › Personal", Location(shell));
        Assert.Equal(["Personal 2", "Work 1", "Work / AWS 1"], Folders(shell));

        Undo(shell);
        Assert.Equal("Folders › Work", Location(shell));
        Assert.Equal(["Personal 1", "Work 2", "Work / AWS 1"], Folders(shell));
    });

    [Theory]
    [MemberData(nameof(Ways))]
    public Task The_sections_by_folder_follow_a_move_and_its_Undo(string way) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        Items(shell).Grouping = ListGrouping.Folder;
        string[] before = List(shell);

        Move(shell, way, "console", "Personal");
        Assert.Contains("Personal 2: console", List(shell));
        Assert.Contains("Work 1: grafana", List(shell));

        Undo(shell);
        Assert.Equal(before, List(shell));
    });

    [Theory]
    [MemberData(nameof(Ways))]
    public Task An_item_moved_out_of_the_folder_in_view_leaves_its_list_with_its_pane_closed(string way) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Tap(Folder(shell, "Work"));

        Move(shell, way, "console", "Personal");
        Assert.Equal(["grafana"], List(shell));
        Assert.Null(Location(shell));

        Undo(shell);
        Assert.Equal(["console", "grafana"], List(shell).Order(StringComparer.Ordinal));
    });

    /// <summary>An item just renamed or duplicated is held in its list until the next question, and its move is one.</summary>
    [Theory]
    [MemberData(nameof(Ways))]
    public Task An_item_held_in_a_folders_list_by_an_earlier_edit_leaves_it_once_moved(string way) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Tap(Folder(shell, "Work"));
        shell.Tap(Item(shell, "console"));
        Items(shell).DuplicateCommand.Execute(null);
        shell.Settle();

        Move(shell, way, "console (copy)", "Personal");

        Assert.Equal(["console", "grafana"], List(shell).Order(StringComparer.Ordinal));
        Assert.Null(Location(shell));
    });

    /// <summary>Moved while every item was listed, then looked at in its new folder: Undo takes it out of the folder's list, not only out of the folder.</summary>
    [Theory]
    [MemberData(nameof(Ways))]
    public Task Undo_takes_the_open_item_out_of_the_list_of_the_folder_it_leaves(string way) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        Move(shell, way, "console", "Personal");
        shell.Tap(Folder(shell, "Personal"));
        Assert.Contains("console", List(shell));

        Undo(shell);

        Assert.Equal(["bank"], List(shell));
        Assert.Null(Location(shell));
        Assert.Equal(["Personal 1", "Work 2", "Work / AWS 1"], Folders(shell));
    });

    /// <summary>Another item than the open one moves: the open one stays open, and the list and counts follow the one moved.</summary>
    [Fact]
    public Task Moving_several_with_one_open_follows_each() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        Items(shell).Grouping = ListGrouping.Folder;
        shell.Frame();
        shell.Tap(Item(shell, "console"));
        var at = WindowDrag.Centre(shell.Window, Item(shell, "grafana"));
        shell.Window.MouseDown(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Window.MouseUp(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Settle();
        Assert.Equal(2, Items(shell).Chosen.Count);

        using var over = EntriesView.ChosenItemsDrag();
        WindowDrag.Drop(shell.Window, WindowDrag.Centre(shell.Window, Folder(shell, "Personal")), over);
        shell.Settle();

        Assert.Equal(["Personal 3", "Work", "Work / AWS 1"], Folders(shell));
        Assert.Equal(["Personal 3: bank", "Personal 3: console", "Personal 3: grafana"], List(shell).Where(row => row.StartsWith("Personal", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(("console", "Folders › Personal"), (Items(shell).Selected?.Title, Location(shell)));
    });

    private static void Rename(RenderedShell shell, string folder, string name)
    {
        shell.Frame();
        shell.Shell.RenameFolder((FolderRow)Folder(shell, folder).DataContext!);
        shell.Shell.FolderPrompt!.Name = name;
        shell.Shell.FolderPrompt.ConfirmCommand.Execute(null);
        shell.Settle();
        Assert.False(shell.Shell.HasFolderPrompt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_renamed_folder_is_renamed_everywhere_it_is_named(bool inView) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;

        if (inView)
        {
            shell.Tap(Folder(shell, "Work"));
        }
        else
        {
            Items(shell).Grouping = ListGrouping.Folder;
            shell.Frame();
        }

        shell.Tap(Item(shell, "console"));

        Rename(shell, "Work", "Job");

        Assert.Equal("Folders › Job", Location(shell));
        Assert.Equal(["Job 2", "Job / AWS 1", "Personal 1"], Folders(shell));
        Assert.Equal(inView ? "Job" : "All items", Items(shell).ListTitle);
        Assert.Contains(inView ? "console" : "Job 2: console", List(shell));
        Assert.Contains(inView ? "grafana" : "Job 2: grafana", List(shell));
    });

    /// <summary>A folder under a drag is framed as its selection fills it: the row's box and corners, with the caption clear of it. A larger target keeps the frame inside it.</summary>
    [Fact]
    public Task The_frame_over_a_folder_has_its_rows_shape_and_the_caption_stands_clear_of_it() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Frame();
        shell.Tap(Item(shell, "console"));
        var row = Folder(shell, "Personal");

        using var over = EntriesView.ChosenItemsDrag();
        WindowDrag.Over(shell.Window, WindowDrag.Centre(shell.Window, row), over);

        Rect On(Control control) => new(control.TranslatePoint(default, shell.Window)!.Value, control.Bounds.Size);
        var cue = shell.Named<DropCue>("Cue");
        var frame = cue.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "DropFrame");
        Assert.Equal(On(row), On(frame));
        Assert.Equal(row.CornerRadius, frame.CornerRadius);
        Assert.Equal(new Thickness(1), frame.BorderThickness);
        var caption = cue.GetVisualDescendants().OfType<ToastBox>().Single();
        Assert.Equal(On(row).Top - 6, On(caption).Bottom);

        var file = Path.Combine(shell.Home, "bitwarden_export.json");
        File.WriteAllText(file, """{"encrypted":false,"folders":[],"items":[]}""");
        shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Views.Shell.ShellView>().Single().CueFile(file);
        RenderedShell.Drain();
        var area = On(shell.Named<Control>("ContentArea"));
        Assert.Equal(area.Deflate(6), On(frame));
        Assert.Equal(area.Bottom - 22, On(caption).Bottom);
        Assert.NotEqual(row.CornerRadius, frame.CornerRadius);
        Assert.Equal(new Thickness(2), frame.BorderThickness);
    });

    /// <summary>A press on another row than the open item, dragged: what moves is the row dragged, which is the one then open.</summary>
    [Fact]
    public Task Dragging_another_row_than_the_open_item_moves_the_row_dragged() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Frame();
        shell.Tap(Item(shell, "grafana"));

        var from = WindowDrag.Centre(shell.Window, Item(shell, "console"));
        shell.Window.MouseDown(from, MouseButton.Left);
        shell.Window.MouseMove(from + new Vector(0, 3), RawInputModifiers.LeftMouseButton);
        RenderedShell.Drain();
        Assert.Equal("console", Assert.Single(Items(shell).Chosen).Title);

        using var over = EntriesView.ChosenItemsDrag();
        WindowDrag.Drop(shell.Window, WindowDrag.Centre(shell.Window, Folder(shell, "Personal")), over);
        shell.Settle();

        Assert.Equal("console", Items(shell).Selected?.Title);
        Assert.Equal("Folders › Personal", Location(shell));
        Assert.Equal(["Personal 2", "Work 1", "Work / AWS 1"], Folders(shell));
    });

    /// <summary>Renaming a folder keeps what is being typed into an item of it, and the save lands on that item.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_edit_in_progress_survives_its_folders_rename_and_is_saved(bool inView) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;

        if (inView)
        {
            shell.Tap(Folder(shell, "Work"));
        }

        shell.Tap(Item(shell, "console"));
        var pane = Items(shell).Detail!;
        pane.EditCommand.Execute(null);
        pane.DraftUsername = "typed";

        Rename(shell, "Work", "Job");

        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Same(pane, Items(shell).Detail);
        Assert.Equal("typed", pane.DraftUsername);
        pane.SaveCommand.Execute(null);
        shell.Settle();
        Assert.Equal("typed", shell.Session.Unlocked!.Find(new EntryName("Job", "console"))?.Username);
        Assert.Equal("Folders › Job", Location(shell));
    });

    private static void Delete(RenderedShell shell, string folder)
    {
        shell.Frame();
        shell.Shell.DeleteFolder((FolderRow)Folder(shell, folder).DataContext!);
        RenderedShell.Drain();
        shell.Tap(shell.Named<Button>("ConfirmFolder"));
        shell.Settle();
        Assert.False(shell.Shell.HasFolderPrompt);
    }

    /// <summary>A folder deleted while it, a folder inside it or every item is in view: its rows, count and sections go, the open item closes, and Undo brings each back.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("Work", false)]
    [InlineData("Work / AWS", false)]
    [InlineData(null, true)]
    [InlineData("Work", true)]
    public Task A_deleted_folder_leaves_every_part_of_the_window_and_Undo_brings_it_back(string? inView, bool byKey) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        Items(shell).Grouping = ListGrouping.Folder;
        string[] before = List(shell);

        if (inView is not null)
        {
            shell.Tap(Folder(shell, inView));
        }

        shell.Tap(Item(shell, inView == "Work / AWS" ? "deploy" : "console"));

        Delete(shell, "Work");

        Assert.Equal(["Personal 1"], Folders(shell));
        Assert.Contains("Personal 1: bank", List(shell));
        Assert.DoesNotContain(List(shell), row => row.StartsWith("Work", StringComparison.Ordinal));
        Assert.Null(Location(shell));
        Assert.Equal("All items", Items(shell).ListTitle);
        Assert.IsType<PlaceRow>(shell.Shell.SelectedSidebarRow);
        Assert.Equal("Deleted the folder. Its 3 items are in Trash.", Assert.Single(shell.Shell.Toasts.Shown).Message);

        if (byKey)
        {
            Items(shell).UndoCommand.Execute(null);
            shell.Settle();
        }
        else
        {
            Undo(shell);
        }

        Assert.Null(Items(shell).Error);
        Assert.Equal(["Personal 1", "Work 2", "Work / AWS 1"], Folders(shell));
        Assert.Equal(before, List(shell));
        Assert.Empty(shell.Session.Unlocked!.ReadRecycled());
    });

    /// <summary>Deleted from another screen, a folder's Undo works there too, and Trash follows both.</summary>
    [Fact]
    public Task Trash_follows_a_folders_deletion_and_its_Undo() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Tap(Folder(shell, "Work"));
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);

        Delete(shell, "Work");

        Assert.Same(trash, shell.Shell.Content);
        Assert.Equal(["console", "deploy", "grafana"], trash.Rows.Select(row => row.Title).Order(StringComparer.Ordinal));
        Assert.All(trash.Rows, row => Assert.Equal("from a deleted folder", row.Origin));
        trash.Selected = trash.Rows[0];
        Assert.EndsWith(", by you", trash.Item!.Deleted, StringComparison.Ordinal);

        Assert.Single(shell.Shell.Toasts.Shown).ActCommand.Execute(null);
        shell.Settle();
        Assert.Empty(trash.Rows);
        Assert.Equal(["Personal 1", "Work 2", "Work / AWS 1"], Folders(shell));
    });

    /// <summary>An unsaved edit in a folder being deleted is asked about first: kept, nothing is deleted; discarded, the folder goes.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_unsaved_edit_in_a_deleted_folder_is_asked_about_first(bool discards) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Frame();
        shell.Tap(Item(shell, "deploy"));
        var pane = Items(shell).Detail!;
        pane.EditCommand.Execute(null);
        pane.DraftUsername = "typed";

        Delete(shell, "Work");
        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.NotNull(shell.Session.Unlocked!.Find(new EntryName("Work/AWS", "deploy")));

        (discards ? shell.Shell.ConfirmDiscardCommand : shell.Shell.KeepDraftCommand).Execute(null);
        shell.Settle();

        if (discards)
        {
            Assert.Equal(["Personal 1"], Folders(shell));
            Assert.Equal("ops", shell.Session.Unlocked.ReadRecycledField(shell.Session.Unlocked.ReadRecycled().Single(row => row.Title == "deploy").Id, "UserName"));
        }
        else
        {
            Assert.Same(pane, Items(shell).Detail);
            Assert.Equal("typed", pane.DraftUsername);
            Assert.Equal(["Personal 1", "Work 2", "Work / AWS 1"], Folders(shell));
        }
    });

    /// <summary>An unsaved edit of an item elsewhere is neither asked about nor lost.</summary>
    [Fact]
    public Task An_unsaved_edit_outside_the_deleted_folder_stays_open() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Frame();
        shell.Tap(Item(shell, "bank"));
        var pane = Items(shell).Detail!;
        pane.EditCommand.Execute(null);
        pane.DraftUsername = "typed";

        Delete(shell, "Work");

        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Same(pane, Items(shell).Detail);
        Assert.Equal("typed", pane.DraftUsername);
        Assert.Equal(["Personal 1"], Folders(shell));
    });

    /// <summary>New item begun in a folder follows its rename, and saves to No folder once it is deleted, so neither makes the old folder again.</summary>
    [Theory]
    [InlineData(true, "Job")]
    [InlineData(false, "")]
    public Task A_new_items_form_follows_its_folder(bool renames, string place) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Frame();
        shell.Tap(Folder(shell, "Work"));
        Items(shell).BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        if (renames)
        {
            Rename(shell, "Work", "Job");
        }
        else
        {
            Delete(shell, "Work");
        }

        var form = Items(shell).NewItem!;
        Assert.Equal(place, form.Folder);
        form.Title = "made";
        Items(shell).ConfirmAddCommand.Execute(null);
        shell.Settle();
        Assert.NotNull(shell.Session.Unlocked!.Find(new EntryName(place, "made")));
        Assert.DoesNotContain("Work", shell.Session.Unlocked.ReadGroupPaths());
    });

    /// <summary>The question names the folders inside and counts the items, and its button names the act.</summary>
    [Theory]
    [InlineData("Work", "The folder is deleted, with the folder Work / AWS inside it. Its 3 items go to Trash. Restored, they go to No folder.")]
    [InlineData("Work / AWS", "The folder is deleted. Its 1 item goes to Trash. Restored, it goes to No folder.")]
    [InlineData("Empty", "The folder is deleted. It holds no items.")]
    public Task The_question_says_what_happens(string folder, string says) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Session.Unlocked!.CreateGroup(string.Empty, "Empty", out _);
        shell.Shell.NewFolder(null);
        shell.Shell.FolderPrompt!.Name = "Other";
        shell.Shell.FolderPrompt.ConfirmCommand.Execute(null);
        shell.Settle();

        shell.Shell.DeleteFolder((FolderRow)Folder(shell, folder).DataContext!);
        RenderedShell.Drain();

        Assert.Equal(says, shell.Shell.FolderPrompt!.Detail);
        Assert.Equal(Strings.DeleteFolder, shell.Named<Button>("ConfirmFolder").Content);
    });

    /// <summary>In the smallest window, zoomed and in a long language, a folder holding many others still leaves Cancel and Delete folder in reach.</summary>
    [Theory]
    [InlineData(100, "en-US")]
    [InlineData(200, "long")]
    public Task The_question_about_a_folder_of_many_keeps_its_buttons_in_reach(int percent, string language) => HeadlessSession.On(() =>
    {
        using var pseudo = PseudoLocale.Named(language);
        InterfaceZoom.Set(percent);
        using var shell = new RenderedShell("keypaste-folders-", vault =>
        {
            for (var inside = 1; inside <= 30; inside++)
            {
                vault.AddEntry(new VaultEntry { Title = $"host {inside}", Username = "ops", Password = "p1", GroupPath = $"Servers/Production cluster {inside}" });
            }
        });
        shell.Window.Width = 720;
        shell.Window.Height = 520;
        shell.Frame();

        shell.Shell.DeleteFolder(shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Servers"));
        shell.Frame();

        Assert.Empty(ReachableControls.Problems(shell.Window));
        shell.Tap(shell.Named<Button>("ConfirmFolder"));
        shell.Settle();
        Assert.Equal(30, shell.Session.Unlocked!.ReadRecycled().Count);
    });

    private static string BackupFolder(RenderedShell shell) => VaultBackups.DirectoryFor(shell.Session.VaultPath!);

    /// <summary>Makes the vault's next save fail: the first one after an unlock keeps a copy, and a file stands where the copies' folder goes.</summary>
    private static void RefuseSaves(RenderedShell shell)
    {
        if (Directory.Exists(BackupFolder(shell)))
        {
            Directory.Delete(BackupFolder(shell), recursive: true);
        }

        File.WriteAllText(BackupFolder(shell), "not a folder");

        // Opened afresh, so its next save is the first.
        Assert.Equal(ReloadOutcome.Reloaded, shell.Session.Reload().Outcome);
        shell.Settle();
    }

    private static void AllowSaves(RenderedShell shell) => File.Delete(BackupFolder(shell));

    /// <summary>What the vault's file holds: each item by its place, then "Trash" and what is there.</summary>
    private static string[] Saved(RenderedShell shell)
    {
        var copy = Path.Combine(shell.Home, "read-back.kdbx");
        File.Copy(shell.Session.VaultPath!, copy, overwrite: true);
        using var vault = ClaimedVault.Open(copy, RenderedShell.Master);
        return
        [
            .. vault.ReadEntries().Select(entry => $"{entry.GroupPath}/{entry.Title}").Order(StringComparer.Ordinal),
            .. vault.ReadGroupPaths().Order(StringComparer.Ordinal),
            .. vault.ReadRecycled().Select(row => $"Trash/{row.Title}").Order(StringComparer.Ordinal),
        ];
    }

    private static void SaveSomethingElse(RenderedShell shell)
    {
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(vault => vault.SetFields(new EntryName("Personal", "bank"), [new FieldWrite("PIN", "1")]), _ => true).Outcome);
        shell.Settle();
    }

    /// <summary>A folder change whose save fails is taken back whole: the window is as before, no later save makes the change, and it can be made again.</summary>
    [Theory]
    [InlineData("delete", false)]
    [InlineData("delete", true)]
    [InlineData("rename", false)]
    [InlineData("rename", true)]
    [InlineData("make", false)]
    [InlineData("make", true)]
    public Task A_folder_change_whose_save_fails_changes_nothing_now_or_later(string change, bool retries) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Frame();
        shell.Tap(Folder(shell, "Work"));
        shell.Tap(Item(shell, "console"));
        var (list, folders, saved) = (List(shell), Folders(shell), Saved(shell));
        RefuseSaves(shell);

        switch (change)
        {
            case "delete":
                shell.Shell.DeleteFolder((FolderRow)Folder(shell, "Work").DataContext!);
                break;
            case "rename":
                shell.Shell.RenameFolder((FolderRow)Folder(shell, "Work").DataContext!);
                shell.Shell.FolderPrompt!.Name = "Job";
                break;
            default:
                shell.Shell.NewFolder(null);
                shell.Shell.FolderPrompt!.Name = "Made";
                break;
        }

        shell.Shell.FolderPrompt!.ConfirmCommand.Execute(null);
        shell.Settle();

        Assert.False(string.IsNullOrEmpty(shell.Shell.FolderPrompt?.Problem));
        Assert.Equal(folders, Folders(shell));
        Assert.Equal(list, List(shell));
        Assert.Equal("Folders › Work", Location(shell));
        Assert.False(shell.Session.HasUnsaved);
        AllowSaves(shell);

        if (retries)
        {
            shell.Shell.FolderPrompt!.ConfirmCommand.Execute(null);
            shell.Settle();
            Assert.False(shell.Shell.HasFolderPrompt);
            Assert.Equal(
                change switch { "delete" => ["Personal 1"], "rename" => ["Job 2", "Job / AWS 1", "Personal 1"], _ => ["Made", "Personal 1", "Work 2", "Work / AWS 1"] },
                Folders(shell));
            Assert.NotEqual(saved, Saved(shell));

            if (change == "delete")
            {
                Undo(shell);
                Assert.Equal(saved, Saved(shell));
            }
        }
        else
        {
            shell.Shell.FolderPrompt!.CancelCommand.Execute(null);
            SaveSomethingElse(shell);
            Assert.Equal(saved, Saved(shell));
            Assert.Equal(folders, Folders(shell));
        }
    });

    /// <summary>A move whose save fails is taken back whole too, and the same move then works.</summary>
    [Fact]
    public Task A_move_whose_save_fails_changes_nothing_now_or_later() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Frame();
        shell.Tap(Item(shell, "console"));
        var (list, folders, saved) = (List(shell), Folders(shell), Saved(shell));
        RefuseSaves(shell);

        _ = Items(shell).MoveChosenAsync("Personal");
        shell.Settle();

        Assert.False(string.IsNullOrEmpty(Items(shell).Error));
        Assert.Equal(folders, Folders(shell));
        Assert.Equal(list, List(shell));
        AllowSaves(shell);
        SaveSomethingElse(shell);
        Assert.Equal(saved, Saved(shell));

        Move(shell, "Move to…", "console", "Personal");
        Assert.Contains("Personal/console", Saved(shell));
    });

    /// <summary>An Undo whose save fails leaves the change made, says so, and can be pressed again, from the notice and by its key.</summary>
    [Theory]
    [InlineData("move", false)]
    [InlineData("move", true)]
    [InlineData("delete", false)]
    [InlineData("delete", true)]
    public Task An_Undo_whose_save_fails_can_be_tried_again(string change, bool byKey) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        var saved = Saved(shell);

        if (change == "move")
        {
            Move(shell, "Move to…", "console", "Personal");
        }
        else
        {
            Delete(shell, "Work");
        }

        var (folders, after) = (Folders(shell), Saved(shell));
        var file = File.ReadAllBytes(shell.Session.VaultPath!);
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        void Press()
        {
            if (byKey)
            {
                Items(shell).UndoCommand.Execute(null);
            }
            else
            {
                Assert.Single(shell.Shell.Toasts.Shown).ActCommand.Execute(null);
            }

            shell.Settle();
        }

        Press();
        Assert.True(byKey ? Items(shell).Error is not null : Assert.Single(shell.Shell.Toasts.Shown) is { IsWarning: true, HasOffer: true });
        Assert.Equal(folders, Folders(shell));
        File.WriteAllBytes(shell.Session.VaultPath!, file);
        Assert.Equal(after, Saved(shell));

        Press();
        Assert.Null(Items(shell).Error);
        Assert.Equal(saved, Saved(shell));
        Assert.Equal(["Personal 1", "Work 2", "Work / AWS 1"], Folders(shell));
    });

    /// <summary>A move's notice still undoes it once another screen is shown, and after coming back to a new Items.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_moves_Undo_works_after_leaving_Items(bool comesBack) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        var saved = Saved(shell);
        Move(shell, "Move to…", "console", "Personal");
        shell.Show<TrashViewModel>(DestinationKind.Trash);

        if (comesBack)
        {
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
        }

        Assert.Single(shell.Shell.Toasts.Shown).ActCommand.Execute(null);
        shell.Settle();

        Assert.Equal(saved, Saved(shell));
        Assert.Equal(["Personal 1", "Work 2", "Work / AWS 1"], Folders(shell));
    });

    /// <summary>⌘Z on Items takes away the notice whose Undo it did, which could then only refuse.</summary>
    [Theory]
    [InlineData("move")]
    [InlineData("delete")]
    public Task Undo_by_its_key_takes_the_notice_with_it(string change) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;

        if (change == "move")
        {
            Move(shell, "Move to…", "console", "Personal");
        }
        else
        {
            Delete(shell, "Work");
        }

        Assert.Single(shell.Shell.Toasts.Shown);
        Items(shell).UndoCommand.Execute(null);
        shell.Settle();

        Assert.Empty(shell.Shell.Toasts.Shown);
        Assert.Equal(["Personal 1", "Work 2", "Work / AWS 1"], Folders(shell));
    });

    /// <summary>An item moved out of the folder in view under an unsaved edit keeps the edit through another folder's rename or deletion, whether or not the list already holds it only in place.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task An_unsaved_edit_on_an_item_only_held_in_the_list_survives_a_folder_change(bool renames, bool heldAlready) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        shell.Window.Width = 1280;
        shell.Frame();
        shell.Tap(Folder(shell, "Personal"));
        shell.Tap(Item(shell, "bank"));
        var pane = Items(shell).Detail!;
        pane.EditCommand.Execute(null);
        pane.DraftUsername = "typed";
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(vault => vault.MoveEntry(new EntryName("Personal", "bank"), string.Empty, out _), _ => true).Outcome);
        shell.Settle();

        if (heldAlready)
        {
            Items(shell).Reload();
            Assert.Same(pane, Items(shell).Detail);
        }

        if (renames)
        {
            Rename(shell, "Work", "Job");
        }
        else
        {
            Delete(shell, "Work");
        }

        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Same(pane, Items(shell).Detail);
        Assert.Equal("typed", pane.DraftUsername);
        pane.SaveCommand.Execute(null);
        shell.Settle();
        Assert.Equal("typed", shell.Session.Unlocked!.ReadEntries().Single(entry => entry.Title == "bank").Username);
    });
}
