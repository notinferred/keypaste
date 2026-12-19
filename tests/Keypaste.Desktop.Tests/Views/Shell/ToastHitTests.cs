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
        var close = toast.GetVisualDescendants().OfType<Button>().Single(button => button.Name is not ("ToastOffer" or "ToastSecondOffer"));
        Assert.Equal("Close this message", AutomationProperties.GetName(close));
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

        say.Invoke(shell.Shell, ["Another program saved billing.kdbx, and keypaste merged it with your changes and saved.", true, true]);
        RenderedShell.Drain();
        Assert.True(shell.Named<Border>("MergeStrip").IsEffectivelyVisible);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "Notice" && text.IsEffectivelyVisible);
        var dismiss = shell.Named<Button>("DismissMerge");
        Assert.Equal("Close this message", AutomationProperties.GetName(dismiss));
        dismiss.Command!.Execute(null);
        RenderedShell.Drain();
        Assert.False(shell.Shell.HasMergeNotice);

        say.Invoke(shell.Shell, ["keypaste upgraded this vault.\n14 fields got a type; check the guesses.", true, false]);
        RenderedShell.Drain();
        Assert.False(shell.Shell.HasMergeNotice);
        Assert.Equal("keypaste upgraded this vault.", shell.Named<TextBlock>("Notice").Text);
        Assert.Equal("14 fields got a type; check the guesses.", shell.Named<TextBlock>("NoticeDetails").Text);
        Assert.Equal("Close this message", AutomationProperties.GetName(shell.Named<Button>("DismissNotice")));
    });

    [Fact]
    public Task A_toasts_offer_takes_the_press_does_what_it_offers_and_closes_the_toast() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-offer-");
        var pressed = 0;
        shell.Shell.Toasts.Show("Run command copied.", ToastTone.Information, new ToastAction("Link the keypaste command…", () => pressed++));
        RenderedShell.Drain();
        shell.Frame();

        var offer = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ToastOffer");
        Assert.True(offer.IsEffectivelyVisible);
        Assert.Equal("Link the keypaste command…", offer.Content);
        var hit = Hit(shell.Window, offer);
        Assert.True(hit is Visual visual && (visual == offer || offer.IsVisualAncestorOf(visual)), $"the offer did not take the press: {hit}");

        offer.Command!.Execute(null);
        RenderedShell.Drain();

        Assert.Equal(1, pressed);
        Assert.Empty(shell.Shell.Toasts.Shown);
    });

    /// <summary>A move's toast offers Show and Undo side by side, and the second takes its own press (D.6).</summary>
    [Fact]
    public Task A_toasts_second_offer_takes_its_own_press() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-second-");
        var shown = 0;
        var undone = 0;
        shell.Shell.ShowToast("Moved to Work.", ToastTone.Success, new ToastAction("Show", () => shown++), new ToastAction("Undo", () => undone++));
        RenderedShell.Drain();
        shell.Frame();

        var second = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ToastSecondOffer");
        Assert.True(second.IsEffectivelyVisible);
        Assert.Equal("Undo", second.Content);
        var hit = Hit(shell.Window, second);
        Assert.True(hit is Visual visual && (visual == second || second.IsVisualAncestorOf(visual)), $"Undo did not take the press: {hit}");

        second.Command!.Execute(null);
        RenderedShell.Drain();

        Assert.Equal((0, 1), (shown, undone));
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

    private static IInputElement? Hit(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window) is { } centre
            ? window.InputHitTest(centre)
            : null;
}
