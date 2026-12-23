using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A <c>.env</c> brought into a stage is reviewed in a sheet over the window, and the whole of it works from the keyboard.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class EnvReviewTests
{
    private const string _imported = "SENTINEL-IMPORTED-31fd";

    [Fact]
    public Task A_file_is_imported_and_kept_from_the_keyboard_without_the_line_left_out() => WithReview((shell, project, source, unchanged) =>
    {
        var sheet = shell.Named<Button>("ImportKeep").FindAncestorOfType<SheetBox>()!;
        Assert.True(shell.Named<ComboBox>("ReviewStage").IsFocused, $"the review opened with the keyboard on {shell.Window.FocusManager?.GetFocusedElement()}");
        Assert.Equal("Import .env", shell.Named<TextBlock>("MoveTitle").Text);
        Assert.EndsWith(" into billing.", shell.Named<TextBlock>("MoveSub").Text, StringComparison.Ordinal);
        Assert.Equal(["STRIPE_KEY: replaces the current value", "NEW_KEY: new"], Ticks(shell).Select(tick => $"{Named(tick)}: {AutomationProperties.GetHelpText(tick)}"));
        AutomationSurface.AssertNothingExposes(shell.Window, _imported);

        Key(shell, PhysicalKey.Tab);
        Assert.Same(Ticks(shell)[0], shell.Window.FocusManager?.GetFocusedElement());
        Key(shell, PhysicalKey.Space);
        Assert.True(Ticks(shell)[0].IsFocused, "leaving a line out moved the keyboard");
        Assert.False(Ticks(shell)[0].IsChecked);
        Assert.False(shell.Named<Button>("ConfirmMove").IsEffectivelyEnabled);
        Assert.True(shell.Named<TextBlock>("MoveOnlyRefusal").IsEffectivelyVisible);
        Assert.False(shell.Named<TextBlock>("ConvertCaption").IsEffectivelyVisible);
        unchanged();

        for (var press = 0; !shell.Named<Button>("ImportKeep").IsFocused; press++)
        {
            Assert.True(press < 12, "Tab never reached Import and keep the file");
            Key(shell, PhysicalKey.Tab);
            Assert.True(sheet.IsKeyboardFocusWithin, $"Tab {press + 1} left the review");
        }

        Key(shell, PhysicalKey.Enter);
        Eventually.Holds(() => { shell.Settle(); return !project.Folder.IsReviewingMove; }, TimeSpan.FromSeconds(10), "the import never finished");

        Assert.True(File.Exists(source));
        Assert.Equal(
            (_imported, RenderedShell.EnvValue),
            shell.Session.Read(vault => (Held(vault, "NEW_KEY"), Held(vault, "STRIPE_KEY")), (string.Empty, string.Empty)));
    });

    [Fact]
    public Task Escape_closes_the_review_and_changes_nothing() => WithReview((shell, project, source, unchanged) =>
    {
        WindowInput.Escape(shell.Window);

        Assert.False(project.Folder.IsReviewingMove);
        Assert.False(shell.Named<WindowSheet>("MoveReview").IsOpen);
        Assert.Empty(project.Folder.MoveLines);
        Assert.True(File.Exists(source));
        unchanged();
    });

    [Fact]
    public Task Locking_with_the_review_open_forgets_the_file() => WithReview((shell, project, source, _) =>
    {
        var path = shell.Session.VaultPath!;

        shell.PressLock();

        Assert.True(shell.IsLocked);
        Assert.False(project.Folder.IsReviewingMove);
        Assert.Empty(project.Folder.MoveRows);
        Assert.Empty(project.Folder.MoveLines);
        Assert.True(File.Exists(source));
        using var vault = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(["STRIPE_KEY"], EnvResolution.List(vault, "billing", "dev").Variables.Select(variable => variable.Key));
        AutomationSurface.AssertNothingExposes(shell.Window, _imported);
    });

    /// <summary>A review taller than the smallest window scrolls its lines and keeps its two choices in view.</summary>
    [Fact]
    public Task A_long_review_scrolls_its_lines_and_keeps_its_buttons_in_the_smallest_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-env-long-");
        shell.Window.Width = Keypaste.Desktop.Views.Shell.WindowChrome.MinimumWidth;
        shell.Window.Height = Keypaste.Desktop.Views.Shell.WindowChrome.MinimumHeight;
        var project = shell.OpenProject();
        var source = Path.Combine(shell.Home, FolderEnvScan.DotEnvName);
        File.WriteAllText(source, string.Join('\n', Enumerable.Range(0, 40).Select(at => $"NAME_{at}={_imported}")));
        project.Folder.ReviewFile(source);
        shell.Settle();

        var convert = shell.Named<Button>("ConfirmMove");
        var bottom = convert.TranslatePoint(new(0, convert.Bounds.Height), shell.Window)!.Value.Y;
        Assert.True(bottom <= shell.Window.Bounds.Height, $"Import and convert ends at {bottom} in a window {shell.Window.Bounds.Height} high");
        var rows = shell.Named<ItemsControl>("MoveRows").FindAncestorOfType<ScrollViewer>()!;
        Assert.True(rows.Extent.Height > rows.Viewport.Height, "40 lines do not scroll");
        Assert.True(rows.Viewport.Height >= 100, $"the lines have {rows.Viewport.Height} to show in");
    });

    private static Task WithReview(Action<RenderedShell, EnvProjectViewModel, string, Action> check) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-env-review-");
        var project = shell.OpenProject();
        var path = shell.Session.VaultPath!;
        var before = File.ReadAllBytes(path);
        var source = Path.Combine(shell.Home, FolderEnvScan.DotEnvName);
        File.WriteAllText(source, $"STRIPE_KEY={_imported}\nNEW_KEY={_imported}\n");
        project.Folder.ReviewFile(source);
        shell.Settle();
        Assert.True(project.Folder.IsReviewingMove);
        check(shell, project, source, () => Assert.Equal(before, File.ReadAllBytes(path)));
    });

    private static List<CheckBox> Ticks(RenderedShell shell) =>
        [.. shell.Window.GetVisualDescendants().OfType<CheckBox>().Where(box => box.IsEffectivelyVisible && box.DataContext is EnvPastePreviewRow && !box.Classes.Contains("review-link"))];

    private static string Held(Vault vault, string key) =>
        EnvResolution.Resolve(vault, "billing", TimeProvider.System).Variables.Single(variable => variable.Key == key).Value;

    private static string Named(CheckBox tick) => ((EnvPastePreviewRow)tick.DataContext!).Key;

    private static void Key(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }
}
