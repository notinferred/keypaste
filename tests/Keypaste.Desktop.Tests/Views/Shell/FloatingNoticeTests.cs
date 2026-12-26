using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// A message that reports something that happened is a floating notice over the content, never a line in the layout: it shows in the
/// window's notice at the foot, no line in the screen says it, and the content keeps its place.
/// </summary>
[Trait("Level", "UI")]
public sealed class FloatingNoticeTests
{
    /// <summary>The strip that says why another program's save wasn't merged says all of it at the narrowest window, beside its links.</summary>
    [Fact]
    public Task A_refused_merge_is_said_whole_in_a_narrow_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Window.Width = shell.Window.MinWidth;
        var refused = new MergeResult(VaultMergeSaveOutcome.ChangedAgain, string.Empty, null, [], false, AppClock.Start);
        typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.VaultChanged), BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(shell.Shell, MergeNotice.NotMerged(refused, "acme.kdbx"));
        shell.Settle();
        shell.Frame();

        var said = shell.Named<TextBlock>("VaultChanged");
        Assert.True(said.IsEffectivelyVisible);
        Assert.DoesNotContain(said.TextLayout.TextLines, line => line.HasCollapsed);
        Assert.True(said.TextLayout.TextLines.Sum(line => line.Length) >= said.Text!.Length, "words are missing");
        Assert.True(said.TextLayout.Height <= said.Bounds.Height + 0.5, "the sentence is cut off below");
        Assert.True(Placed(shell, "VaultChanged").Right <= Placed(shell, "Reload").Left);
    });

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

        var warning = shell.Named<ToastBox>("CaptureNotice");
        Assert.True(warning.IsEffectivelyVisible);
        Assert.Equal(Strings.CaptureHideFailed, warning.Message);
        Assert.Equal(warning.Message, Announcer.GetSays(warning));
        Assert.Equal(warning.Message, settings.CaptureWarning.Error);
        Assert.Equal("A save failed.", Assert.Single(shell.Shell.Toasts.Shown).Message);
        Assert.True(Placed(shell, "ToastStack").Bottom <= Placed(shell, "Notices").Top);
        Assert.Equal(before, Placed(shell, "ContentArea"));

        warning.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Dismiss").Command!.Execute(null);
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
        var notice = shell.Named<ToastBox>("CaptureNotice");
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
    public Task An_update_result_on_unlock_leaves_a_capture_warning_and_the_links_reachable() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var preferences = new DesktopPreferences(Path.GetDirectoryName(shell.Session.VaultPath!)!);
        preferences.KeepUpdateRecords(null, "1.0.0");
        using var updater = new Session.QuitIntoUpdateTests.ReadyUpdater();
        using var updates = new AppUpdates(updater, preferences, shell.Clock, action => action());
        shell.Window.ShowUpdates(updates);
        updates.Start();
        shell.PressLock();
        shell.Settle();
        var form = Assert.IsType<UnlockViewModel>(shell.Window.GetVisualDescendants().OfType<UnlockView>().Single().DataContext);
        form.CaptureWarning.Report(true);
        shell.Settle();

        var update = shell.Named<ToastBox>("UpdateResult");
        var capture = shell.Named<ToastBox>("CaptureNotice");
        var links = shell.Named<StackPanel>("LockFoot");
        Assert.Equal("Updated to 1.0.0.", update.Message);
        Assert.True(update.IsEffectivelyVisible && capture.IsEffectivelyVisible);
        Assert.True(capture.TranslatePoint(default, update)!.Value.Y + capture.Bounds.Height <= 0);
        Assert.True(update.TranslatePoint(default, links)!.Value.Y + update.Bounds.Height <= 0);
        WindowInput.Tap(shell.Window, update.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Dismiss"));
        shell.Settle();
        Assert.False(update.IsEffectivelyVisible);
        Assert.True(capture.IsEffectivelyVisible);
    });

    [Fact]
    public Task A_saved_copy_warning_survives_time_a_sheet_and_other_reports_until_dismissal_or_lock() => HeadlessSession.On(async () =>
    {
        var picker = new FakeVaultFilePicker();
        using var shell = new RenderedShell("keypaste-notice-save-", vault =>
        {
            using var content = new MemoryStream([1, 2, 3]);
            Assert.True(vault.AddAttachment(new EntryName(string.Empty, "github"), "example.txt", content, out _));
        }, picker: picker);
        var row = Assert.Single(shell.OpenPane().Attachments.Rows);
        var directory = Path.GetDirectoryName(shell.Session.VaultPath!)!;
        picker.AttachmentDestination = Path.Combine(directory, "example.txt");
        await row.SaveCommand.PressAsync();
        shell.Settle();

        var reports = shell.Shell.Toasts;
        var warning = Assert.Single(reports.Shown);
        Assert.Equal(ToastTone.Warning, warning.Tone);
        Assert.Contains("The file isn't encrypted", warning.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(picker.AttachmentDestination));
        shell.Clock.Advance(TimeSpan.FromMinutes(1));
        reports.IsHeld = true;
        Assert.Empty(reports.Shown);
        shell.Shell.ShowToast("Another report.", ToastTone.Information);
        shell.Clock.Advance(TimeSpan.FromMinutes(1));
        reports.IsHeld = false;
        shell.Settle();

        Assert.Equal(2, reports.Shown.Count);
        Assert.Same(warning, reports.Shown[0]);
        shell.Clock.Advance(TimeSpan.FromMinutes(1));
        shell.Settle();
        Assert.Same(warning, Assert.Single(reports.Shown));
        var toast = shell.Window.GetVisualDescendants().OfType<ToastBox>().Single(box => box.DataContext == warning);
        Assert.True(toast.IsEffectivelyVisible);
        Assert.Equal(warning.Message, Announcer.GetSays(toast));
        var close = Assert.Single(toast.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible);
        WindowInput.Tap(shell.Window, close);
        shell.Settle();
        Assert.Empty(reports.Shown);
        Assert.True(File.Exists(picker.AttachmentDestination));
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("example.txt", StringComparison.Ordinal) == true && text.Classes.Contains("live"));

        picker.AttachmentDestination = Path.Combine(directory, "second.txt");
        await row.SaveCommand.PressAsync();
        Assert.Single(reports.Shown);
        shell.PressLock();
        shell.Settle();
        Assert.Empty(reports.Shown);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("example.txt", StringComparison.Ordinal) == true);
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

        await project.CheckAsync("nothing here", null);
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

    [Fact]
    public Task A_toast_never_stands_over_the_buttons_of_a_sheet_that_reaches_the_foot() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell(picker: new FakeVaultFilePicker());
        shell.Shell.ExportCommand.Press();
        // The one toast that shows over a sheet: reports wait until it closes.
        await shell.Shell.Clipboard.CopyAsync("not a secret", "Share link");
        shell.Settle();
        var sheet = shell.Named<SheetBox>("ExportSheet");
        var buttons = sheet.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToList();
        var atFoot = Toast();
        Assert.NotEmpty(buttons);
        Assert.True(atFoot.Top > Placed(shell, sheet).Bottom);

        sheet.MinHeight = shell.Window.Height - Placed(shell, sheet).Top - (atFoot.Height / 2);
        shell.Settle();
        AssertClearOfTheSheet();

        // Closed while the toast still shows, it frees the foot; opened again over the toast there, at the size it had, it takes it again.
        shell.Shell.ExportSheet!.CancelCommand.Press();
        shell.Settle();
        Assert.False(sheet.IsEffectivelyVisible);
        Assert.Equal(atFoot, Toast());

        shell.Shell.ExportCommand.Press();
        shell.Settle();
        Assert.True(sheet.IsEffectivelyVisible);
        AssertClearOfTheSheet();

        sheet.MinHeight = 0;
        shell.Settle();
        Assert.Equal(atFoot, Toast());

        Rect Toast()
        {
            Assert.True(shell.Named<ToastBox>("ClipboardToast").IsEffectivelyVisible, "no toast shows");
            var placed = Placed(shell, "ToastStack");
            Assert.True(placed.Height > 0, "the toast has no height");
            return placed;
        }

        void AssertClearOfTheSheet()
        {
            Assert.True(Placed(shell, sheet).Bottom > atFoot.Top, $"the sheet ends at {Placed(shell, sheet).Bottom}, clear of the toast's place from {atFoot.Top}");
            // This sheet's buttons can sit above its foot, so the toast has to leave the foot itself, not just miss them.
            Assert.True(Toast().Bottom < shell.Window.Height / 2, $"the toast stands at the sheet's foot, down to {Toast().Bottom}");
            Assert.True(Toast().Top >= WindowChrome.TitleBarHeight, "the toast stands over the title bar");
            Assert.All(buttons, button => Assert.False(Placed(shell, button).Intersects(Toast()), $"the toast covers {button.Content}"));
        }
    });

    private static Rect Placed(RenderedShell shell, string name) => Placed(shell, shell.Named<Control>(name));

    private static Rect Placed(RenderedShell shell, Control control)
    {
        var root = (Visual)shell.Window.GetVisualDescendants().OfType<ShellView>().Single();
        return new Rect(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);
    }
}
