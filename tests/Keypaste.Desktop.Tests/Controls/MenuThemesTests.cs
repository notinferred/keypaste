using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>How a menu draws its rows, including what its control template draws over a row's own colours.</summary>
[Trait("Level", "UI")]
public sealed class MenuThemesTests
{
    [Fact]
    public Task A_menu_insets_its_rows_and_lines_up_their_icons_and_words() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-menu-inset-");
        shell.OpenPane();
        var (menu, _) = shell.OpenMenu("EntryMenu");
        var presenter = Menus.Presenter(menu);
        var first = Menus.Item(menu, "HistoryToggle");
        var icon = Assert.IsType<KpIcon>(first.Icon);
        var label = Label(first);
        Assert.Equal(new Point(7, 7), first.TranslatePoint(default, presenter));
        Assert.Equal(28, first.Bounds.Height);
        Assert.Equal(14, icon.Size);
        Assert.Equal(10, icon.TranslatePoint(default, first)!.Value.X);
        Assert.Equal(33, label.TranslatePoint(default, first)!.Value.X);
        Assert.Equal(13, label.FontSize);
        Assert.Equal(new CornerRadius(6), Fill(first).CornerRadius);
    });

    [Fact]
    public Task Pointing_lights_a_row_and_keeps_a_destructive_action_red_and_an_unavailable_one_dim() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-menu-state-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(entry => entry.Title == "github");
        RenderedShell.Drain();
        var (menu, window) = shell.OpenMenu("EntryMenu");
        var normal = Menus.Item(menu, "DuplicateEntry");
        var danger = Menus.Item(menu, "DeleteEntry");
        var unavailable = Menus.Item(menu, "ImportAsVariables");
        Assert.False(unavailable.IsEffectivelyEnabled);
        WindowInput.Hover(window, normal);
        AssertTone(normal, "KpInk", "KpAccent");
        AssertColor(normal, "KpSel", Fill(normal).Background);
        WindowInput.Hover(window, danger);
        AssertTone(normal, "KpText2", "KpMuted");
        AssertTone(danger, "KpDanger", "KpDanger");
        AssertColor(danger, "KpSel", Fill(danger).Background);
        WindowInput.Hover(window, unavailable);
        AssertTone(unavailable, "KpDim", "KpDim");
    });

    [Fact]
    public Task The_chosen_kind_keeps_its_mark_when_the_pointer_moves() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-menu-choice-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, window) = shell.OpenMenu("KindMenu");
        var chosen = Menus.Rows(menu).Single(row => row.IsChecked);
        var other = Menus.Rows(menu).First(row => row.Focusable && !row.IsChecked);
        WindowInput.Hover(window, other);
        AssertTone(chosen, "KpInk", "KpAccent");
        AssertColor(chosen, "KpSel", Fill(chosen).Background);
        AssertTone(other, "KpInk", "KpAccent");
        AssertColor(other, "KpSel", Fill(other).Background);
    });

    private static Border Fill(MenuItem row) => row.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_LayoutRoot");

    private static TextBlock Label(MenuItem row) => row.GetVisualDescendants().OfType<TextBlock>().Single(text => Equals(text.Text, row.Header));

    private static void AssertTone(MenuItem row, string words, string mark)
    {
        AssertColor(row, words, Label(row).Foreground);
        AssertColor(row, mark, Assert.IsType<KpIcon>(row.Icon).Foreground);
    }

    private static void AssertColor(Control control, string key, IBrush? brush)
    {
        Assert.True(control.TryFindResource(key, control.ActualThemeVariant, out var token));
        Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(token).Color, Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color);
    }
}
