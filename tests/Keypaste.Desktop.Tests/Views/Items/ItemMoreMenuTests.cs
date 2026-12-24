using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>The item's ⋯ menu as 311 draws it: Import as variables… after Move to…, Share on the header's own button instead.</summary>
[Trait("Level", "UI")]
public sealed class ItemMoreMenuTests
{
    [Fact]
    public Task The_menu_lists_its_rows_and_imports_an_items_dotenv_text_as_variables() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-more-", vault => vault.AddEntry(new VaultEntry { Title = "settings.env", Notes = "PORT=8080\n" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();

        var (menu, _) = shell.OpenMenu("EntryMenu");
        var rows = Menus.Rows(menu).Where(row => row.IsVisible).ToList();
        Assert.Equal(
            [Strings.History, Strings.AddTag, Strings.Duplicate, Strings.MoveToEllipsis, Strings.ImportAsVariablesEllipsis, Strings.CopyReference, entries.Detail!.DeleteLabel],
            rows.Select(row => row.Header as string));
        Assert.DoesNotContain(rows, row => row.Header as string == Strings.Share);

        // github holds no .env text: the row stays in its place and can't run.
        Assert.False(rows.Single(row => row.Name == "ImportAsVariables").IsEffectivelyEnabled);
        menu.Hide();
        shell.Settle();

        entries.Selected = entries.Rows.Single(row => row.Title == "settings.env");
        RenderedShell.Drain();
        (menu, _) = shell.OpenMenu("EntryMenu");
        var import = Menus.Rows(menu).Single(row => row.Name == "ImportAsVariables");
        Assert.True(import.IsEffectivelyEnabled);
        import.Command!.Execute(null);
        menu.Hide();
        shell.Settle();

        // With no project yet, the import starts with New project, as Import .env does.
        Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
    });

    /// <summary>Add tag is there only while the item shows no Tags row: a project's tag shows in Details, so an item with no other still offers it.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("env:billing:prod", true)]
    [InlineData("work", false)]
    [InlineData("env:", false)]
    public Task Add_tag_is_offered_only_while_the_item_shows_no_tags(string tag, bool offered) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-more-tag-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "Sample", Kind = ItemKind.Login });
            if (tag.Length > 0)
            {
                Assert.True(vault.AddTag(new EntryName(string.Empty, "Sample"), tag));
            }
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "Sample");
        RenderedShell.Drain();

        var (menu, _) = shell.OpenMenu("EntryMenu");

        Assert.Equal(offered, Menus.Rows(menu).Single(row => row.Name == "AddTagFromPane").IsVisible);
        Assert.Equal(!offered, entries.Detail!.ShowsTagsRow);
        menu.Hide();
    });

    /// <summary>A click on an item closes the New item form over it and chooses it, so a Command- or Ctrl-click then adds a second one to it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_click_that_closes_New_item_and_a_command_click_choose_both_items(bool typed) => HeadlessSession.On(() =>
    {
        using var shell = Three();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddCommand.Press();

        if (typed)
        {
            entries.NewItem!.Title = "typed";
        }

        shell.Settle();

        WindowInput.Tap(shell.Window, RowOf(shell, "first"));

        if (typed)
        {
            Assert.True(entries.IsAdding);
            shell.Shell.ConfirmDiscardCommand.Execute(null);
            shell.Settle();
        }

        Assert.False(entries.IsAdding);
        Assert.Equal(["first"], entries.Chosen.Select(row => row.Title));

        // The key a list adds a row with is the platform's, Command or Ctrl, and the drawn window's own here.
        var adds = (RawInputModifiers)Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers;
        var second = RowOf(shell, "second");
        var at = second.TranslatePoint(new Point(second.Bounds.Width / 2, second.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(at, MouseButton.Left, adds);
        shell.Window.MouseUp(at, MouseButton.Left, adds);
        RenderedShell.Drain();

        Assert.Equal(["first", "second"], entries.Chosen.Select(row => row.Title).Order(StringComparer.Ordinal));
        Assert.All([RowOf(shell, "first"), RowOf(shell, "second")], row => Assert.Contains(":selected", row.Classes));
    });

    /// <summary>With several rows highlighted, Move to Trash and Duplicate have no action for them all, so their keys do nothing rather than act on one.</summary>
    [Fact]
    public Task The_keys_do_nothing_while_several_items_are_highlighted() => HeadlessSession.On(() =>
    {
        using var shell = Three();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var list = shell.Named<ListBox>("Rows");
        WindowInput.Tap(shell.Window, RowOf(shell, "first"));
        var last = RowOf(shell, "second");
        var at = last.TranslatePoint(new Point(last.Bounds.Width / 2, last.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Window.MouseUp(at, MouseButton.Left, RawInputModifiers.Shift);
        RenderedShell.Drain();
        Assert.Equal(3, list.SelectedItems!.Count);
        var before = entries.Rows.Count;

        Press(shell.Window, delete: true);
        Press(shell.Window, delete: false);
        Assert.Equal((before, false), (entries.Rows.Count, entries.CanUndo));

        // One highlighted again: the key moves that one.
        WindowInput.Tap(shell.Window, RowOf(shell, "first"));
        Assert.Single(list.SelectedItems!);
        Press(shell.Window, delete: true);
        Assert.DoesNotContain(entries.Rows, row => row.Title == "first");
        Assert.Contains(entries.Rows, row => row.Title == "second");
    });

    /// <summary>While the ⋯ menu is open the keyboard is the menu's: neither key reaches the item behind it, and both act again once it closes.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_keys_leave_the_item_behind_its_open_menu_alone(bool delete) => HeadlessSession.On(() =>
    {
        using var shell = Three();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        WindowInput.Tap(shell.Window, RowOf(shell, "first"));
        var before = entries.Rows.Count;

        var (menu, drawn) = shell.OpenMenu("EntryMenu");
        Press(drawn, delete);
        Assert.True(menu.IsOpen);
        Press(shell.Window, delete);
        Assert.Equal((before, false), (entries.Rows.Count, entries.CanUndo));

        menu.Hide();
        Menus.WaitOutTheExit(menu);
        shell.Settle();
        Press(shell.Window, delete);
        Assert.Equal(delete ? before - 1 : before + 1, entries.Rows.Count);
    });

    private static RenderedShell Three() => new("keypaste-item-keys-", vault =>
    {
        vault.AddEntry(new VaultEntry { Title = "first" });
        vault.AddEntry(new VaultEntry { Title = "second" });
    });

    private static ListBoxItem RowOf(RenderedShell shell, string title) =>
        shell.Window.GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.IsEffectivelyVisible && item.DataContext is EntryRow row && row.Title == title);

    private static void Press(TopLevel window, bool delete)
    {
        var mac = OperatingSystem.IsMacOS();
        var (key, held) = delete
            ? mac ? (PhysicalKey.Backspace, RawInputModifiers.Meta) : (PhysicalKey.Delete, RawInputModifiers.None)
            : (PhysicalKey.D, mac ? RawInputModifiers.Meta : RawInputModifiers.Control);
        window.KeyPressQwerty(key, held);
        window.KeyReleaseQwerty(key, held);
        WindowInput.Drain();
    }
}
