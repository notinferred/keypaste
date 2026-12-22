using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A recycled row takes its current item's keyboard, heading and selection behaviour.</summary>
[Trait("Level", "UI")]
public sealed class ListRowTests
{
    [Theory]
    [InlineData("nav-row-selected", "layers", 28)]
    [InlineData("list-row-selected", "database", 30)]
    public Task The_component_sheet_uses_the_list_container_and_selected_icon(string id, string icon, int height) => HeadlessSession.On(() =>
    {
        var part = ComponentSheet.Parts.Single(part => part.Id == id);
        var list = Assert.IsType<ListBox>(part.Build());
        var window = new Window { Content = list, Width = part.Width, Height = part.Height };
        window.Show();
        DrawnFrame.AssertDrawn(window);

        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.True(row.IsSelected);
        Assert.Equal(height, row.Bounds.Height);
        var glyph = row.GetVisualDescendants().OfType<KpIcon>().Single();
        Assert.Equal(icon, glyph.Icon);
        Assert.True(window.TryFindResource("KpAccent", window.ActualThemeVariant, out var token));
        Assert.Equal(((ISolidColorBrush)token!).Color, ((ISolidColorBrush)glyph.Foreground!).Color);
        window.Close();
    });

    [Theory]
    [InlineData("list-row", "KpText2")]
    [InlineData("list-row-hover", "KpText2")]
    [InlineData("list-row-selected", "KpInk")]
    public Task Hover_fills_a_row_and_leaves_its_words_colour(string id, string colour) => HeadlessSession.On(() =>
    {
        var part = ComponentSheet.Parts.Single(part => part.Id == id);
        var list = Assert.IsType<ListBox>(part.Build());
        var window = new Window { Content = list, Width = part.Width, Height = part.Height };
        window.Show();
        DrawnFrame.AssertDrawn(window);
        if (id != "list-row")
        {
            WindowInput.Hover(window, list.ContainerFromIndex(0)!);
        }

        WindowInput.Drain();
        var title = list.GetVisualDescendants().OfType<MatchText>().Single();
        Assert.True(window.TryFindResource(colour, window.ActualThemeVariant, out var token));
        Assert.Equal(((ISolidColorBrush)token!).Color, ((ISolidColorBrush)title.Foreground!).Color);
        window.Close();
    });

    [Fact]
    public Task Scrolling_reuses_heading_containers_as_choices_and_back_again() => HeadlessSession.On(() =>
    {
        var items = Enumerable.Range(0, 100).Select(i => i < 25 ? (object)"Heading" : i).ToArray();
        var list = new ListBox { Classes = { "line-rows" }, ItemsSource = items };
        ListRow.SetHeadingType(list, typeof(string));
        var window = new Window { Content = list, Width = 320, Height = 160 };
        window.Show();
        DrawnFrame.AssertDrawn(window);

        var headings = list.GetRealizedContainers().OfType<ListBoxItem>().ToList();
        Assert.NotEmpty(headings);
        Assert.All(headings, AssertHeading);

        list.ScrollIntoView(80);
        DrawnFrame.AssertDrawn(window);
        list.ScrollIntoView(95);
        DrawnFrame.AssertDrawn(window);
        var choices = list.GetRealizedContainers().OfType<ListBoxItem>().ToList();
        Assert.NotEmpty(choices.Intersect(headings));
        Assert.All(choices, row =>
        {
            Assert.IsType<int>(row.DataContext);
            Assert.False(ListRow.GetIsHeading(row));
            Assert.True(row.Focusable);
            Assert.True(row.IsEffectivelyEnabled);
            Assert.Equal(30, row.Bounds.Height);
        });

        list.ScrollIntoView(0);
        DrawnFrame.AssertDrawn(window);
        AssertHeading(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0)));
        window.Close();
    });

    private static void AssertHeading(ListBoxItem row)
    {
        Assert.True(ListRow.GetIsHeading(row));
        Assert.False(row.Focusable);
        Assert.False(row.IsEffectivelyEnabled);
        Assert.False(row.Focus(NavigationMethod.Tab));
    }

    [Fact]
    public Task Folding_headers_keep_focus_and_give_up_their_spoken_name_when_the_heading_type_changes() => HeadlessSession.On(() =>
    {
        var section = new ListSection("folder", "Work", 2, false);
        var list = new ListBox { Classes = { "items" }, Items = { section, "Mail" } };
        ListRow.SetHeadingType(list, typeof(ListSection));
        var window = new Window { Content = list, Width = 320, Height = 160 };
        window.Show();
        DrawnFrame.AssertDrawn(window);
        var heading = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.Equal(section.Spoken, AutomationProperties.GetName(heading));
        Assert.True(heading.Focus(NavigationMethod.Tab));

        ListRow.SetHeadingType(list, null);
        DrawnFrame.AssertDrawn(window);
        Assert.False(ListRow.GetIsHeading(heading));
        Assert.NotEqual(section.Spoken, AutomationProperties.GetName(heading));
        window.Close();
    });

    [Fact]
    public Task A_line_divider_is_above_the_selection_and_disappears_without_leaving_space() => HeadlessSession.On(() =>
    {
        var list = new ListBox { Classes = { "line-rows" }, Items = { "Work", "Home" }, SelectedIndex = 0 };
        var window = new Window { Content = list, Width = 320, Height = 160 };
        window.Show();
        DrawnFrame.AssertDrawn(window);
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.True(row.IsSelected);
        ListRow.SetHasDivider(row, true);
        DrawnFrame.AssertDrawn(window);

        var line = row.GetVisualDescendants().OfType<Separator>().Single();
        var fill = row.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
        Assert.True(line.IsEffectivelyVisible);
        Assert.Equal(1, line.Bounds.Height);
        Assert.Equal(30, fill.Bounds.Height);
        Assert.Equal(8, fill.TranslatePoint(default, row)!.Value.Y - line.TranslatePoint(new Point(0, line.Bounds.Height), row)!.Value.Y);
        Assert.Equal(new Thickness(6, 0), row.Margin);
        Assert.Equal(new Thickness(12, 0), fill.Padding);

        ListRow.SetHasDivider(row, false);
        DrawnFrame.AssertDrawn(window);
        Assert.False(line.IsEffectivelyVisible);
        Assert.Equal(30, row.Bounds.Height);
        window.Close();
    });
}
