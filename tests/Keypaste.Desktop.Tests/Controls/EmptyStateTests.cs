using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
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

    /// <summary>The line stands in its size's own height and its link 6 px under it, as the design's empty places have them.</summary>
    [Fact]
    public Task A_centred_lines_link_stands_6_px_under_it() => HeadlessSession.On(() =>
    {
        var link = new Button { Classes = { "link" }, Content = "New item" };
        var empty = new EmptyState { Text = "No items yet", Content = link };
        var window = new Window { Width = 600, Height = 400, Content = empty };
        window.Show();
        WindowInput.Drain();

        var line = empty.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_Text");
        Assert.Equal(18.2, line.LineHeight);
        Assert.Equal(6, link.TranslatePoint(default, line)!.Value.Y - line.Bounds.Height, 0.5);
        window.Close();
    });

    [Theory]
    [InlineData(FlowDirection.LeftToRight, 1)]
    [InlineData(FlowDirection.RightToLeft, 2)]
    public Task The_empty_list_centres_its_line_and_only_a_raised_list_moves_it(FlowDirection direction, int scale) => HeadlessSession.On(() =>
    {
        var sample = ComponentSheet.Parts.Single(part => part.Id == "empty-state");
        var box = Assert.IsType<Panel>(sample.Build());
        var window = ComponentSheet.Cell(box, sample.Width, sample.Height);
        window.FlowDirection = direction;
        window.Show();
        try
        {
            window.SetRenderScaling(scale);
            WindowInput.Drain();
            var empty = Assert.IsType<EmptyState>(Assert.Single(box.Children));
            var line = empty.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_Text");
            Assert.Equal("Star an item to keep it here", line.Text);
            Assert.Equal(320, box.Bounds.Width);
            Assert.Equal(100, box.Bounds.Height);
            Assert.Equal(160, empty.Bounds.Center.X, 0);
            Assert.Equal(50, empty.Bounds.Center.Y, 0);
            Assert.False(empty.Focusable);
            empty.Classes.Add("raised");
            WindowInput.Drain();
            Assert.Equal(20, empty.Bounds.Center.Y, 0);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task An_empty_table_wraps_its_instruction_and_keeps_its_named_action_available() => HeadlessSession.On(() =>
    {
        var button = new Button { Classes = { "link", "sm" }, Content = "Show all" };
        var presses = 0;
        button.Click += (_, _) => presses++;
        var empty = new EmptyState
        {
            Classes = { "table", "caption" },
            Text = "No variables in this stage yet. Paste a .env anywhere in the list.",
            MachineWords = ".env",
            Content = button,
        };
        var window = new Window { Width = 240, Height = 170, Content = empty };
        window.Show();
        try
        {
            WindowInput.Drain();
            var line = empty.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_Text");
            Assert.Equal(empty.Text, line.Text);
            Assert.True(line.Bounds.Height > line.LineHeight);
            Assert.Contains(line.Inlines!.OfType<Run>(), run => run.Text == ".env");
            Assert.True(line.Bounds.Right <= button.TranslatePoint(default, empty)!.Value.X);
            Assert.True(button.TranslatePoint(new Point(button.Bounds.Width, 0), window)!.Value.X <= window.ClientSize.Width);
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            WindowInput.Drain();
            Assert.True(button.IsFocused);
            Assert.Equal("Show all", ControlAutomationPeer.CreatePeerForElement(button).GetName());
            WindowInput.Tap(window, button);
            Assert.Equal(1, presses);
            button.IsEnabled = false;
            WindowInput.Tap(window, button);
            Assert.Equal(1, presses);
        }
        finally
        {
            window.Close();
        }
    });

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
