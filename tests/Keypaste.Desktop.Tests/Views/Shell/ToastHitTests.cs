using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// A toast can be pointed at: it holds while the pointer is on it and closes with its ×, and the
/// clipboard toast keeps its Clear now.
/// </summary>
[Trait("Level", "UI")]
public sealed class ToastHitTests
{
    [Fact]
    public Task A_toast_waits_while_the_pointer_is_on_it_and_closes_with_its_button() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-hit-");
        shell.Shell.ShowToast("Saved billing.", ToastTone.Success);
        RenderedShell.Drain();
        shell.Frame();

        var toast = shell.Window.GetVisualDescendants().OfType<ToastBox>().Single(box => box.DataContext is Toast);
        Assert.True(toast.IsEffectivelyVisible);
        var hit = Hit(shell.Window, toast);
        Assert.True(hit is Visual visual && (visual == toast || toast.IsVisualAncestorOf(visual)), $"the toast did not take the pointer: {hit}");

        WindowInput.Hover(shell.Window, toast);
        Assert.True(toast.IsPointerOver);

        Assert.False(toast.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ToastOffer").IsEffectivelyVisible);
        var close = toast.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Dismiss");
        Assert.Equal("Dismiss", AutomationProperties.GetName(close));
        close.Command!.Execute(null);
        RenderedShell.Drain();

        Assert.Empty(shell.Shell.Toasts.Shown);
    });

    /// <summary>A merge of another program's save is said in the foot's strip, not a toast; any other notice is a toast whose first line leads; each closes with its named ×.</summary>
    [Fact]
    public Task A_merge_notice_is_the_foot_strip_and_another_notice_a_toast_each_closed_by_its_x() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-notices-");
        var say = typeof(ShellViewModel).GetMethod("Say", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        say.Invoke(shell.Shell, ["Merged another program's save.", true, true, null]);
        RenderedShell.Drain();
        Assert.True(shell.Named<Border>("MergeStrip").IsEffectivelyVisible);
        Assert.False(shell.Named<ToastBox>("ShellNotice").IsEffectivelyVisible);
        var dismiss = shell.Named<Button>("DismissMerge");
        Assert.Equal("Close this message", AutomationProperties.GetName(dismiss));
        dismiss.Command!.Execute(null);
        RenderedShell.Drain();
        Assert.False(shell.Shell.HasMergeNotice);

        say.Invoke(shell.Shell, ["Vault upgraded. Update keypaste on your other devices.\n14 fields got a type: check the guesses.", true, false, null]);
        RenderedShell.Drain();
        Assert.False(shell.Shell.HasMergeNotice);
        var notice = shell.Named<ToastBox>("ShellNotice");
        Assert.True(notice.IsEffectivelyVisible);
        Assert.Equal("Vault upgraded. Update keypaste on your other devices.", notice.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Summary").Text);
        Assert.Equal("14 fields got a type: check the guesses.", notice.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Details").Text);
        var close = notice.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Dismiss");
        Assert.Equal("Dismiss", AutomationProperties.GetName(close));
        Assert.Equal(700, notice.Bounds.Width);
        double Middle(string name)
        {
            var part = notice.GetVisualDescendants().OfType<Control>().Single(control => control.Name == name);
            return part.TranslatePoint(new Point(0, part.Bounds.Height / 2), notice)!.Value.Y;
        }

        Assert.Equal(Middle("Summary"), Middle("Mark"), 0.5);
        Assert.Equal(Middle("Summary"), Middle("Dismiss"), 0.5);
        close.Command!.Execute(null);
        Assert.False(shell.Shell.HasToastNotice);
    });

    [Fact]
    public Task A_toasts_offer_takes_the_press_does_what_it_offers_and_closes_the_toast() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-offer-");
        var pressed = 0;
        shell.Shell.Toasts.Show("Run command copied.", ToastTone.Information, new ToastAction("Link the keypaste command…", () => pressed++));
        RenderedShell.Drain();
        shell.Frame();

        var offer = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ToastOffer" && button.IsEffectivelyVisible);
        Assert.True(offer.IsEffectivelyVisible);
        Assert.Equal("Link the keypaste command…", offer.Content);
        var hit = Hit(shell.Window, offer);
        Assert.True(hit is Visual visual && (visual == offer || offer.IsVisualAncestorOf(visual)), $"the offer did not take the press: {hit}");

        offer.Command!.Execute(null);
        RenderedShell.Drain();

        Assert.Equal(1, pressed);
        Assert.Empty(shell.Shell.Toasts.Shown);
    });

    [Fact]
    public Task A_moves_only_action_is_Undo_and_it_stays_available_with_keyboard_focus() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-move-");
        var undone = 0;
        shell.Shell.ShowToast("Moved to Work.", ToastTone.Success, new ToastAction("Undo", () => undone++));
        shell.Settle();

        shell.Frame();
        var notice = shell.Window.GetVisualDescendants().OfType<ToastBox>().Single(box => box.DataContext is Toast);
        var buttons = notice.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
        Assert.Equal(2, buttons.Length);
        var undo = buttons.Single(button => button.Content as string == "Undo");
        var close = buttons.Single(button => button != undo);
        Assert.Equal(undo.FindResource("KpToastActionPad"), undo.Padding);
        Assert.Equal("Dismiss", AutomationProperties.GetName(close));
        var frame = Assert.Single(notice.GetVisualChildren().OfType<Border>());
        Assert.Equal(36, notice.Bounds.Height);
        Assert.Equal(new Size(26, 26), close.Bounds.Size);
        Assert.Equal(14, frame.Padding.Left);
        Assert.Equal(8, notice.Bounds.Width - close.TranslatePoint(new Point(close.Bounds.Width, 0), notice)!.Value.X);
        Assert.Equal(0, frame.BorderThickness.Left);
        Assert.Equal(2, frame.BoxShadow.Count);
        Assert.Equal(1, frame.BoxShadow[1].Spread);
        var hit = Hit(shell.Window, undo);
        Assert.True(hit is Visual visual && (visual == undo || undo.IsVisualAncestorOf(visual)), $"Undo did not take the press: {hit}");

        Assert.True(undo.Focus(NavigationMethod.Tab));
        shell.Clock.Advance(TimeSpan.FromMinutes(1));
        shell.Settle();
        Assert.True(undo.IsFocused);
        Assert.Single(shell.Shell.Toasts.Shown);
        WindowInput.Tap(shell.Window, undo);
        shell.Settle();

        Assert.Equal(1, undone);
        Assert.Empty(shell.Shell.Toasts.Shown);
    });

    [Fact]
    public Task The_clipboard_toast_keeps_Clear_now_pressable() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-toast-clear-");
        await shell.Shell.Clipboard.CopyAsync(RenderedShell.Current, "Password");
        RenderedShell.Drain();
        shell.Frame();

        var clear = shell.Named<ToastBox>("ClipboardToast").GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Clear now");
        Assert.True(clear.IsEffectivelyVisible);
        var hit = Hit(shell.Window, clear);

        Assert.True(hit is Visual visual && (visual == clear || clear.IsVisualAncestorOf(visual)), $"Clear now did not take the press: {hit}");
    });

    [Fact]
    public Task Leaving_the_action_and_the_pointer_restarts_the_timer() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-focus-");
        shell.Shell.ShowToast("Saved.", ToastTone.Success);
        shell.Frame();
        var toast = shell.Window.GetVisualDescendants().OfType<ToastBox>().Single(box => box.DataContext is Toast);
        var dismiss = toast.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Dismiss");
        Assert.True(dismiss.Focus(NavigationMethod.Tab));
        WindowInput.Hover(shell.Window, toast);
        Assert.True(shell.Named<Button>("NewButton").Focus(NavigationMethod.Tab));
        shell.Clock.Advance(TimeSpan.FromMinutes(1));
        shell.Settle();
        Assert.Single(shell.Shell.Toasts.Shown);
        WindowInput.Hover(shell.Window, shell.Named<Control>("TitleBar"));
        Assert.False(toast.IsPointerOver || toast.IsKeyboardFocusWithin);
        shell.Clock.Advance(ToastStack.DurationOf("Saved."));
        shell.Settle();
        Assert.Empty(shell.Shell.Toasts.Shown);
    });

    [Fact]
    public Task Dismissal_only_clears_the_live_line_if_that_notice_spoke_last() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        const string words = "Saved example.txt. The file isn't encrypted.";
        var reports = shell.Shell.Toasts;
        reports.SavedCopy(words, shell.Session.Identity!.Key);
        shell.Settle();
        reports.SavedCopy(words, shell.Session.Identity!.Key);
        shell.Settle();
        var live = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live"));
        Assert.Equal(words, live.Text);
        reports.Shown[0].CloseCommand.Execute(null);
        shell.Settle();
        Assert.Equal(words, live.Text);
        Assert.Single(reports.Shown).CloseCommand.Execute(null);
        shell.Settle();
        Assert.Equal(string.Empty, live.Text);
    });

    [Fact]
    public Task A_stack_of_warnings_keeps_the_first_and_last_dismissals_reachable() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-overflow-");
        shell.Window.Height = 640;
        for (var i = 0; i < 20; i++)
        {
            shell.Shell.Toasts.SavedCopy($"Saved copy {i}. The file isn't encrypted.", shell.Session.Identity!.Key);
        }

        shell.Settle();
        var reports = shell.Window.GetVisualDescendants().OfType<ToastBox>().Where(box => box.DataContext is Toast).ToArray();
        Assert.Equal(20, reports.Length);
        foreach (var box in new[] { reports[^1], reports[0] })
        {
            var dismiss = box.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Dismiss");
            Assert.True(dismiss.Focus(NavigationMethod.Tab));
            shell.Settle();
            shell.Frame();
            var hit = Hit(shell.Window, dismiss);
            Assert.True(hit is Visual visual && (visual == dismiss || dismiss.IsVisualAncestorOf(visual)), $"Dismiss at {dismiss.TranslatePoint(default, shell.Window)} is out of reach: {hit}");
        }
    });

    private static IInputElement? Hit(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window) is { } centre
            ? window.InputHitTest(centre)
            : null;
}
