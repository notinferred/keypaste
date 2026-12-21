using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>How a menu draws its rows, including what its control template draws over a row's own colours.</summary>
[Trait("Level", "UI")]
public sealed class MenuThemesTests
{
    [Fact]
    public Task The_menu_sample_shows_its_last_action_without_scrolling() => HeadlessSession.On(() =>
    {
        var sample = ComponentSheet.Parts.Single(part => part.Id == "menu");
        var menu = Assert.IsType<MenuFlyoutPresenter>(sample.Build());
        var window = ComponentSheet.Cell(menu, sample.Width, sample.Height);
        window.Show();
        try
        {
            DrawnFrame.AssertDrawn(window);
            var last = Assert.IsType<MenuItem>(menu.Items[^1]);
            Assert.Equal("Move to Trash", Label(last).Text);
            var scroller = menu.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.True(scroller.Extent.Height <= scroller.Viewport.Height,
                $"Menu rows need {scroller.Extent.Height} px but only {scroller.Viewport.Height} px fit in the {menu.Bounds.Height} px frame.");
        }
        finally
        {
            window.Close();
        }
    });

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
        danger.IsEnabled = false;
        WindowInput.Hover(window, danger);
        AssertTone(danger, "KpDim", "KpDim");
    });

    [Fact]
    public Task The_keyboard_marks_the_current_kind_even_when_it_already_has_the_selection_fill() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-menu-focus-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("KindMenu");
        var chosen = Menus.Rows(menu).Single(row => row.IsChecked);
        var other = Menus.Rows(menu).First(row => row.Focusable && !row.IsChecked);
        var ring = Assert.IsType<BoxShadows>(chosen.FindResource(chosen.ActualThemeVariant, "KpFocusInset"));

        Assert.True(other.Focus(NavigationMethod.Tab));
        RenderedShell.Drain();
        AssertColor(chosen, "KpSel", Fill(chosen).Background);
        Assert.NotEqual(ring, Fill(chosen).BoxShadow);
        Assert.True(chosen.Focus(NavigationMethod.Tab));
        RenderedShell.Drain();
        AssertColor(chosen, "KpSel", Fill(chosen).Background);
        Assert.Equal(ring, Fill(chosen).BoxShadow);
        Assert.NotEqual(ring, Fill(other).BoxShadow);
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

    [Fact]
    public Task A_recent_search_lights_on_hover_and_on_Down_and_Forget_never_runs_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-menu-recent-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var host = (ISearchBarHost)shell.Shell;
        host.RememberSearch("mail");
        host.RememberSearch("stripe");
        var field = shell.Named<TextBox>("TitleSearch");
        field.Focus(NavigationMethod.Tab);
        shell.Settle();
        var recent = shell.Window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Classes.Contains("menu-row") && button.DataContext is SearchSuggestion { Text: "stripe" });
        var fill = recent.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");
        var forget = shell.Window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Name == "SuggestionAction" && button.DataContext == recent.DataContext);

        shell.Hover(recent);
        Assert.Equal(28, recent.Bounds.Height);
        AssertColor(recent, "KpSel", fill.Background);
        AssertColor(recent, "KpAccent", recent.GetVisualDescendants().OfType<KpIcon>().Single().Foreground);
        AssertColor(recent, "KpInk", recent.GetVisualDescendants().OfType<MatchText>().Single(text => text.Whole == "stripe").Foreground);
        shell.Hover(forget);
        AssertColor(recent, "KpSel", fill.Background);
        Assert.Equal(1, forget.Opacity);
        Assert.Equal(new Size(24, 24), forget.Bounds.Size);
        Assert.Equal(14, Assert.IsType<KpIcon>(forget.Content).Size);
        Assert.Equal("Remove from recent searches", AutomationProperties.GetName(forget));
        shell.Hover(field);
        shell.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        shell.Settle();
        Assert.True(field.IsFocused);
        Assert.Contains("active", recent.Classes);
        AssertColor(recent, "KpSel", fill.Background);
        Assert.Equal(1, forget.Opacity);

        shell.Tap(forget);
        Assert.True(field.IsFocused);
        Assert.DoesNotContain("stripe", host.RecentSearches);
        Assert.True(string.IsNullOrEmpty(field.Text));
        var remaining = shell.Window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Classes.Contains("menu-row") && button.DataContext is SearchSuggestion { Text: "mail" });
        shell.Tap(remaining);
        Assert.Equal("mail", field.Text);
        Assert.Equal("mail", shell.Shell.Search);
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
