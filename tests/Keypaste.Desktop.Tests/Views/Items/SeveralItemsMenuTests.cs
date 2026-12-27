using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// Several items highlighted in the list: what can act on them all does, in one save that one Undo takes back, and nothing about one item, a copy above all,
/// runs on the open one in place of the row pointed at.
/// </summary>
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

    /// <summary>With several highlighted, a row's menu, the pane's and the item's ⋯ hold only what acts on them all, whichever row is open.</summary>
    [Theory]
    [InlineData("two")]
    [InlineData("one")]
    public Task Only_what_acts_on_every_highlighted_item_is_in_the_menus(string clicked) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = Highlight(shell, "one", "two");
        Assert.Equal("one", entries.Selected?.Title);

        RightClick(shell, clicked);
        var menu = Assert.IsType<MenuFlyout>(OpenMenu(shell), exactMatch: false);
        Assert.Equal([Strings.Duplicate, Strings.MoveToFolder, Strings.MoveToTrash], Shown(menu.Items));
        menu.Hide();
        shell.Settle();

        Assert.Equal([Strings.Duplicate, Strings.MoveToFolder, Strings.MoveToTrash], shell.Commands.ContextMenu(entries.Detail!)!.Select(entry => (entry as AppCommand)?.HeaderNow ?? (entry as AppSubmenu)?.Header).OfType<string>());

        var (more, _) = shell.OpenMenu("EntryMenu");
        Assert.Equal([Strings.Duplicate, Strings.MoveToEllipsis, Strings.MoveToTrash], Shown(Menus.Rows(more)));
        more.Hide();
        Menus.WaitOutTheExit(more);
        shell.Settle();

        // One highlighted again: the item's own entries are back.
        Click(shell, "two");
        (more, _) = shell.OpenMenu("EntryMenu");
        Assert.Equal([Strings.History, Strings.AddTag, Strings.Duplicate, Strings.MoveToEllipsis, Strings.ImportAsVariablesEllipsis, Strings.CopyReference, Strings.MoveToTrash], Shown(Menus.Rows(more)));
        more.Hide();
    });

    /// <summary>
    /// Of all the Item menu holds, in the macOS menu bar and the menu button elsewhere, only Duplicate acts on every highlighted item, so it alone can
    /// run on several. An entry added later that runs on the open one fails here.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Nothing_about_one_item_runs_from_the_Item_menu_on_several(bool code) => HeadlessSession.On(() =>
    {
        using var shell = Shell(seed: vault =>
        {
            vault.UpdateEntry(new VaultEntry { Title = "one", Username = "one-user", Password = "one-changed", Url = "https://one.example", Notes = "A=1" });

            if (!code)
            {
                Assert.True(vault.RemoveTotp(new EntryName(string.Empty, "one")));
            }
        }, picker: new FakeVaultFilePicker());
        var entries = Highlight(shell, "one", "one");
        entries.Detail!.History.ToggleCommand.Execute(null);
        shell.Settle();
        entries.Detail.History.Selected = entries.Detail.History.Rows[0];
        var commands = Commands(shell.Commands.Menus.Single(menu => menu.Header == Strings.ItemMenu).Entries).ToList();

        // What the sample must be able to run on one item, or the check below would hold for nothing.
        string[] ofOne =
        [
            Strings.CopyUsername, Strings.CopyPassword, Strings.CopyUrl, Strings.CopyReference, Strings.OpenUrl, Strings.EditFieldsLabel, Strings.Share, Strings.Rotate,
            Strings.GenerateANewPasswordLabel, Strings.ShowHistory, Strings.AddFieldLabel, Strings.AddAttachmentLabel, Strings.CopyThisRevisionsPassword, Strings.RestoreThisRevision,
            .. TemplateChoice.Kept.Where(kind => kind.Label != entries.Detail.KindLabel).Select(kind => kind.Label),
            .. code ? new[] { Strings.CopyTheTOTPCode, Strings.ReplaceTheOneTimeCode, Strings.RemoveTheOneTimeCode } : [Strings.AddOneTimeCode],
        ];
        Assert.Empty(ofOne.Except(Runnable()));

        Click(shell, "two", modifiers: RawInputModifiers.Shift);

        Assert.Equal(_three, Titles(entries.Chosen));
        Assert.Equal([Strings.Duplicate], Runnable());

        List<string> Runnable() => [.. commands.Where(command => command.CanRun()).Select(command => command.Header)];
    });

    /// <summary>A field or attachment of the open item that has the keyboard gives the Item menu nothing to run on it while several are highlighted.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_focused_row_of_the_open_item_adds_nothing_to_the_Item_menu_on_several(bool attachment) => HeadlessSession.On(() =>
    {
        using var shell = Shell(
            seed: vault =>
            {
                var one = new EntryName(string.Empty, "one");
                Assert.True(vault.AddField(one, new FieldWrite("Region", "north", Protect: false)));
                Assert.True(vault.AddAttachment(one, "map.txt", new MemoryStream([1]), out _));
            },
            picker: new FakeVaultFilePicker());
        var entries = Highlight(shell, "one", "one");
        var commands = Commands(shell.Commands.Menus.Single(menu => menu.Header == Strings.ItemMenu).Entries).ToList();
        string[] ofRow = attachment ? [Strings.SaveAttachmentLabel, Strings.ReplaceAttachmentLabel, Strings.RemoveAttachment] : [Strings.CopyValueMenu, Strings.TypeMenuItem, Strings.DeleteField];

        FocusRow();
        Assert.Empty(ofRow.Except(Runnable()));

        Click(shell, "two", modifiers: RawInputModifiers.Shift);
        FocusRow();

        Assert.Equal(_three, Titles(entries.Chosen));
        Assert.Empty(Runnable().Except([Strings.Duplicate]));

        void FocusRow()
        {
            var row = shell.Window.GetVisualDescendants().OfType<FieldRow>()
                .Single(row => row.IsEffectivelyVisible && (attachment ? row.DataContext is EntryAttachmentRow : row.DataContext is EntryFieldRow { Name: "Region" }));
            Assert.True(row.Focus());
            shell.Settle();
        }

        List<string> Runnable() => [.. commands.Where(command => command.CanRun()).Select(command => command.Header)];
    });

    private static IEnumerable<AppCommand> Commands(IEnumerable<AppMenuEntry> entries) =>
        entries.SelectMany(entry => entry switch
        {
            AppCommand command => [command],
            AppSubmenu submenu => Commands(submenu.Entries()),
            _ => Enumerable.Empty<AppCommand>(),
        });

    /// <summary>No key or menu bar command copies or shares the open item's value while several are highlighted, held down or not.</summary>
    [Theory]
    [InlineData(PhysicalKey.C, true, false)]
    [InlineData(PhysicalKey.C, true, true)]
    [InlineData(PhysicalKey.T, true, false)]
    [InlineData(PhysicalKey.Enter, false, false)]
    public Task No_key_copies_from_one_of_several_highlighted_items(PhysicalKey key, bool command, bool shift) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = Highlight(shell, "one", "two");
        var held = (command ? Chords : RawInputModifiers.None) | (shift ? RawInputModifiers.Shift : RawInputModifiers.None);

        shell.Window.KeyPressQwerty(key, held);
        shell.Window.KeyPressQwerty(key, held);
        shell.Window.KeyReleaseQwerty(key, held);
        shell.Settle();

        Assert.Equal(0, shell.Clipboard.SetCount);
        string[] oneOnly = [Strings.Copy, Strings.CopyUsername, Strings.CopyPassword, Strings.CopyTheTOTPCode, Strings.CopyUrl, Strings.CopyReference, Strings.Share];

        if (entries.Chosen.Count > 1)
        {
            Assert.All(shell.Commands.All.Where(entry => oneOnly.Contains(entry.Header)), entry => Assert.False(entry.CanRun(), entry.Header));
        }

        // The same keys copy again from the one item chosen, and from no other.
        Click(shell, "two");
        shell.Window.KeyPressQwerty(key, held);
        shell.Window.KeyReleaseQwerty(key, held);
        shell.Settle();
        Assert.Equal(1, shell.Clipboard.SetCount);

        if (key != PhysicalKey.T)
        {
            Assert.Equal(shift ? "two-user" : "two-password", shell.Clipboard.Content);
        }
    });

    /// <summary>A right-click on a row outside the highlighted ones, or with one other item open, acts on the row clicked, never on the item that was open.</summary>
    [Theory]
    [InlineData("two")]
    [InlineData("one")]
    public Task Every_entry_acts_on_the_row_clicked(string last) => HeadlessSession.On(() =>
    {
        foreach (var (header, copied) in new[]
        {
            (Strings.CopyUsername, "four-user"), (Strings.CopyPassword, "four-password"), (Strings.CopyUrl, "https://four.example"), (Strings.CopyReference, "kp:///four?id="),
            (Strings.CopyTheTOTPCode, null), (Strings.History, null), (Strings.AddTag, null), (Strings.ImportAsVariablesEllipsis, null),
        })
        {
            using var shell = Shell();
            var entries = Highlight(shell, "one", last);
            var before = entries.Detail;
            RightClick(shell, "four");
            Assert.Equal(["four"], Titles(entries.Chosen));
            Pick(shell, header);

            if (header == Strings.ImportAsVariablesEllipsis)
            {
                Assert.IsNotType<EntriesViewModel>(shell.Shell.Content);
                continue;
            }

            Assert.NotSame(before, entries.Detail);
            Assert.Equal("four", entries.Detail!.Name.Title);
            Assert.Equal(header == Strings.History, entries.Detail.History.IsOpen);
            Assert.Equal(header == Strings.AddTag, entries.Detail.IsEditing);

            if (copied is not null)
            {
                // A reference carries the item's permanent ID too.
                var id = header == Strings.CopyReference ? shell.Session.Read(vault => vault.EntryUuid(new EntryName(string.Empty, "four")), null) : null;
                Assert.Equal(copied + id, shell.Clipboard.Content);
            }
            else if (header == Strings.CopyTheTOTPCode)
            {
                Assert.Equal(1, shell.Clipboard.SetCount);
            }
        }
    });

    /// <summary>Holding Duplicate's or Move to Trash's key acts once, and a second press acts again.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task A_held_key_acts_once_on_every_highlighted_item(bool delete, bool several) => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        var entries = Highlight(shell, "one", several ? "two" : "one");
        var chosen = several ? 3 : 1;
        var before = Live(shell);
        var (key, held) = !delete ? (PhysicalKey.D, Chords) : OperatingSystem.IsMacOS() ? (PhysicalKey.Backspace, Chords) : (PhysicalKey.Delete, RawInputModifiers.None);

        for (var repeat = 0; repeat < 4; repeat++)
        {
            shell.Window.KeyPressQwerty(key, held);
            shell.Settle();
        }

        shell.Window.KeyReleaseQwerty(key, held);
        shell.Settle();
        Assert.Null(entries.Error);
        Assert.Equal(before.Count + (delete ? -chosen : chosen), Live(shell).Count);

        entries.UndoCommand.Press();
        shell.Settle();
        Assert.Equal(before, Live(shell));

        Click(shell, "four");
        shell.Window.KeyPressQwerty(key, held);
        shell.Window.KeyReleaseQwerty(key, held);
        shell.Settle();
        Assert.Equal(before.Count + (delete ? -1 : 1), Live(shell).Count);
    });

    /// <summary>A key let go while another window has the keyboard sends its release there, so coming back it acts at its next press.</summary>
    [Fact]
    public Task A_key_held_as_the_window_loses_the_keyboard_acts_at_its_next_press() => HeadlessSession.On(() =>
    {
        using var shell = Shell();
        _ = Highlight(shell, "one", "one");
        var before = Live(shell).Count;
        shell.Window.KeyPressQwerty(PhysicalKey.D, Chords);
        shell.Settle();
        shell.Window.KeyPressQwerty(PhysicalKey.D, Chords);
        shell.Settle();
        Assert.Equal(before + 1, Live(shell).Count);

        var other = new Window { Width = 200, Height = 100 };
        other.Show();
        WindowInput.PutInFront(other, shell.Window);
        WindowInput.PutInFront(shell.Window, other);
        other.Close();
        shell.Window.KeyPressQwerty(PhysicalKey.D, Chords);
        shell.Window.KeyReleaseQwerty(PhysicalKey.D, Chords);
        shell.Settle();

        Assert.Equal(before + 2, Live(shell).Count);
    });

    /// <summary>A lock during the change's own save lets it land whole; one while the change waits behind another save drops it whole and says so.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task A_lock_in_the_middle_leaves_every_item_changed_or_none(bool delete, bool saving) => HeadlessSession.On(async () =>
    {
        using var shell = Shell();
        var entries = Highlight(shell, "one", "two");
        var before = Live(shell);
        var path = shell.Session.VaultPath!;
        List<string?> lost = [];
        shell.Session.NotSavedAtLock += (_, dropped) =>
        {
            lock (lost)
            {
                lost.Add(dropped.Item);
            }
        };
        var act = delete ? entries.DeleteCommand : entries.DuplicateCommand;
        using var held = LockDuringASaveTests.Held.At(shell.Session.Unlocked!, "writing");
        var first = saving ? Task.CompletedTask : shell.Session.WriteAsync(vault => vault.AddTag(new EntryName(string.Empty, "four"), "first"), added => added);

        if (!saving)
        {
            held.WaitUntilReached();
        }

        var acting = act.ExecuteAsync(null);

        if (saving)
        {
            held.WaitUntilReached();
        }

        var locking = shell.Session.LockAsync(VaultLockReason.Manual);
        held.Release();
        await locking;
        await first;
        await acting;
        await shell.Session.WritingAsync(() => true);

        Assert.Equal(saving ? [] : ["3 items"], lost);
        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        var changed = delete
            ? before.Where(item => item is "|four" or "|github")
            : before.Concat(["|one (copy)", "|two (copy)", "Work|three (copy)"]).Order(StringComparer.Ordinal);
        Assert.Equal(saving ? changed : before, Live(reopened));
        Assert.Equal(saving && delete ? 3 : 0, reopened.ReadRecycled().Count);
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

        Click(shell, "github", modifiers: Command);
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

    private static RenderedShell Shell(bool trash = true, Action<Vault>? seed = null, FakeVaultFilePicker? picker = null) => new("keypaste-several-items-", vault =>
    {
        foreach (var title in new[] { "one", "two", "three", "four" })
        {
            var group = title == "three" ? "Work" : string.Empty;
            vault.AddEntry(new VaultEntry { Title = title, Username = $"{title}-user", Password = $"{title}-password", Url = $"https://{title}.example", Notes = "A=1", GroupPath = group });
            vault.SetTotp(new EntryName(group, title), "GEZDGNBVGY3TQOJQ");
        }

        vault.SetRecyclesDeletedEntries(trash);
        seed?.Invoke(vault);
    }, picker: picker);

    // The project the window's vault starts with keeps its variables on an item of its own.
    private static List<string> Titles(IEnumerable<EntryRow> rows) => [.. rows.Select(row => row.Title).Where(title => title != "variables").Order(StringComparer.Ordinal)];

    private static RawInputModifiers Chords => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    // What a list adds a row with, which the headless window has as Ctrl on every platform.
    private static RawInputModifiers Command => (RawInputModifiers)Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers;

    private static List<string> Shown(IEnumerable<object?> rows) => [.. rows.OfType<MenuItem>().Where(row => row.IsVisible).Select(row => (string)row.Header!)];

    private static List<string> Live(RenderedShell shell) => Live(shell.Session.Unlocked!);

    private static List<string> Live(Vault vault) =>
        [.. vault.ReadEntries().Select(entry => $"{entry.GroupPath}|{entry.Title}").Where(path => !path.StartsWith("env/", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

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
