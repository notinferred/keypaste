using Avalonia.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>The repeated-views check: a view drawn twice on one thing's data is named, and one hidden, or on another's data, is not.</summary>
[Trait("Level", "UI")]
public sealed class RepeatedViewsTests
{
    [Fact]
    public Task A_view_drawn_twice_with_the_same_data_is_named() => HeadlessSession.On(() =>
    {
        var vault = new object();

        Assert.Equal(["Form is drawn 2 times with the same data"], Problems(new Form { DataContext = vault }, new Form { DataContext = vault }));
    });

    [Fact]
    public Task A_hidden_view_or_one_with_other_data_is_no_repeat() => HeadlessSession.On(() =>
    {
        var vault = new object();

        Assert.Empty(Problems(new Form { DataContext = vault }, new Form { DataContext = vault, IsVisible = false }, new Form { DataContext = new object() }));
    });

    private static List<string> Problems(params Control[] views)
    {
        var window = new Window { Width = 400, Height = 300, Content = new StackPanel() };
        ((StackPanel)window.Content).Children.AddRange(views);
        window.Show();
        WindowInput.Drain();
        var problems = RepeatedViews.Problems(window).ToList();
        window.Close();
        return problems;
    }

    private sealed class Form : UserControl;
}
