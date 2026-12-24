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
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>Several items chosen in Trash: the detail says how many, and Restore and Delete forever, there and in a row's menu, act on them all.</summary>
[Trait("Level", "UI")]
public sealed class TrashSeveralTests
{
    private static RenderedShell WithTrash() => new("keypaste-trash-several-", vault =>
    {
        foreach (var title in new[] { "one", "two", "three", "four", "five" })
        {
            vault.AddEntry(new VaultEntry { Title = title, Password = RenderedShell.Current });
            vault.RemoveEntry(new EntryName(string.Empty, title));
        }
    });

    private static IEnumerable<T> Shown<T>(Visual root)
        where T : Control => root.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible);

    private static void Click(RenderedShell shell, TrashRow row, MouseButton button = MouseButton.Left, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var container = shell.Named<ListBox>("TrashRows").ContainerFromItem(row)!;
        var at = container.TranslatePoint(new Point(40, container.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(at, button, modifiers);
        shell.Window.MouseUp(at, button, modifiers);
        shell.Settle();
    }

    private static TrashViewModel Choose(RenderedShell shell, int count)
    {
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        Click(shell, trash.Rows[0]);
        Click(shell, trash.Rows[count - 1], modifiers: RawInputModifiers.Shift);
        Assert.Equal(count, trash.SelectedRows.Count);
        return trash;
    }

    // Three of one name told apart by username, by website and by neither, and one of another name.
    private static RenderedShell WithSameNames() => new("keypaste-trash-same-names-", vault =>
    {
        foreach (var (folder, title, username, url) in ((string, string, string, string)[])
        [
            ("Work", "github.com", "sam@northwind.example", "https://github.com"),
            ("Work", "github.com", "deploy", "https://first.example/a"),
            ("Home", "github.com", "deploy", "https://second.example/b"),
            ("Home", "github.com", "", "https://robot:RobotsOwnPassword@github.example"),
            ("Home", "router", "admin", ""),
        ])
        {
            vault.AddEntry(new VaultEntry { GroupPath = folder, Title = title, Username = username, Password = RenderedShell.Current, Url = url });
            vault.RemoveEntry(new EntryName(folder, title));
        }
    });

    [Fact]
    public Task Items_of_one_name_say_what_tells_them_apart_in_the_list_the_question_and_what_follows() => HeadlessSession.On(async () =>
    {
        using var shell = WithSameNames();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        shell.Settle();
        var named = trash.Rows.Where(row => row.DisplayTitle == "github.com").ToList();
        var unsaid = Assert.Single(named, row => row.Tell == row.Summary);

        Assert.StartsWith("from Home \u00b7 ", unsaid.Tell, StringComparison.Ordinal);
        Assert.Equal(
            ["first.example", "sam@northwind.example", "second.example", unsaid.Tell],
            named.Select(row => row.Tell).Order(StringComparer.Ordinal).OrderBy(tell => tell == unsaid.Tell));
        Assert.Null(trash.Rows.Single(row => row.DisplayTitle == "router").Tell);
        Assert.Equal(trash.Rows.Select(row => row.Tell).OfType<string>(), Shown<TextBlock>(shell.Named<ListBox>("TrashRows")).Where(text => text.Name == "TrashTell").Select(text => text.Text));
        Assert.All(named.Where(row => row != unsaid), row => Assert.Contains(row.Tell!, row.ToString(), StringComparison.Ordinal));

        var chosen = trash.Rows.Where(row => row.Tell is not null).Take(2).ToList();
        Click(shell, chosen[0]);
        Click(shell, chosen[1], modifiers: RawInputModifiers.Shift);
        Assert.Equal(2, trash.SelectedRows.Count);
        shell.Tap(shell.Named<Button>("PurgeSeveral"));
        shell.Settle();
        Assert.Equal(chosen.Select(row => row.Tell), Shown<TextBlock>(shell.Named<SheetBox>("TrashConfirmationForm")).Where(text => text.Name == "ConfirmTell").Select(text => text.Text));
        shell.Tap(shell.Named<Button>("CancelTrashConfirmation"));
        shell.Settle();

        var sam = trash.Rows.Single(row => row.Tell == "sam@northwind.example");
        Click(shell, sam);
        await trash.RestoreCommand.ExecuteAsync(null);
        shell.Settle();
        Assert.Equal("github.com (sam@northwind.example) is back in Work.", trash.Notice);

        var alone = trash.Rows.Single(row => row.DisplayTitle == "router");
        Click(shell, alone);
        shell.Tap(shell.Named<Button>("PurgeButton"));
        shell.Settle();
        Assert.DoesNotContain(Shown<TextBlock>(shell.Named<SheetBox>("TrashConfirmationForm")), text => text.Name == "ConfirmTell");
        shell.Tap(shell.Named<Button>("ConfirmTrashConfirmation"));
        shell.Settle();
        Assert.Equal("router and its history are gone.", trash.Notice);
    });

    [Fact]
    public Task The_question_says_when_an_item_that_stays_looks_the_same() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-trash-look-alike-", vault =>
        {
            foreach (var title in new[] { "github.com", "github.com", "github.com\u200B", "github.com ", "router" })
            {
                vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = title, Username = "sam", Password = RenderedShell.Current, Url = "https://github.com" });
                vault.RemoveEntry(new EntryName("Work", title));
            }
        });
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        shell.Settle();
        var alike = trash.Rows.Where(row => row.DisplayTitle == "github.com").ToList();
        Assert.Equal(4, alike.Count);

        // A minute that turned while the items went tells some apart, as it should.
        var same = alike.GroupBy(row => row.Tell).MaxBy(group => group.Count())!.ToList();
        Assert.InRange(same.Count, 2, 4);

        Assert.True(Says([same[0]]));
        Assert.Equal(same.Count > 2, Says(same.Take(2)));
        Assert.False(Says(alike));
        Assert.False(Says(trash.Rows.Where(row => row.DisplayTitle == "router")));

        bool Says(IEnumerable<TrashRow> chosen)
        {
            trash.SelectedRows.Clear();
            chosen.ToList().ForEach(trash.SelectedRows.Add);
            shell.Settle();
            trash.PurgeCommand.Press();
            shell.Settle();
            var said = Shown<TextBlock>(shell.Named<SheetBox>("TrashConfirmationForm")).Any(text => text.Text == "Another deleted item looks the same.");
            shell.Tap(shell.Named<Button>("CancelTrashConfirmation"));
            shell.Settle();
            return said;
        }
    });

    [Fact]
    public Task Several_chosen_are_counted_in_the_details_place_and_asked_about_once() => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        var trash = Choose(shell, 3);
        var asked = trash.Rows.Take(3).ToList();

        Assert.Equal("3 items selected", Shown<EmptyState>(shell.Window).Single().Text);
        Assert.False(shell.Named<Button>("PurgeButton").IsEffectivelyVisible);
        shell.Tap(shell.Named<Button>("PurgeSeveral"));
        shell.Settle();

        var form = shell.Named<SheetBox>("TrashConfirmationForm");
        Assert.True(form.IsEffectivelyVisible);
        Assert.Equal(["Delete 3 items forever?", "These items and their history are erased from vault. This can't be undone.", .. asked.SelectMany(row => new[] { row.DisplayTitle, row.Age }), "Cancel", "Delete 3 items forever"], Shown<TextBlock>(form).Select(text => text.Text));
        Assert.Equal(asked.Select(row => row.KindIcon), Shown<ItemsControl>(form).Single().GetVisualDescendants().OfType<KpIcon>().Select(icon => icon.Icon));
        Assert.True(shell.Named<Button>("CancelTrashConfirmation").IsFocused, "Cancel does not hold the keyboard");

        // Return presses Cancel, and Esc does the same.
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.False(trash.IsConfirming);
        Assert.Equal(5, trash.Rows.Count);
        shell.Tap(shell.Named<Button>("PurgeSeveral"));
        shell.Settle();
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.False(trash.IsConfirming);
        Assert.Equal(3, trash.SelectedRows.Count);

        shell.Tap(shell.Named<Button>("PurgeSeveral"));
        shell.Settle();
        shell.Tap(shell.Named<Button>("ConfirmTrashConfirmation"));
        shell.Settle();

        Assert.Equal("3 items and their history are gone.", trash.Notice);
        Assert.Equal(2, trash.Rows.Count);
        Assert.False(shell.Named<EmptyState>("SeveralChosen").IsEffectivelyVisible);
    });

    /// <summary>Past three, the question names three and counts the rest, so its buttons stay where they are however many go.</summary>
    [Fact]
    public Task The_question_names_three_and_counts_the_rest() => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        Choose(shell, 5);

        shell.Tap(shell.Named<Button>("PurgeSeveral"));
        shell.Settle();

        var form = shell.Named<SheetBox>("TrashConfirmationForm");
        Assert.Equal(3, shell.Named<ItemsControl>("TrashConfirmRows").ItemCount);
        Assert.Contains(Shown<TextBlock>(form), text => text.Text == "and 2 more");
        Assert.Contains(Shown<TextBlock>(form), text => text.Text == "Delete 5 items forever");
    });

    /// <summary>A width that swaps the list for the detail, and back, leaves the keyboard on the question asked over both.</summary>
    [Fact]
    public Task Resizing_the_window_leaves_the_keyboard_in_the_question() => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        Click(shell, trash.Rows[0]);
        shell.Tap(shell.Named<Button>("PurgeButton"));
        shell.Settle();

        foreach (var (width, showsBack) in new[] { (720d, true), (1280d, false) })
        {
            shell.Window.Width = width;
            shell.Settle();
            Assert.Equal(showsBack, shell.Named<ListDetail>("Split").ShowsBack);
            Assert.True(shell.Named<Button>("CancelTrashConfirmation").IsFocused, $"the keyboard left the question at {width}");
        }

        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.False(trash.IsConfirming);
    });

    /// <summary>A save that fails leaves the question open with every item still in Trash, and the notice saying why clear of its buttons.</summary>
    [Fact]
    public Task A_save_that_fails_says_so_over_the_question() => HeadlessSession.On(() =>
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a folder is made unwritable by its Unix mode; FailedSaveTests covers Windows");
        using var shell = WithTrash();
        var trash = Choose(shell, 3);
        var folder = Path.GetDirectoryName(shell.Session.VaultPath)!;
        SetMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        shell.Tap(shell.Named<Button>("PurgeSeveral"));
        shell.Settle();
        // A refused save waits between its attempts.
        using (new Timer(_ => shell.SessionClock.Advance(TimeSpan.FromMilliseconds(100)), null, 0, 5))
        {
            shell.Tap(shell.Named<Button>("ConfirmTrashConfirmation"));
        }

        Assert.True(trash.HasError, "a failed save said nothing");
        shell.Settle();

        var notice = Shown<ToastBox>(shell.Window).Single(box => box.Message == trash.Error);
        var form = shell.Named<SheetBox>("TrashConfirmationForm");
        Assert.True(form.IsEffectivelyVisible);
        Assert.True(notice.TranslatePoint(default, shell.Window)!.Value.Y >= form.TranslatePoint(new Point(0, form.Bounds.Height), shell.Window)!.Value.Y, "the notice covers the question");
        Assert.Equal(5, trash.Rows.Count);
        Assert.Equal(5, shell.Session.Unlocked!.ReadRecycled().Count);

        SetMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        shell.Tap(shell.Named<Button>("ConfirmTrashConfirmation"));
        Eventually.Holds(() => { RenderedShell.Drain(); return trash.Rows.Count == 2; }, TimeSpan.FromSeconds(10), "the answer could not be given again");
    });

    /// <summary>A lock takes the question away with the vault: its answer, given late, deletes nothing.</summary>
    [Fact]
    public Task A_lock_with_the_question_open_deletes_nothing() => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        var trash = Choose(shell, 3);
        var path = shell.Session.VaultPath!;
        shell.Tap(shell.Named<Button>("PurgeSeveral"));
        shell.Settle();
        Assert.True(trash.IsConfirming);

        shell.PressLock();
        Assert.False(trash.IsConfirming);
        Assert.False(trash.ConfirmPurgeCommand.CanExecute(null));
        trash.ConfirmPurgeCommand.Execute(null);
        RenderedShell.Drain();

        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(5, reopened.ReadRecycled().Count);
    });

    /// <summary>With two vaults open, the answer reaches only the vault that was asked about, and only while the question about it shows.</summary>
    [Theory]
    [InlineData("the other locks", 2)]
    [InlineData("the other is chosen", 5)]
    [InlineData("this one locks", 5)]
    public Task A_second_vault_never_changes_what_the_question_deletes(string meanwhile, int left) => HeadlessSession.On(async () =>
    {
        static void Fill(Vault vault)
        {
            foreach (var title in new[] { "one", "two", "three", "four", "five" })
            {
                vault.AddEntry(new VaultEntry { Title = title, Password = RenderedShell.Current });
                vault.RemoveEntry(new EntryName(string.Empty, title));
            }
        }

        using var shell = new RenderedShell("keypaste-trash-two-vaults-", Fill, secondVault: "other", seedSecond: Fill);
        var trash = Choose(shell, 3);
        var path = shell.Session.VaultPath!;
        var asked = trash.SelectedRows.OfType<TrashRow>().Select(row => row.Title).ToList();
        shell.Tap(shell.Named<Button>("PurgeSeveral"));
        shell.Settle();

        var other = shell.Shell.VaultMenuRows.Single(row => row.Title == "other");
        var mine = shell.Shell.VaultMenuRows.Single(row => row.Title != "other");

        switch (meanwhile)
        {
            case "the other locks":
                await shell.Shell.LockAloneAsync(other.Vault);
                break;
            case "the other is chosen":
                shell.Shell.ShowVaultFromMenuCommand.Execute(other);
                break;
            default:
                await shell.Shell.LockAloneAsync(mine.Vault);
                break;
        }

        shell.Settle();
        Assert.Equal(left == 2, trash.IsConfirming && shell.Window.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "ConfirmTrashConfirmation" && button.IsEffectivelyVisible));
        trash.ConfirmPurgeCommand.Execute(null);
        shell.Settle();

        using (var first = ClaimedVault.Open(path, RenderedShell.Master))
        {
            Assert.Equal(left, first.ReadRecycled().Count);
            Assert.Equal(left == 5, asked.TrueForAll(title => first.ReadRecycled().Any(row => row.Title == title)));
        }

        using var second = ClaimedVault.Open(Path.Combine(shell.Home, "other.kdbx"), RenderedShell.Master);
        Assert.Equal(5, second.ReadRecycled().Count);
    });

    /// <summary>A right-click on a chosen row keeps them all chosen, and one on another row chooses that row alone.</summary>
    [Fact]
    public Task A_chosen_rows_menu_acts_on_every_chosen_row() => HeadlessSession.On(() =>
    {
        using var shell = WithTrash();
        var trash = Choose(shell, 3);

        Click(shell, trash.Rows[1], MouseButton.Right);
        Assert.Equal(3, trash.SelectedRows.Count);
        Pick(shell, "Delete forever");
        Assert.Equal("Delete 3 items forever?", trash.ConfirmTitle);
        trash.CancelConfirmCommand.Execute(null);
        shell.Settle();

        Click(shell, trash.Rows[1], MouseButton.Right);
        Pick(shell, "Restore");
        Assert.Equal("3 items are back.", trash.Notice);
        Assert.Equal(2, trash.Rows.Count);

        Click(shell, trash.Rows[0]);
        Click(shell, trash.Rows[1], MouseButton.Right);
        Pick(shell, "Delete forever");
        Assert.Equal([trash.Rows[1]], trash.ConfirmRows);
    });

    private static void SetMode(string folder, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, mode);
        }
    }

    private static void Pick(RenderedShell shell, string header)
    {
        var menu = shell.Named<ListBox>("TrashRows").GetVisualDescendants().OfType<Control>().Select(FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>().Single(menu => menu.IsOpen);
        menu.Items.OfType<MenuItem>().Single(item => item.Header as string == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        shell.Settle();
    }
}
