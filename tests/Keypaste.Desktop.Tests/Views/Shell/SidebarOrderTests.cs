using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// The sidebar's order as it is drawn: the vault's own places, a line, Projects and Folders, then a line over Security, Agents and Settings,
/// which stay as the places above them scroll; the icon rail keeps the same order and lines under its vault and a line of its own.
/// </summary>
[Trait("Level", "UI")]
public sealed class SidebarOrderTests
{
    [Theory]
    [InlineData(1280, "Sidebar")]
    [InlineData(720, "Rail")]
    public Task A_line_sets_Projects_apart_from_Trash_and_the_foot_apart_from_a_list_that_scrolls(int width, string pane) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sidebar-order-", vault =>
        {
            for (var folder = 0; folder < 30; folder++)
            {
                vault.AddEntry(new VaultEntry { Title = "one", Password = "p", GroupPath = $"Folder {folder}" });
            }
        });
        shell.Window.Width = width;
        shell.Window.Height = 520;
        shell.Frame();

        var side = shell.Named<Border>(pane);
        var (nav, foot) = pane == "Rail" ? ("RailNav", "RailFoot") : ("Nav", "FootNav");
        var places = shell.Named<ListBox>(nav);
        var trash = Bounds(places.ContainerFromItem(shell.Shell.Place(ItemPlace.Trash))!);
        var projects = Bounds(places.ContainerFromItem(shell.Shell.Place(ItemPlace.Environments))!);
        var lines = side.GetVisualDescendants().OfType<Separator>().Where(line => line.IsEffectivelyVisible).Select(Bounds).OrderBy(line => line.Y).ToList();

        if (pane == "Rail")
        {
            // The rail's own line, between its vault and the first place.
            var first = Bounds(places.ContainerFromIndex(0)!);
            Assert.True(lines[0].Y > Bounds(shell.Named<Button>("RailVault")).Bottom && lines[0].Bottom < first.Y);
            Assert.Equal(lines[1].X, lines[0].X, 1);
            Assert.Equal(lines[1].Width, lines[0].Width, 1);
            lines.RemoveAt(0);
        }

        Assert.Equal(2, lines.Count);
        // The design's 10, and in the sidebar the 1 between its rows.
        var over = pane == "Rail" ? 10 : 11;
        Assert.InRange(lines[0].Y - trash.Bottom, over - 0.5, over + 0.5);
        Assert.True(lines[0].Bottom < projects.Bottom);
        Assert.InRange(Bounds(shell.Named<ListBox>(foot)).Y - lines[1].Bottom, 9.5, 10.5);
        Assert.Equal(lines[0].X, lines[1].X, 1);
        Assert.Equal(lines[0].Width, lines[1].Width, 1);

        // The end of the folders scrolls into view over a foot that hasn't moved.
        var scroller = places.GetVisualDescendants().OfType<ScrollViewer>().First();
        var was = Bounds(shell.Named<ListBox>(foot));
        scroller.ScrollToEnd();
        shell.Frame();
        Assert.Equal(was, Bounds(shell.Named<ListBox>(foot)));
        Assert.True(Bounds(places).Bottom <= lines[1].Y);
        Assert.Equal(pane == "Sidebar", scroller.Offset.Y > 0);

        Rect Bounds(Visual visual) => new(visual.TranslatePoint(default, shell.Root)!.Value, visual.Bounds.Size);
    });

    /// <summary>The first star puts Favorites in the sidebar and leaves the keyboard on the star.</summary>
    [Fact]
    public Task Starring_the_first_item_shows_Favorites_and_leaves_the_keyboard_on_the_star() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-first-star-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        shell.Frame();
        var star = shell.Named<Button>("FavoriteItem");
        star.Focus(NavigationMethod.Tab);

        for (var press = 0; press < 2; press++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            shell.Settle();
            shell.Frame();
            Assert.Equal(press == 0, shell.Shell.SidebarRows.Any(row => row is PlaceRow { Place: ItemPlace.Favorites }));
            Assert.Same(star, shell.Window.FocusManager?.GetFocusedElement());
        }
    });

    /// <summary>Leaving an empty Favorites by an arrow takes its row away under the keyboard, which goes on walking the places.</summary>
    [Theory]
    [InlineData(1280, "Nav")]
    [InlineData(720, "RailNav")]
    public Task Arrowing_off_an_empty_Favorites_keeps_the_keyboard_in_the_places(int width, string nav) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-leave-favorites-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "starred", Password = "p" });
            vault.AddTag(new EntryName(string.Empty, "starred"), Favorites.Tag);
        });
        shell.Window.Width = width;
        shell.Frame();
        shell.Shell.SelectedSidebarRow = shell.Shell.Place(ItemPlace.Favorites);
        shell.Settle();
        Write(shell, vault => vault.RemoveTags(new EntryName(string.Empty, "starred"), [Favorites.Tag]));
        Focus(shell, nav, ItemPlace.Favorites);

        Key(shell, PhysicalKey.ArrowDown);
        Assert.Equal(DestinationKind.Trash, shell.Shell.Current.Kind);
        Assert.DoesNotContain(shell.Shell.SidebarRows, row => row is PlaceRow { Place: ItemPlace.Favorites });
        AssertHeld(shell, nav, ItemPlace.Trash);

        Key(shell, PhysicalKey.ArrowUp);
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        AssertHeld(shell, nav, ItemPlace.All);
    });

    /// <summary>A star or an item that comes from elsewhere draws the places again, and the keyboard stays on the one it was on.</summary>
    [Theory]
    [InlineData(1280, "Nav")]
    [InlineData(720, "RailNav")]
    public Task A_place_that_comes_or_a_count_that_changes_leaves_the_keyboard_where_it_was(int width, string nav) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-count-under-keyboard-", vault => vault.AddEntry(new VaultEntry { Title = "starred", Password = "p" }));
        shell.Window.Width = width;
        shell.Frame();
        shell.Settle();

        Focus(shell, nav, ItemPlace.All);
        Key(shell, PhysicalKey.ArrowDown);
        AssertHeld(shell, nav, ItemPlace.Trash);
        Write(shell, vault => vault.AddTag(new EntryName(string.Empty, "starred"), Favorites.Tag));
        Assert.Contains(shell.Shell.SidebarRows, row => row is PlaceRow { Place: ItemPlace.Favorites });
        AssertHeld(shell, nav, ItemPlace.Trash);

        Key(shell, PhysicalKey.ArrowUp);
        AssertHeld(shell, nav, ItemPlace.Favorites);
        Key(shell, PhysicalKey.ArrowUp);
        AssertHeld(shell, nav, ItemPlace.All);
        var was = shell.Shell.Place(ItemPlace.All);
        Write(shell, vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "added elsewhere", Password = "p" });
            return true;
        });
        Assert.NotEqual(was, shell.Shell.Place(ItemPlace.All));
        AssertHeld(shell, nav, ItemPlace.All);
    });

    private static void Write(RenderedShell shell, Func<Vault, bool> change)
    {
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(change, changed => changed).Outcome);
        shell.Settle();
        shell.Frame();
    }

    private static void Focus(RenderedShell shell, string nav, ItemPlace place) =>
        Assert.True(shell.Named<ListBox>(nav).ContainerFromItem(shell.Shell.Place(place))!.Focus(NavigationMethod.Tab));

    private static void Key(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
        shell.Frame();
    }

    private static void AssertHeld(RenderedShell shell, string nav, ItemPlace place) =>
        Assert.Same(shell.Named<ListBox>(nav).ContainerFromItem(shell.Shell.Place(place)), shell.Window.FocusManager?.GetFocusedElement());
}
