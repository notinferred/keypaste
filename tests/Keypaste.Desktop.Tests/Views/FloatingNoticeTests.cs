using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// A message that reports something that happened is a floating notice over the content, never a line in the layout: it shows in the
/// window's notice at the foot, no line in the screen says it, and the content keeps its place.
/// </summary>
[Trait("Level", "UI")]
public sealed class FloatingNoticeTests
{
    [Fact]
    public Task An_attachment_history_cannot_keep_is_said_in_the_floating_notice_and_the_pane_keeps_its_place() => HeadlessSession.On(() =>
    {
        var github = new EntryName(string.Empty, "github");
        using var shell = new RenderedShell("keypaste-notice-attachment-", vault =>
        {
            using var large = new MemoryStream(new byte[EntryAttachment.MaximumSize]);
            using var smaller = new MemoryStream(new byte[2 * 1024 * 1024]);
            Assert.True(vault.AddAttachment(github, "a.bin", large, out _));
            Assert.True(vault.AddAttachment(github, "b.bin", smaller, out _));
        });
        var attachments = shell.OpenPane().Attachments;
        shell.Frame();
        var before = Placed(shell, "ContentArea");

        attachments.Rows.Single(row => row.Name == "a.bin").RemoveCommand.Press();
        attachments.ConfirmRemoveCommand.Press();
        shell.Frame();

        const string said = "a.bin is removed for good: the item as it was is larger than this vault's history size limit, so history doesn't keep it.";
        Assert.Equal(said, Assert.Single(shell.Shell.Toasts.Shown).Message);
        AssertFloats(shell, said, before);
    });

    [Fact]
    public Task A_paste_that_brings_nothing_into_a_project_is_said_in_the_floating_notice_and_the_screen_keeps_its_place() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-notice-paste-");
        var project = shell.OpenProject();
        shell.Frame();
        var before = Placed(shell, "ContentArea");

        await project.Paste.PasteCommand.PressAsync();
        shell.Frame();

        var notice = Assert.Single(shell.Shell.Toasts.Shown);
        Assert.Equal(ToastTone.Information, notice.Tone);
        AssertFloats(shell, notice.Message, before);
    });

    /// <summary>The notice's words show in the toasts at the window's foot and nowhere in the screen, whose content area has not moved.</summary>
    private static void AssertFloats(RenderedShell shell, string said, Rect before)
    {
        var shown = shell.Named<StackPanel>("ToastStack").GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == said);
        Assert.True(shown.IsEffectivelyVisible, "the floating notice does not show");
        Assert.DoesNotContain(
            shell.Named<Border>("ContentArea").GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == said);
        Assert.Equal(before, Placed(shell, "ContentArea"));
    }

    private static Rect Placed(RenderedShell shell, string name)
    {
        var root = (Visual)shell.Window.GetVisualDescendants().OfType<ShellView>().Single();
        var control = shell.Named<Control>(name);
        return new Rect(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);
    }
}
