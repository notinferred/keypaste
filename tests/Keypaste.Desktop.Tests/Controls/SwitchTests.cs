using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

[Trait("Level", "UI")]
public sealed class SwitchTests
{
    [Theory]
    [InlineData(FlowDirection.LeftToRight, "switch-off", 1)]
    [InlineData(FlowDirection.RightToLeft, "switch-on", 1)]
    [InlineData(FlowDirection.LeftToRight, "switch-on", 2)]
    [InlineData(FlowDirection.RightToLeft, "switch-off", 2)]
    public Task A_switch_without_a_caption_ends_at_its_track_and_keeps_its_target(FlowDirection direction, string id, int scale) => HeadlessSession.On(() =>
    {
        var toggle = Assert.IsType<ToggleSwitch>(ComponentSheet.Parts.Single(part => part.Id == id).Build());
        var before = toggle.IsChecked;
        AutomationProperties.SetName(toggle, "Load automatically");
        toggle.HorizontalAlignment = HorizontalAlignment.Right;
        var window = new Window { Content = toggle, Width = 220, Height = 56, FlowDirection = direction };
        window.Show();
        window.SetRenderScaling(scale);
        DrawnFrame.AssertDrawn(window);
        var track = toggle.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Track");
        var bounds = new Rect(track.Bounds.Size).TransformToAABB(track.TransformToVisual(window)!.Value);
        Assert.Equal(new Size(28, 16), track.Bounds.Size);
        var knob = toggle.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "Knob");
        Assert.Equal(new Size(12, 12), knob.Bounds.Size);
        Assert.Equal(new Size(28, 24), toggle.Bounds.Size);
        Assert.Equal(window.ClientSize.Height / 2, bounds.Center.Y);
        Assert.Equal(direction == FlowDirection.LeftToRight ? window.ClientSize.Width : 0,
            direction == FlowDirection.LeftToRight ? bounds.Right : bounds.Left);
        Assert.Equal("Load automatically", ControlAutomationPeer.CreatePeerForElement(toggle).GetName());
        toggle.Focus(NavigationMethod.Tab);
        WindowInput.Drain();
        Assert.Equal(Application.Current!.FindResource(window.ActualThemeVariant, "KpFocus"), track.BoxShadow);

        // The pointer lands above the visible track, inside its hit target.
        var above = new Point(bounds.Center.X, bounds.Top - 2);
        window.MouseDown(above, MouseButton.Left);
        window.MouseUp(above, MouseButton.Left);
        WindowInput.Drain();
        Assert.Equal(!before, toggle.IsChecked);
        window.Close();
    });

    [Theory]
    [InlineData(FlowDirection.LeftToRight)]
    [InlineData(FlowDirection.RightToLeft)]
    public Task Only_a_visible_caption_adds_space_after_the_track(FlowDirection direction) => HeadlessSession.On(() =>
    {
        var caption = new TextBlock { Text = "Start at login" };
        var toggle = new ToggleSwitch { Content = caption, HorizontalAlignment = HorizontalAlignment.Right };
        var window = new Window { Content = toggle, Width = 240, Height = 48, FlowDirection = direction };
        window.Show();
        window.SetRenderScaling(2);
        DrawnFrame.AssertDrawn(window);
        var track = toggle.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Track");
        var face = new Rect(track.Bounds.Size).TransformToAABB(track.TransformToVisual(window)!.Value);
        var words = new Rect(caption.Bounds.Size).TransformToAABB(caption.TransformToVisual(window)!.Value);
        Assert.Equal(8, direction == FlowDirection.LeftToRight ? words.Left - face.Right : face.Left - words.Right);
        Assert.Equal(caption.DesiredSize.Width, words.Width);
        Assert.Equal(face.Center.Y, words.Center.Y, 1);
        WindowInput.Tap(window, caption);
        Assert.True(toggle.IsChecked);
        toggle.Content = null;
        DrawnFrame.AssertDrawn(window);
        Assert.Equal(28, toggle.Bounds.Width);
        window.Close();
    });
}
