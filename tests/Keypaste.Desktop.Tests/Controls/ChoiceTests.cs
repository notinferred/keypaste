using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

[Trait("Level", "UI")]
public sealed class ChoiceTests
{
    [Theory]
    [InlineData(FlowDirection.LeftToRight, 1)]
    [InlineData(FlowDirection.RightToLeft, 2)]
    public Task Check_and_radio_targets_keep_their_marks_and_keyboard_selection(FlowDirection direction, int scale) => HeadlessSession.On(() =>
    {
        var check = new CheckBox { Content = "Example" };
        var first = new RadioButton { Classes = { "radio-row" }, GroupName = "Vaults", Content = "Personal", IsChecked = true };
        var second = new RadioButton { Classes = { "radio-row" }, GroupName = "Vaults", Content = "Work" };
        var window = new Window { Width = 320, Height = 160, FlowDirection = direction, Content = new StackPanel { Children = { check, first, second } } };
        window.Show();
        try
        {
            window.SetRenderScaling(scale);
            DrawnFrame.AssertDrawn(window);
            var mark = check.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Check");
            Assert.Equal(new Size(14, 14), mark.Bounds.Size);
            Assert.Equal(new CornerRadius(4), mark.CornerRadius);
            Assert.Equal(Resource("KpCheckboxRing"), mark.BorderBrush);
            Assert.True(check.Bounds.Height >= 24);
            Assert.Equal("Example", ControlAutomationPeer.CreatePeerForElement(check).GetName());
            Assert.True(check.Focus(NavigationMethod.Tab));
            Space(window);
            Assert.True(check.IsChecked);
            Assert.Equal(Resource("KpAccent"), mark.Background);
            WindowInput.Tap(window, check);
            Assert.False(check.IsChecked);

            var ring = Assert.Single(first.GetVisualDescendants().OfType<Ellipse>());
            Assert.Equal(new Size(14, 14), ring.Bounds.Size);
            Assert.Equal(4, ring.StrokeThickness);
            Assert.Equal(Resource("KpAccent"), ring.Stroke);
            Assert.Equal(new Size(window.ClientSize.Width, 38), first.Bounds.Size);
            Assert.Equal(Resource("KpSel"), first.Background);
            Assert.Equal("Work", ControlAutomationPeer.CreatePeerForElement(second).GetName());
            Assert.True(second.Focus(NavigationMethod.Tab));
            Space(window);
            Assert.True(second.IsChecked);
            Assert.False(first.IsChecked);
            Assert.Equal(Resource("KpSel"), second.Background);
            Assert.Equal(1, ring.StrokeThickness);
            Assert.Equal(Resource("KpCheckboxRing"), ring.Stroke);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task A_card_choice_uses_the_selected_icon_and_its_complete_spoken_name() => HeadlessSession.On(() =>
    {
        var part = ComponentSheet.Parts.Single(item => item.Id == "option-row");
        var list = Assert.IsType<ListBox>(part.Build());
        var window = ComponentSheet.Cell(list, part.Width, part.Height);
        window.Show();
        try
        {
            DrawnFrame.AssertDrawn(window);
            var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
            Assert.Equal(new Size(348, 34), row.Bounds.Size);
            var icon = Assert.Single(row.GetVisualDescendants().OfType<KpIcon>(), candidate => candidate.IsEffectivelyVisible);
            var text = Assert.Single(row.GetVisualDescendants().OfType<TextBlock>(), block => block.Classes.Contains("claim-option-text"));
            var hint = Assert.Single(row.GetVisualDescendants().OfType<TextBlock>(), block => block.IsEffectivelyVisible && block.Classes.Contains("claim-option-small"));
            Assert.Equal(Resource("KpDim"), hint.Foreground);
            var presenter = Assert.Single(row.GetVisualDescendants().OfType<ContentPresenter>(), item => item.Name == "PART_ContentPresenter");
            Assert.Equal($"{text.Text}, in {hint.Text}", ControlAutomationPeer.CreatePeerForElement(row).GetName());
            Assert.Equal(Resource("KpSel"), presenter.Background);
            Assert.Equal(Resource("KpAccent"), icon.Foreground);
            Assert.Equal(Resource("KpInk"), text.Foreground);
            list.SelectedIndex = -1;
            WindowInput.Drain();
            Assert.Equal(Resource("KpMuted"), icon.Foreground);
            Assert.Equal(Resource("KpText2"), text.Foreground);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Thin_progress_uses_an_accent_fill_on_the_progress_track() => HeadlessSession.On(() =>
    {
        var part = ComponentSheet.Parts.Single(item => item.Id == "progress");
        var bar = Assert.IsType<ProgressBar>(part.Build());
        var window = ComponentSheet.Cell(bar, part.Width, part.Height);
        window.Show();
        try
        {
            DrawnFrame.AssertDrawn(window);
            Assert.Equal(new Size(260, 3), bar.Bounds.Size);
            Assert.Equal(new CornerRadius(bar.Bounds.Height / 2), bar.CornerRadius);
            Assert.Equal(Resource("KpProgressTrack"), bar.Background);
            Assert.Equal(Resource("KpAccent"), bar.Foreground);
            var indicator = bar.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "PART_Indicator");
            Assert.Equal(156, indicator.Bounds.Width, 1);
        }
        finally
        {
            window.Close();
        }
    });

    private static IBrush Resource(string name) => (IBrush)Application.Current!.FindResource(Application.Current!.ActualThemeVariant, name)!;

    private static void Space(Window window)
    {
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        WindowInput.Drain();
    }
}
