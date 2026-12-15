using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>An empty place says it is empty in one muted line, draws its next step as a link only when it has one, and draws no icon (DESIGN, Empty and error states).</summary>
[Trait("Level", "UI")]
public sealed class EmptyStateTests
{
    private static (bool Action, int Icons, IBrush? Line) Shown(EmptyState empty)
    {
        var window = new Window { Width = 600, Height = 400, Content = empty };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var parts = empty.GetVisualDescendants().OfType<Control>().Where(part => part.TemplatedParent == empty).ToList();
        var line = parts.OfType<TextBlock>().Single(part => part.Name == "PART_Text");
        Assert.Equal(empty.Text, line.Text);
        var shown = (parts.Single(part => part.Name == "PART_ContentPresenter").IsVisible, empty.GetVisualDescendants().OfType<KpIcon>().Count(), line.Foreground);

        window.Close();
        return shown;
    }

    [Fact]
    public Task A_line_alone_draws_no_step_and_no_icon() => HeadlessSession.On(() =>
    {
        var (action, icons, _) = Shown(new EmptyState { Text = "No items yet" });
        Assert.False(action);
        Assert.Equal(0, icons);
    });

    [Fact]
    public Task The_line_is_muted_and_its_step_is_drawn_under_it() => HeadlessSession.On(() =>
    {
        var (action, icons, line) = Shown(new EmptyState { Text = "No AI tool is connected yet", Content = new Button { Classes = { "link" }, Content = "Connect an AI tool" } });
        Assert.True(action);
        Assert.Equal(0, icons);
        Assert.True(Avalonia.Application.Current!.TryGetResource("KpMuted", Avalonia.Application.Current.ActualThemeVariant, out var muted));
        Assert.Equal(((ISolidColorBrush)muted!).Color, Assert.IsAssignableFrom<ISolidColorBrush>(line).Color);
    });
}
