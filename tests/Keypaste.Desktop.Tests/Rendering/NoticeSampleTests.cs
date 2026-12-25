using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

[Trait("Level", "UI")]
public sealed class NoticeSampleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task An_update_result_reaches_the_window_with_its_action(bool refused) => HeadlessSession.On(() =>
    {
        var sample = About(refused ? "2.0.1" : "2.0.3", refused ? "keypaste 2.0.3 is available." : "keypaste is up to date.") with
        {
            Toast = refused ? new("other", "The download wasn’t intact. Nothing changed.", null, "Open keypaste.com")
                : new("check", "Updated to 2.0.3.", null, "What’s new"),
        };

        var checkedFrame = false;
        var missing = Draw(sample, (window, shell) =>
        {
            var report = Assert.Single(window.GetVisualDescendants().OfType<ToastBox>(), toast => toast.IsEffectivelyVisible);
            var update = Assert.IsType<AppUpdates>(report.DataContext);
            Assert.Same(shell.Updates, update);
            Assert.Equal(refused ? UpdateState.Refused : UpdateState.Current, update.State);
            Assert.Contains(report.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == update.NoticeText);
            Assert.Contains(report.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && (string?)button.Content == (refused ? "Open keypaste.com" : Strings.WhatsNew));
            Assert.Contains(refused ? "The download wasn't intact." : "Updated to 2.0.3.", update.NoticeText, StringComparison.Ordinal);
            Assert.Same(update.ResultCommand, report.ActionCommand);
            Assert.Same(update.DismissNoticeCommand, report.DismissCommand);
            report.DismissCommand!.Execute(null);
            WindowInput.Drain();
            Assert.False(report.IsEffectivelyVisible);
            Assert.False(update.ShowsNotice);
            checkedFrame = true;
        });
        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Fact]
    public Task An_unrelated_warning_with_the_same_web_action_never_becomes_a_checksum_failure() => HeadlessSession.On(() =>
    {
        var sample = About("2.0.1", "keypaste 2.0.3 is available.") with
        {
            Toast = new("other", "The download was interrupted.", null, Strings.OpenKeypasteCom),
        };

        var missing = Draw(sample, (_, _) => Assert.Fail("the sample names no integrity failure"));
        Assert.Contains("doesn't match an update result", Assert.Single(missing).Value, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_ready_strip_survives_another_notice(bool automatic) => HeadlessSession.On(() =>
    {
        const string ready = "keypaste 2.0.3 is ready";
        var sample = About("2.0.1", automatic ? ready + ". Installs when you quit, after 09:41 tomorrow." : ready + ".") with { Strip = ready };
        var checkedFrame = false;
        var missing = Draw(sample, (window, shell) =>
        {
            shell.ShowToast("Saved.", ToastTone.Success);
            WindowInput.Drain();
            var strip = Assert.Single(window.GetVisualDescendants().OfType<Border>(), control => control.Name == "UpdateNotice" && control.IsEffectivelyVisible);
            var update = Assert.IsType<AppUpdates>(strip.DataContext);
            Assert.True(update.IsReady);
            Assert.Equal(automatic, update.Status.Contains("installs when you quit", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ready, update.NoticeText);
            Button Action(string name) => strip.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);
            var install = Action("UpdateNoticeUpdateNow");
            Assert.True(install.IsEffectivelyVisible);
            // The strip's colour is its leading symbol's alone, never its ×'s.
            Assert.Equal(["KpWarn", "KpMuted"], strip.GetVisualDescendants().OfType<KpIcon>().Where(icon => icon.IsEffectivelyVisible).Select(icon => new[] { "KpWarn", "KpMuted" }.Single(name => Equals(icon.FindResource(icon.ActualThemeVariant, name), icon.Foreground))));
            Assert.Same(update.UpdateCommand, install.Command);
            // A31 and 212: the ready strip's one action is Update now; What's new comes with the result once updated.
            Assert.Equal(["UpdateNoticeUpdateNow", "UpdateNoticeDismiss"], strip.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).Select(button => button.Name));
            WindowInput.Tap(window, Action("UpdateNoticeDismiss"));
            Assert.False(strip.IsEffectivelyVisible);
            Assert.True(update.IsReady);
            Assert.Contains(window.GetVisualDescendants().OfType<ToastBox>(), toast => toast.IsEffectivelyVisible && toast.DataContext is Toast);
            checkedFrame = true;
        });
        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Fact]
    public Task A_download_shows_its_own_progress_and_never_a_ready_strip() => HeadlessSession.On(() =>
    {
        var sample = About("2.0.1", "Downloading keypaste 2.0.3… Improved copying.") with { ProgressPercent = 37 };
        var checkedFrame = false;
        var missing = Draw(sample, (window, shell) =>
        {
            var updating = Assert.IsType<AppUpdates>(shell.Updates);
            Assert.True(updating.IsUpdating);
            Assert.False(updating.ShowsNotice);
            var progress = Assert.Single(window.GetVisualDescendants().OfType<ProgressBar>(), bar => bar.Name == "UpdateProgress" && bar.IsEffectivelyVisible);
            Assert.Equal(37, progress.Value);
            Assert.False(progress.IsIndeterminate);
            checkedFrame = true;
        });
        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Theory]
    [InlineData(null)]
    [InlineData(-1d)]
    [InlineData(101d)]
    public Task Missing_or_impossible_download_progress_never_stands_in_for_a_frame(double? percent) => HeadlessSession.On(() =>
    {
        var sample = About("2.0.1", "Downloading keypaste 2.0.3…") with { ProgressPercent = percent };
        var missing = Draw(sample, (_, _) => Assert.Fail("no progress is available"));
        Assert.Contains("progress percentage", Assert.Single(missing).Value, StringComparison.Ordinal);
    });

    [Fact]
    public Task A_ready_strip_over_Items_never_offers_to_end_access() => HeadlessSession.On(() =>
    {
        var checkedFrame = false;
        var missing = Draw(Items() with { Strip = "keypaste 3.0.0 is ready" }, (window, shell) =>
        {
            Assert.False(shell.AccessStrip.IsShown);
            Assert.True(shell.ShowsUpdateNotice);
            var ready = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && button.Name == "UpdateNoticeUpdateNow");
            Assert.Same(shell.Updates!.UpdateCommand, ready.Command);
            Assert.Equal("keypaste 3.0.0 is ready", shell.Updates.NoticeText);
            checkedFrame = true;
        });
        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Fact]
    public Task A_deleted_namesake_leaves_the_other_login_open_and_offers_to_undo_the_real_delete() => HeadlessSession.On(() =>
    {
        var sample = Items() with { Toast = new("other", "Example (two) moved to Trash", null, "Undo") };
        var checkedFrame = false;
        var missing = Draw(sample, (window, shell) =>
        {
            var entries = Assert.IsType<EntriesViewModel>(shell.Content);
            Assert.Equal("one", entries.Selected?.Username);
            Assert.DoesNotContain(entries.Rows, row => row.Username == "two");
            var report = Assert.Single(window.GetVisualDescendants().OfType<ToastBox>(), box => box.IsEffectivelyVisible);
            Assert.Equal(sample.Toast.Words, report.Message);
            Assert.Same(entries.UndoCommand, report.ActionCommand);
            Assert.True(entries.OffersRestore);
            checkedFrame = true;
        });
        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Fact]
    public Task An_import_report_can_show_without_opening_an_item() => HeadlessSession.On(() =>
    {
        var sample = Items() with
        {
            Item = null,
            Fields = null,
            Tables = null,
            List = new("All items", "1", "Recent", null, [new("Example", "globe", null, false, false, false)]),
            Toast = new("check", "Imported 1 item from demo.kdbx", null, null),
        };
        var checkedFrame = false;
        var missing = Draw(sample, (window, shell) =>
        {
            var entries = Assert.IsType<EntriesViewModel>(shell.Content);
            Assert.Null(entries.Selected);
            var report = Assert.Single(window.GetVisualDescendants().OfType<ToastBox>(), box => box.IsEffectivelyVisible);
            Assert.Equal(sample.Toast.Words, report.Message);
            Assert.Equal(ToastTone.Success, Assert.IsType<Toast>(report.DataContext).Tone);
            checkedFrame = true;
        });
        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    [Fact]
    public Task The_folder_notice_comes_from_an_actual_discovery_and_leaves_access_in_place() => HeadlessSession.On(() =>
    {
        var sample = new DrawnSample(
            Vault: "Example",
            Sidebar: [new("All items", null, "1", false, false), new("Demo", "Projects", "1", false, true)],
            List: new("Demo", null, null, null, [new("dev", null, null, false, true, false)]),
            Item: new("dev", "Demo", null, null),
            Fields: [new("EXISTING", "sample", false, true, false, false)],
            Tables: null, Menus: null, Search: null, Strip: "Demo has access until lock",
            Toast: new("file", UseText.FoundDotEnv(3, "dev"), null, Strings.MoveIntoKeypasteLabel));
        var checkedFrame = false;
        var missing = ScreenDrawing.DrawSamples([("discovery", "app-additions-2026-12-17/screens/A72-import-env.html", sample)],
            ScreenDrawing.NoExport, ScreenDrawing.DrawingWidth, 1, (window, _) =>
            {
                var root = Assert.IsType<ShellView>(window.FindControl<ContentControl>("Root")!.Content);
                var shell = Assert.IsType<ShellViewModel>(root.DataContext);
                var project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
                Assert.True(shell.AccessStrip.IsShown);
                var report = Assert.Single(window.GetVisualDescendants().OfType<ToastBox>(), box => box.IsEffectivelyVisible);
                Assert.Equal(UseText.FoundDotEnv(3, "dev"), report.Message);
                Assert.Same(project.Folder.BeginMoveCommand, report.ActionCommand);
                Assert.True(project.Folder.ChooseFileCommand.CanExecute(null));
                Assert.False(project.Folder.IsReviewingMove);
                Assert.Equal(3, project.Folder.Scan!.NotInStage.Count);
                checkedFrame = true;
            });
        Assert.Empty(missing);
        Assert.True(checkedFrame);
    });

    private static DrawnSample Items() => new(
        Vault: "Demo",
        Sidebar: [new("All items", null, "1", false, true), new("Logins", "Folders", "1", false, false)],
        List: new("All items", "1", "Recent", null, [new("Example", "globe", null, false, true, false)]),
        Item: new("Example", "Login", "globe", []),
        Fields: [new("Username", "one", false, true, false, false)],
        Tables: ["Location | Folders › Logins"],
        Menus: null, Search: null, Strip: null);

    private static DrawnSample About(string running, string status) => new(
        Vault: "Example",
        Sidebar: [new("All items", null, "1", false, false), new("Demo", "Projects", "1", false, false), new("Settings", null, null, false, true)],
        List: new("Settings", null, null, null, [new("About", "info", null, false, true, false)]),
        Item: new("keypaste", $"Version {running}", "info", null),
        Fields: null,
        Tables: [$"keypaste {running} | {status}"],
        Menus: null, Search: null, Strip: null);

    private static IReadOnlyDictionary<string, string> Draw(DrawnSample sample, Action<Window, ShellViewModel> check) =>
        ScreenDrawing.DrawSamples([("update", "states/main-window.html", sample)], ScreenDrawing.NoExport, ScreenDrawing.DrawingWidth, 1, (window, _) =>
        {
            var root = window.FindControl<ContentControl>("Root")!;
            check(window, Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext));
        });
}
