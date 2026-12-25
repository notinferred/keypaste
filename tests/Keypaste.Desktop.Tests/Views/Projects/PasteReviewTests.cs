using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A paste into a stage is reviewed in a sheet over the window, and the whole of it works from the keyboard.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class PasteReviewTests
{
    private const string _pasted = "SENTINEL-PASTED-9b70";

    [Fact]
    public Task A_line_is_left_out_with_Space_which_keeps_the_keyboard_and_the_sheet() => WithReview((shell, project, _) =>
    {
        var tick = Tick(shell, "STRIPE_KEY");
        var sheet = shell.Named<WindowSheet>("PasteReview");
        Assert.True(sheet.IsOpen);
        Assert.True(tick.IsChecked);
        Assert.Equal("replaces the current value", AutomationProperties.GetHelpText(tick));
        Assert.True(tick.Focus(NavigationMethod.Tab));

        Key(shell, PhysicalKey.Space);

        Assert.True(sheet.IsOpen, "leaving a line out closed the review");
        Assert.Same(tick, Tick(shell, "STRIPE_KEY"));
        Assert.False(tick.IsChecked);
        Assert.True(tick.IsFocused, "leaving a line out moved the keyboard");
        Assert.Equal("Add 1", shell.Named<Button>("SavePaste").Content);
        Key(shell, PhysicalKey.Space);
        Assert.True(tick.IsChecked);
        Assert.Equal("Add 1, replace 1", shell.Named<Button>("SavePaste").Content);
        Assert.True(project.Paste.IsPreviewing);
    });

    /// <summary>Return saves a paste from any line, since it deletes nothing, and does nothing while every line is left out.</summary>
    [Fact]
    public Task Return_on_a_line_saves_and_never_ticks_it() => WithReview((shell, project, unchanged) =>
    {
        foreach (var key in new[] { "STRIPE_KEY", "NEW_KEY" })
        {
            Assert.True(Tick(shell, key).Focus(NavigationMethod.Tab));
            Key(shell, PhysicalKey.Space);
            Assert.False(Tick(shell, key).IsChecked);
        }

        Key(shell, PhysicalKey.Enter);
        Assert.False(Tick(shell, "NEW_KEY").IsChecked, "Return ticked the line left out");
        Assert.True(project.Paste.IsPreviewing);
        unchanged();

        Key(shell, PhysicalKey.Space);
        Assert.True(Tick(shell, "NEW_KEY").IsChecked);
        Key(shell, PhysicalKey.Enter);
        Eventually.Holds(() => { shell.Settle(); return !project.Paste.IsPreviewing; }, TimeSpan.FromSeconds(10), "Return never saved the paste");
        Assert.Equal(
            ["NEW_KEY", "STRIPE_KEY"],
            shell.Session.Read(vault => EnvResolution.List(vault, "billing", "dev").Variables.Select(variable => variable.Key).Order(StringComparer.Ordinal).ToList(), []));
        Assert.Equal(RenderedShell.EnvValue, shell.Session.Read(vault => EnvResolution.Resolve(vault, "billing", TimeProvider.System).Variables.Single(variable => variable.Key == "STRIPE_KEY").Value, string.Empty));
    });

    [Fact]
    public Task The_keyboard_starts_in_the_review_and_stays_in_it_until_Escape_which_saves_nothing() => WithReview((shell, project, unchanged) =>
    {
        var sheet = shell.Named<Button>("SavePaste").FindAncestorOfType<SheetBox>()!;
        Assert.True(sheet.IsKeyboardFocusWithin, $"the review opened with the keyboard on {shell.Window.FocusManager?.GetFocusedElement()}");

        for (var press = 0; press < 12; press++)
        {
            Key(shell, PhysicalKey.Tab);
            Assert.True(sheet.IsKeyboardFocusWithin, $"Tab {press + 1} left the review");
        }

        WindowInput.Escape(shell.Window);
        Assert.False(project.Paste.IsPreviewing);
        Assert.True(project.Paste.IsZeroed);
        unchanged();
    });

    /// <summary>A review closed gives the keyboard back to the box it came from with its caret and selection where they were, not with all its text selected.</summary>
    [Theory]
    [InlineData(2, 2)]
    [InlineData(1, 4)]
    [InlineData(4, 1)]
    public Task A_review_closed_leaves_the_box_as_it_was(int start, int end) => WithReview(async (shell, project, _) =>
    {
        WindowInput.Escape(shell.Window);
        var box = shell.Window.GetVisualDescendants().OfType<TextBox>().First(each => each is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true });
        Assert.True(box.Focus(NavigationMethod.Tab));
        box.Text = "stripe";
        (box.SelectionStart, box.SelectionEnd) = (start, end);
        var caret = box.CaretIndex;

        await project.Paste.PasteCommand.ExecuteAsync(null);
        shell.Settle();
        Assert.True(project.Paste.IsPreviewing);
        Assert.False(box.IsFocused);
        WindowInput.Escape(shell.Window);
        shell.Settle();

        Assert.True(box.IsFocused);
        Assert.Equal((start, end, caret), (box.SelectionStart, box.SelectionEnd, box.CaretIndex));
    });

    [Fact]
    public Task Locking_with_the_review_open_forgets_the_paste() => WithReview((shell, project, _) =>
    {
        var path = shell.Session.VaultPath!;
        AutomationSurface.AssertNothingExposes(shell.Window, _pasted);

        shell.PressLock();

        Assert.True(shell.IsLocked);
        Assert.True(project.Paste.IsZeroed);
        Assert.Empty(project.Paste.Rows);
        Assert.Empty(project.Paste.Lines);
        using var vault = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(["STRIPE_KEY"], EnvResolution.List(vault, "billing", "dev").Variables.Select(variable => variable.Key));
        AutomationSurface.AssertNothingExposes(shell.Window, _pasted);
    });

    /// <summary>A review taller than the smallest window scrolls its lines and keeps its buttons in view.</summary>
    [Fact]
    public Task A_long_review_scrolls_its_lines_and_keeps_its_buttons_in_the_smallest_window() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-paste-long-");
        shell.Window.Width = Keypaste.Desktop.Views.Shell.WindowChrome.MinimumWidth;
        shell.Window.Height = Keypaste.Desktop.Views.Shell.WindowChrome.MinimumHeight;
        var project = shell.OpenProject();
        shell.Clipboard.Plant(string.Join('\n', Enumerable.Range(0, 40).Select(at => $"NAME_{at}={_pasted} # note")));
        await project.Paste.PasteCommand.ExecuteAsync(null);
        shell.Settle();

        var save = shell.Named<Button>("SavePaste");
        var bottom = save.TranslatePoint(new(0, save.Bounds.Height), shell.Window)!.Value.Y;
        Assert.True(bottom <= shell.Window.Bounds.Height, $"Add ends at {bottom} in a window {shell.Window.Bounds.Height} high");
        var rows = shell.Named<ItemsControl>("PasteRows").FindAncestorOfType<ScrollViewer>()!;
        Assert.True(rows.Extent.Height > rows.Viewport.Height, "40 lines do not scroll");
        Assert.True(rows.Viewport.Height >= 100, $"the lines have {rows.Viewport.Height} to show in");
    });

    private static Task WithReview(Action<RenderedShell, EnvProjectViewModel, Action> check) => WithReview((shell, project, unchanged) =>
    {
        check(shell, project, unchanged);
        return Task.CompletedTask;
    });

    private static Task WithReview(Func<RenderedShell, EnvProjectViewModel, Action, Task> check) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-paste-review-");
        var project = shell.OpenProject();
        var path = shell.Session.VaultPath!;
        var before = File.ReadAllBytes(path);
        shell.Clipboard.Plant($"STRIPE_KEY={_pasted}\nNEW_KEY={_pasted}\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        shell.Settle();
        Assert.True(project.Paste.IsPreviewing);
        await check(shell, project, () => Assert.Equal(before, File.ReadAllBytes(path)));
    });

    private static CheckBox Tick(RenderedShell shell, string key) =>
        shell.Window.GetVisualDescendants().OfType<CheckBox>().Single(box => box.IsEffectivelyVisible && box.DataContext is EnvPastePreviewRow row && row.Key == key && !box.Classes.Contains("review-link"));

    private static void Key(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }
}
