using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>A change from elsewhere draws the list again with the keyboard on the row that held it and every chosen row chosen, and takes the keyboard from nothing else.</summary>
[Trait("Level", "UI")]
public sealed class ListKeepsItsPlaceTests
{
    [Theory]
    [InlineData(NavigationMethod.Tab)]
    [InlineData(NavigationMethod.Pointer)]
    public Task The_keyboard_stays_on_its_row(NavigationMethod how) => HeadlessSession.On(() =>
    {
        using var shell = Open();
        var row = Row(shell, "item 2");
        Assert.True(row.Focus(how));
        var ring = row.Classes.Contains(":focus-visible");

        ChangeElsewhere(shell);

        var focused = Assert.IsType<ListBoxItem>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.Equal("item 2", (focused.DataContext as EntryRow)?.Title);
        Assert.Equal(ring, focused.Classes.Contains(":focus-visible"));
    });

    [Fact]
    public Task Several_chosen_rows_stay_chosen_though_one_of_them_changed() => HeadlessSession.On(() =>
    {
        using var shell = Open();
        var list = ChooseThree(shell);
        var entries = shell.Shell.EntriesInView!;

        ChangeOneOfThem(shell);
        shell.Settle();

        Assert.Equal(["item 1", "item 2", "item 3"], Titles(entries.Chosen));
        Assert.Equal(["item 1", "item 2", "item 3"], Titles(list.Selection.SelectedItems.OfType<EntryRow>()));
        Assert.Equal(("item 2", "renamed"), (entries.Selected?.Title, entries.Detail?.Username));
    });

    [Fact]
    public Task A_row_chosen_right_after_the_change_is_the_only_one_chosen_and_the_keyboard_is_not_taken_back() => HeadlessSession.On(() =>
    {
        using var shell = Open();
        var list = ChooseThree(shell);
        Assert.True(Row(shell, "item 2").Focus(NavigationMethod.Tab));
        var entries = shell.Shell.EntriesInView!;

        ChangeOneOfThem(shell);
        list.SelectedItem = entries.Rows.Single(row => row.Title == "github");
        shell.Settle();

        Assert.Equal(["github"], Titles(entries.Chosen));
        Assert.Equal(["github"], Titles(list.Selection.SelectedItems.OfType<EntryRow>()));
        Assert.NotEqual("item 2", ((shell.Window.FocusManager!.GetFocusedElement() as ListBoxItem)?.DataContext as EntryRow)?.Title);
    });

    [Fact]
    public Task The_keyboard_stays_in_the_item_and_in_the_search() => HeadlessSession.On(() =>
    {
        using var shell = Open();

        foreach (var control in new Control[] { shell.Named<Button>("EditItem"), shell.Named<TextBox>(Desktop.Views.Shell.ShellView.SearchName) })
        {
            Assert.True(control.Focus(NavigationMethod.Tab));
            ChangeElsewhere(shell);
            Assert.Same(control, shell.Window.FocusManager!.GetFocusedElement());
        }
    });

    private static RenderedShell Open()
    {
        var shell = new RenderedShell("keypaste-place-", vault =>
        {
            foreach (var number in Enumerable.Range(1, 3))
            {
                vault.AddEntry(new VaultEntry { Title = $"item {number}", Username = "maya", Password = "x-secret" });
            }
        });
        shell.Window.Width = 1280;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "item 2");
        shell.Settle();
        return shell;
    }

    private static int _changes;

    // What the shell does once a merge, a browser, an agent or a terminal has changed the vault.
    private static void ChangeElsewhere(RenderedShell shell)
    {
        var title = $"elsewhere {Interlocked.Increment(ref _changes)}";
        shell.Session.Unlocked!.AddEntry(new VaultEntry { Title = title, Password = "y-secret" });
        shell.Shell.EntriesInView!.ShowChangeFromElsewhere();
        shell.Settle();
        Assert.Contains(shell.Shell.EntriesInView!.Rows, row => row.Title == title);
    }

    private static ListBoxItem Row(RenderedShell shell, string title) =>
        shell.Named<ListBox>("Rows").GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.IsEffectivelyVisible && row.DataContext is EntryRow item && item.Title == title);

    private static ListBox ChooseThree(RenderedShell shell)
    {
        var list = shell.Named<ListBox>("Rows");
        list.Selection.Select(list.IndexFromContainer(Row(shell, "item 1")));
        list.Selection.Select(list.IndexFromContainer(Row(shell, "item 3")));
        RenderedShell.Drain();
        Assert.Equal(["item 1", "item 2", "item 3"], Titles(shell.Shell.EntriesInView!.Chosen));
        return list;
    }

    private static void ChangeOneOfThem(RenderedShell shell)
    {
        shell.Session.Unlocked!.UpdateEntry(new VaultEntry { Title = "item 2", Username = "renamed", Password = "x-secret" });
        shell.Shell.EntriesInView!.ShowChangeFromElsewhere();
    }

    private static IEnumerable<string> Titles(IEnumerable<EntryRow> rows) => rows.Select(row => row.Title).Order(StringComparer.Ordinal);
}
