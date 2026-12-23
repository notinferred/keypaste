using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// With an entry open, Items keeps its list and the entry side by side and whole at the main window's default size and its minimum, a comparison of two revisions
/// takes the whole view, where both cannot fit the entry replaces the list with a way back, and an Environments line keeps its remove button however narrow it is.
/// </summary>
/// <remarks>
/// Observed on Linux: in the default window the toolbar was wider than the list's column,
/// so the search box shrank under Add and the entry's title met Delete. Bounds are read from the window's own layout after a frame is drawn, as <see cref="RenderedShell"/> lays out any screen.
/// </remarks>
[Trait("Level", "UI")]
public sealed class EntriesViewLayoutTests
{
    /// <summary>Room for a few words of a search, the least that still reads as a search box.</summary>
    private const double _searchMinimum = 160d;

    /// <summary>Room for two rows, the least that still reads as a list.</summary>
    private const double _listMinimum = 100d;

    public static TheoryData<double, double, bool> Sizes => new()
    {
        { 1000, 680, false },
        { 960, 520, false },
        { 1000, 680, true },
        { 960, 520, true },
    };

    [Theory]
    [MemberData(nameof(Sizes))]
    public Task An_open_entry_leaves_the_list_and_the_entry_whole_and_apart(double width, double height, bool comparing) =>
        HeadlessSession.On(() =>
        {
            using var shell = new RenderedShell("keypaste-entries-layout-");
            shell.Window.Width = width;
            shell.Window.Height = height;
            var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
            entries.Selected = entries.Rows.Single(row => row.Title == "github");
            RenderedShell.Drain();

            if (comparing)
            {
                var history = entries.Detail!.History;
                history.ToggleCommand.Press();
                RenderedShell.Drain();
                history.Selected = history.Rows[0];
                RenderedShell.Drain();
            }

            shell.Frame();
            var at = $"{width}×{height}{(comparing ? ", comparing" : string.Empty)}";

            // The title bar's search is the only one.
            Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBox>(), box => box.Name == "Search");
            // The item's header, its title and its buttons, stays put while the pane scrolls, as opened history scrolls it, so the password is held only at rest.
            var controls = new Dictionary<string, Rect>
            {
                ["the entry's title"] = Bounds(shell, shell.Named<TextBlock>("EntryTitle")),
            };

            // History's header holds only Back to fields (208). A hidden button keeps the size it last had, so its place says nothing; each
            // button is measured where it shows and asserted away where it doesn't.
            string[] buttons = ["EditItem", "ShareItem", "FavoriteItem", "EntryMenu"];
            if (comparing)
            {
                Assert.All(buttons, name => Assert.False(shell.Named<Button>(name).IsEffectivelyVisible, $"{name} shows over the history at {at}"));
                controls["Back to fields"] = Bounds(shell, shell.Named<Button>("BackToFields"));
            }
            else
            {
                controls["Edit"] = Bounds(shell, shell.Named<Button>("EditItem"));
                controls["Share"] = Bounds(shell, shell.Named<Button>("ShareItem"));
                controls["the favourite button"] = Bounds(shell, shell.Named<Button>("FavoriteItem"));
                controls["the entry's menu"] = Bounds(shell, shell.Named<Button>("EntryMenu"));
                controls["the password"] = Bounds(shell, shell.Named<CopyableValue>("CopyPasswordValue"));
            }

            var rows = shell.Named<ListBox>("Rows");
            var pane = Bounds(shell, shell.Named<ContentControl>("EntryPane"));
            var content = Bounds(shell, shell.Root);

            Assert.Equal(width, shell.Window.Bounds.Width);
            Assert.True(content.Contains(pane), $"the entry's pane {pane} leaves the window's content {content} at {at}");

            var panes = new Dictionary<string, Rect> { ["the entry's pane"] = pane };

            // History opens beside the list, which stays.
            var list = Bounds(shell, rows);
            var search = Bounds(shell, shell.Named<TextBox>("TitleSearch"));
            panes["the list"] = list;
            controls["Search"] = search;
            controls["New"] = Bounds(shell, shell.Named<Button>("NewButton"));
            Assert.True(search.Width >= _searchMinimum, $"the search box is {search.Width:0} px wide at {at}");
            Assert.Equal(shell.Named<ListDetail>("Split").ListWidth, shell.Named<Border>("ListColumn").Bounds.Width, 0.5);
            Assert.True(list.Height >= _listMinimum, $"the list is {list.Height:0} px tall at {at}");
            Assert.True(list.Right <= pane.Left, $"the list {list} is not left of the entry {pane} at {at}");

            // The web address fits the entry's width.
            var copy = Bounds(shell, shell.Named<CopyableValue>("CopyUrl"));
            Assert.True(pane.Left <= copy.Left && copy.Right <= pane.Right, $"the web address row leaves the entry {pane} at {at}");

            Assert.False(shell.Named<Button>("BackToList").IsEffectivelyVisible, $"a Back shows beside the list at {at}");

            foreach (var (name, bounds) in controls)
            {
                Assert.True(content.Contains(bounds), $"{name} at {bounds} leaves the window's content {content} at {at}");
            }

            AssertApart(controls, at);
            AssertApart(panes, at);
        });

    /// <summary>With no room for both, a new item's form replaces the list with nothing chosen before it, and the back arrow returns.</summary>
    [Fact]
    public Task Where_both_cannot_fit_a_new_items_form_replaces_the_list() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-entries-single-new-");
        shell.Window.Width = 720;
        shell.Window.Height = 520;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();

        entries.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        shell.Frame();

        Assert.False(shell.Named<ListBox>("Rows").IsEffectivelyVisible);
        Assert.True(shell.Window.GetVisualDescendants().OfType<NewItemSheet>().Single().IsEffectivelyVisible);

        shell.Tap(shell.Named<Button>("BackToList"));
        RenderedShell.Drain();
        shell.Frame();

        Assert.False(entries.IsAdding);
        Assert.True(shell.Named<ListBox>("Rows").IsEffectivelyVisible);
    });

    /// <summary>Under 860 wide, the list stands alone until an item is chosen, the item replaces it with a back arrow, and the arrow returns.</summary>
    [Theory]
    [InlineData(820, 520)]
    [InlineData(859, 680)]
    public Task Where_both_cannot_fit_the_entry_replaces_the_list_with_a_Back(double width, double height) =>
        HeadlessSession.On(() =>
        {
            using var shell = new RenderedShell("keypaste-entries-single-");
            shell.Window.Width = width;
            shell.Window.Height = height;
            var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
            shell.Frame();
            var rows = shell.Named<ListBox>("Rows");
            var back = shell.Named<Button>("BackToList");
            var at = $"{width}×{height}";

            Assert.Equal(width, shell.Window.Bounds.Width);
            Assert.True(rows.IsEffectivelyVisible, $"the list is away with nothing chosen at {at}");
            Assert.False(back.IsEffectivelyVisible);

            entries.Selected = entries.Rows.Single(row => row.Title == "github");
            RenderedShell.Drain();
            shell.Frame();

            Assert.False(rows.IsEffectivelyVisible, $"the list stayed beside an entry with no room at {at}");
            Assert.True(shell.Named<ContentControl>("EntryPane").IsEffectivelyVisible);
            Assert.True(back.IsEffectivelyVisible, $"no way back at {at}");

            var content = Bounds(shell, shell.Root);
            Assert.True(content.Contains(Bounds(shell, shell.Named<Button>("EntryMenu"))), $"the entry's menu leaves the window at {at}");
            Assert.True(content.Contains(Bounds(shell, shell.Named<CopyableValue>("CopyPasswordValue"))), $"the password's row leaves the window at {at}");

            shell.Tap(back);
            RenderedShell.Drain();
            shell.Frame();

            Assert.Null(entries.Detail);
            Assert.True(rows.IsEffectivelyVisible);
            Assert.False(back.IsEffectivelyVisible);
        });

    [Theory]
    [InlineData(32)]
    [InlineData(120)]
    public Task An_environment_lines_words_stay_inside_however_narrow(double width) =>
        HeadlessSession.On(() =>
        {
            using var shell = new RenderedShell("keypaste-entries-environment-", vault =>
                vault.AddTag(new EntryName(string.Empty, "github"), "env:a-project-whose-name-runs-on-and-on:production"));
            var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
            entries.Selected = entries.Rows.Single(row => row.Title == "github");
            RenderedShell.Drain();
            var lines = shell.Named<ItemsControl>("EnvironmentLines");
            lines.Width = width;
            shell.Frame();

            Assert.All(
                lines.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible),
                text => Assert.True(Bounds(shell, lines).Contains(Bounds(shell, text)), $"'{text.Text}' at {Bounds(shell, text)} leaves its line {Bounds(shell, lines)} at {width}"));
        });

    private static void AssertApart(Dictionary<string, Rect> placed, string at)
    {
        foreach (var (first, a) in placed)
        {
            foreach (var (second, b) in placed.Where(pair => string.CompareOrdinal(pair.Key, first) > 0))
            {
                Assert.False(a.Intersects(b), $"{first} {a} overlaps {second} {b} at {at}");
            }
        }
    }

    private static Rect Bounds(RenderedShell shell, Control control) =>
        new(control.TranslatePoint(default, shell.Window)!.Value, control.Bounds.Size);
}
