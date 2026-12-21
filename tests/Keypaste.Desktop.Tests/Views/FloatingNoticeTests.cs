using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views;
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
    public Task A_capture_failure_is_announced_without_replacing_another_warning_or_moving_the_pane() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        shell.Shell.ShowToast("A save failed.", ToastTone.Warning);
        shell.Settle();
        var before = Placed(shell, "ContentArea");

        shell.Shell.CaptureWarning.Report(true);
        shell.Settle();

        var warning = shell.Named<TextBlock>("CaptureNotice");
        Assert.True(warning.IsEffectivelyVisible);
        Assert.Equal(Strings.CaptureHideFailed, warning.Text);
        Assert.Equal(warning.Text, Announcer.GetSays(warning));
        Assert.Equal(warning.Text, settings.CaptureWarning.Error);
        Assert.Equal("A save failed.", Assert.Single(shell.Shell.Toasts.Shown).Message);
        Assert.True(Placed(shell, "ToastStack").Bottom <= Placed(shell, "Notices").Top);
        Assert.Equal(before, Placed(shell, "ContentArea"));

        shell.Named<Button>("DismissCaptureNotice").Command!.Execute(null);
        shell.Settle();
        Assert.False(warning.IsEffectivelyVisible);
        Assert.Equal(Strings.CaptureHideFailed, settings.CaptureWarning.Error);
        Assert.Equal(before, Placed(shell, "ContentArea"));
    });

    [Fact]
    public Task A_capture_failure_on_unlock_leaves_the_links_at_the_foot_reachable() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.PressLock();
        shell.Settle();
        var form = Assert.IsType<UnlockViewModel>(shell.Window.GetVisualDescendants().OfType<UnlockView>().Single().DataContext);
        var links = shell.Named<StackPanel>("LockFoot");
        var fields = shell.Named<UnlockForm>("Form");
        var scroller = shell.Named<ScrollViewer>("FormScroller");
        Rect BoundsOf(Control child) => new(child.TranslatePoint(default, shell.Window)!.Value, child.Bounds.Size);
        var before = (BoundsOf(links), BoundsOf(fields), BoundsOf(scroller));
        Assert.Equal(0, ToastClearance.GetFoot(scroller));

        form.CaptureWarning.Report(true);
        shell.Settle();
        var notice = shell.Named<TextBlock>("CaptureNotice");
        Assert.True(notice.IsEffectivelyVisible);
        Assert.Equal(Strings.CaptureHideFailed, Announcer.GetSays(notice));
        Assert.True(notice.TranslatePoint(default, links)!.Value.Y + notice.Bounds.Height <= 0);
        Assert.True(ToastClearance.GetFoot(scroller) > 0);
        Assert.Equal(before, (BoundsOf(links), BoundsOf(fields), BoundsOf(scroller)));

        form.CaptureWarning.Report(null);
        shell.Settle();
        Assert.False(notice.IsEffectivelyVisible);
        Assert.Equal(0, ToastClearance.GetFoot(scroller));
        Assert.Equal(before, (BoundsOf(links), BoundsOf(fields), BoundsOf(scroller)));
    });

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

    [Fact]
    public Task What_a_Settings_action_did_is_said_in_the_floating_notice_and_the_page_keeps_its_place() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-notice-settings-");
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        shell.Frame();
        var before = Placed(shell, "ContentArea");

        settings.AskForgetAllCommand.Press();
        settings.ForgetAllCommand.Press();
        shell.Frame();

        Assert.Equal("The recent vaults list is empty.", Assert.Single(shell.Shell.Toasts.Shown).Message);
        AssertFloats(shell, "The recent vaults list is empty.", before);
    });

    [Fact]
    public Task A_new_items_title_another_item_has_is_said_under_the_title_and_no_notice_shows() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-notice-new-item-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddOfKindCommand.Press(ItemTemplate.Login);
        RenderedShell.Drain();
        var form = entries.NewItem!;
        form.Title = "github";
        RenderedShell.Drain();

        entries.ConfirmAddCommand.Press();
        shell.Frame();

        Assert.True(entries.IsAdding);
        Assert.Contains("is already in that group", shell.Named<TextBlock>("NewItemTitleProblem").Text, StringComparison.Ordinal);
        Assert.True(shell.Named<TextBox>("NewItemTitle").FindAncestorOfType<FieldCell>()!.HasError);
        Assert.Empty(shell.Shell.Toasts.Shown);
    });

    [Fact]
    public Task A_new_item_a_password_cannot_be_made_for_says_so_in_the_floating_notice_and_the_form_keeps_its_place() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-notice-new-item-generator-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddOfKindCommand.Press(ItemTemplate.Login);
        RenderedShell.Drain();
        var form = entries.NewItem!;
        form.Title = "fabrikam";
        form.Generator.UseWords = true;
        form.Generator.WordCount = 3;
        form.GenerateCommand.Execute(null);
        shell.Frame();
        var content = Placed(shell, "ContentArea");
        var rows = Placed(shell, "NewItemRows");

        entries.ConfirmAddCommand.Press();
        shell.Frame();

        // The rows keep their place under the header: no line in the form says it, and the title's box gains no room under it.
        Assert.True(entries.IsAdding);
        Assert.Equal(form.Generator.Error, Assert.Single(shell.Shell.Toasts.Shown).Message);
        AssertFloats(shell, form.Generator.Error!, content);
        Assert.Equal(rows, Placed(shell, "NewItemRows"));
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
