using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// The sidebar's order as it is drawn: the vault's own places, a line, Projects and Folders, then a line over Security, Agents and Settings,
/// which stay as the places above them scroll; the icon rail keeps the same order and lines.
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

        Assert.Equal(2, lines.Count);
        Assert.InRange(lines[0].Y - trash.Bottom, 9.5, 10.5);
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
        var entries = shell.Show<EntriesViewModel>(Keypaste.Desktop.Navigation.DestinationKind.Entries);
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
}
