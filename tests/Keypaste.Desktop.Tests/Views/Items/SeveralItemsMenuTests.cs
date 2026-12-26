using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>Several items highlighted in the list: Duplicate and Move to Trash in a row's menu act on them all, in one save that one Undo takes back.</summary>
[Trait("Level", "UI")]
public sealed class SeveralItemsMenuTests
{
    private static readonly string[] _three = ["one", "three", "two"];

    [Fact]
    public Task Move_to_Trash_takes_every_highlighted_item_and_one_Undo_brings_them_all_back() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = Highlight(shell, "one", "two");
        Assert.Equal(_three, Titles(entries.Chosen));
        var before = Live(shell);

        RightClick(shell, "three");
        Assert.Equal(_three, Titles(entries.Chosen));
        Pick(shell, Strings.MoveToTrash);

        Assert.Null(entries.Error);
        Assert.Equal(["four", "github"], Titles(entries.Rows));
        Assert.Equal(_three, shell.Session.Unlocked!.ReadRecycled().Select(row => row.Title).Order(StringComparer.Ordinal));
        Assert.Equal("3 items moved to Trash", entries.Notice);
        Assert.True(entries.OffersRestore);

        entries.UndoCommand.Press();
        shell.Settle();

        Assert.Null(entries.Error);
        Assert.Equal(before, Live(shell));
        Assert.Empty(shell.Session.Unlocked.ReadRecycled());
        Assert.False(entries.CanUndo);
    });

    [Fact]
    public Task Duplicate_copies_every_highlighted_item_and_one_Undo_takes_every_copy_back() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = Highlight(shell, "one", "two");
        var before = Live(shell);

        RightClick(shell, "two");
        Pick(shell, Strings.Duplicate);

        Assert.Null(entries.Error);
        Assert.Equal(
            [.. before.Concat(["|one (copy)", "|two (copy)", "Work|three (copy)"]).Order(StringComparer.Ordinal)],
            Live(shell));
        Assert.Equal("Duplicated 3 items.", entries.Notice);
        Assert.Equal("one (copy)", entries.Selected?.Title);

        entries.UndoCommand.Press();
        shell.Settle();

        Assert.Null(entries.Error);
        Assert.Equal(before, Live(shell));
    });

    /// <summary>A right-click on a row outside the highlighted ones chooses that row alone, so its menu acts on nothing else.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_row_outside_the_highlighted_ones_is_acted_on_alone(bool delete) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = Highlight(shell, "one", "two");

        RightClick(shell, "four");
        Assert.Equal(["four"], Titles(entries.Chosen));
        Pick(shell, delete ? Strings.MoveToTrash : Strings.Duplicate);

        Assert.Equal(delete ? ["github", .. _three] : ["four", "four (copy)", "github", .. _three], Titles(entries.Rows));
    });

    /// <summary>With the vault's Trash off the question counts the items, and its answer erases those it asked about, whatever is highlighted since.</summary>
    [Fact]
    public Task Deleting_several_for_good_asks_once_and_erases_the_items_it_asked_about() => HeadlessSession.On(() =>
    {
        using var shell = Shell(trash: false);
        var entries = Highlight(shell, "one", "two");
        var before = Live(shell);

        RightClick(shell, "two");
        Pick(shell, Strings.Delete);
        Assert.True(entries.IsConfirmingDelete);
        Assert.Equal("Delete 3 items forever?", entries.DeletePrompt);
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && button.Content as string == "Delete 3 items forever");
        Assert.Equal(before, Live(shell));

        Click(shell, "github", modifiers: (RawInputModifiers)Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers);
        Assert.Equal(4, entries.Chosen.Count);
        Assert.True(entries.IsConfirmingDelete);
        Assert.Equal("Delete 3 items forever?", entries.DeletePrompt);

        entries.ConfirmDeleteCommand.Press();
        shell.Settle();

        Assert.Equal(["four", "github"], Titles(entries.Rows));
        Assert.Equal("Deleted 3 items.", entries.Notice);
        Assert.False(entries.CanUndo);
    });

    /// <summary>While the open item is in Edit no row's menu opens, so neither action can take what is typed.</summary>
    [Fact]
    public Task An_open_edit_keeps_what_is_typed_from_both_actions() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = Highlight(shell, "one", "one");
        entries.Detail!.EditCommand.Press();
        entries.Detail.DraftUsername = "half-typed";
        shell.Settle();
        Click(shell, "two", modifiers: RawInputModifiers.Shift);
        Assert.Equal(_three, Titles(entries.Chosen));

        RightClick(shell, "two");

        Assert.Null(OpenMenu(shell));
        Assert.Equal("half-typed", entries.Detail?.DraftUsername);
    });

    /// <summary>One item gone from the vault, or in another vault, changes none of them.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task One_item_that_cannot_go_changes_none(bool delete, bool gone) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        using var other = new AppVaultSession(CheapKeyDerivation.Policy, TimeProvider.System);
        var entries = Highlight(shell, "one", "two");
        var before = Live(shell);
        var one = entries.Rows.Single(row => row.Title == "one");
        var two = entries.Rows.Single(row => row.Title == "two");
        entries.Chosen = [one, gone ? two with { Uuid = new string('A', 32) } : two with { Vault = other }];

        (delete ? entries.DeleteCommand : entries.DuplicateCommand).Press();
        shell.Settle();

        Assert.NotNull(entries.Error);
        Assert.Equal(before, Live(shell));
        Assert.False(entries.CanUndo);
        Assert.False(entries.IsConfirmingDelete);
    });

    private static RenderedShell Shell(bool trash = true) => new("keypaste-several-items-", vault =>
    {
        foreach (var title in new[] { "one", "two", "three", "four" })
        {
            vault.AddEntry(new VaultEntry { Title = title, Password = RenderedShell.Current, GroupPath = title == "three" ? "Work" : string.Empty });
        }

        vault.SetRecyclesDeletedEntries(trash);
    });

    // The project the window's vault starts with keeps its variables on an item of its own.
    private static List<string> Titles(IEnumerable<EntryRow> rows) => [.. rows.Select(row => row.Title).Where(title => title != "variables").Order(StringComparer.Ordinal)];

    private static List<string> Live(RenderedShell shell) =>
        [.. shell.Session.Unlocked!.ReadEntries().Select(entry => $"{entry.GroupPath}|{entry.Title}").Where(path => !path.StartsWith("env/", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

    // The list reads one, three, two: from the first to the last of them highlights all three.
    private static EntriesViewModel Highlight(RenderedShell shell, string first, string last)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.SortByCommand.Execute(TableStates.Title);
        shell.Settle();
        Click(shell, first);
        Click(shell, last, modifiers: RawInputModifiers.Shift);
        return entries;
    }

    private static void RightClick(RenderedShell shell, string title) => Click(shell, title, MouseButton.Right);

    private static void Click(RenderedShell shell, string title, MouseButton button = MouseButton.Left, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var row = shell.Window.GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.IsEffectivelyVisible && item.DataContext is EntryRow shown && shown.Title == title);
        var at = row.TranslatePoint(new Point(40, row.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(at, button, modifiers);
        shell.Window.MouseUp(at, button, modifiers);
        shell.Settle();
    }

    private static void Pick(RenderedShell shell, string header)
    {
        var menu = Assert.IsType<MenuFlyout>(OpenMenu(shell), exactMatch: false);
        menu.Items.OfType<MenuItem>().Single(item => item.Header as string == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        shell.Settle();
    }

    private static MenuFlyout? OpenMenu(RenderedShell shell) =>
        shell.Named<ListBox>("Rows").GetVisualDescendants().OfType<Control>().Select(FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>().SingleOrDefault(menu => menu.IsOpen);
}
