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
using Keypaste.Desktop.Platform;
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

    /// <summary>Converting deletes the file for good, so Return does it only on its own button: not as the review opens, nor on a line, which it never ticks again.</summary>
    [Fact]
    public Task Return_outside_the_buttons_changes_nothing_and_never_ticks_a_line() => WithReview((shell, project, source, unchanged) =>
    {
        Key(shell, PhysicalKey.Enter);
        Key(shell, PhysicalKey.Enter);
        Assert.False(shell.Named<ComboBox>("ReviewStage").IsDropDownOpen);
        StillAsks();

        Key(shell, PhysicalKey.Tab);
        Key(shell, PhysicalKey.Enter);
        Assert.True(Ticks(shell)[0].IsChecked);
        StillAsks();

        Key(shell, PhysicalKey.Space);
        Assert.False(Ticks(shell)[0].IsChecked);

        foreach (var modifiers in new[] { RawInputModifiers.None, RawInputModifiers.None, RawInputModifiers.Shift, RawInputModifiers.Control })
        {
            Key(shell, PhysicalKey.Enter, modifiers);
            Assert.False(Ticks(shell)[0].IsChecked, "Return ticked the line left out");
            StillAsks();
        }

        void StillAsks()
        {
            Assert.True(project.Folder.IsReviewingMove, "Return answered the review");
            Assert.True(File.Exists(source));
            unchanged();
        }
    });

    [Fact]
    public Task Return_on_its_own_button_converts() => WithReview((shell, project, source, _) =>
    {
        for (var press = 0; !shell.Named<Button>("ConfirmMove").IsFocused; press++)
        {
            Assert.True(press < 12, "Tab never reached Import and convert to references");
            Key(shell, PhysicalKey.Tab);
        }

        Key(shell, PhysicalKey.Enter);
        Eventually.Holds(() => { shell.Settle(); return !project.Folder.IsReviewingMove && !File.Exists(source); }, TimeSpan.FromSeconds(10), "the conversion never finished");
        Assert.Equal(_imported, shell.Session.Read(vault => Held(vault, "STRIPE_KEY"), string.Empty));
    });

    /// <summary>A value cut at a comment, or holding a name keypaste doesn't fill in, is said on its line before the only full copy can go.</summary>
    [Fact]
    public Task A_line_says_what_the_reader_changed_in_it_and_never_the_value() => WithReview((shell, _, _, _) =>
    {
        var rows = shell.Named<ItemsControl>("MoveRows");
        var cut = Said("CUT_KEY");
        var literal = Said("LITERAL_KEY");
        Assert.Contains(cut, text => text.Contains(" #", StringComparison.Ordinal) && text.Contains("quot", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(literal, text => text.Contains("${", StringComparison.Ordinal));
        Assert.DoesNotContain(Said("PLAIN_KEY"), text => text.Contains('#', StringComparison.Ordinal) || text.Contains('$', StringComparison.Ordinal));
        Assert.Contains(" #", AutomationProperties.GetHelpText(Ticks(shell).Single(tick => Named(tick) == "CUT_KEY")), StringComparison.Ordinal);
        AutomationSurface.AssertNothingExposes(shell.Window, _imported);
        AutomationSurface.AssertNothingExposes(shell.Window, "SENTINEL-CUT");
        Assert.DoesNotContain(cut.Concat(literal), text => text.Contains("SENTINEL", StringComparison.Ordinal));

        List<string> Said(string key) =>
            [.. rows.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && text.DataContext is EnvPastePreviewRow row && row.Key == key).Select(text => text.Text ?? string.Empty)];
    }, $"PLAIN_KEY={_imported}\nCUT_KEY={_imported} # SENTINEL-CUT\nLITERAL_KEY={_imported}${{HOME}}\n");

    /// <summary>What converting deletes is said beside its button at every size and zoom, never scrolled away from it.</summary>
    [Theory]
    [InlineData(1280, 800, 100)]
    [InlineData(1280, 800, 200)]
    [InlineData(720, 520, 100)]
    [InlineData(720, 520, 125)]
    [InlineData(720, 520, 150)]
    [InlineData(720, 520, 200)]
    public Task What_converting_deletes_stays_in_view_with_its_button(int width, int height, int zoom) => WithReview((shell, project, _, _) =>
    {
        InterfaceZoom.Set(zoom);

        try
        {
            shell.Window.Width = width;
            shell.Window.Height = height;
            shell.Settle();

            var caption = shell.Named<TextBlock>("ConvertCaption");
            var losses = shell.Named<TextBlock>("ConvertLosses");
            var convert = shell.Named<Button>("ConfirmMove");
            Assert.EndsWith("You can’t undo this.", caption.Text, StringComparison.Ordinal);
            Assert.True(convert.IsEffectivelyEnabled);
            Assert.True(caption.IsEffectivelyVisible);
            Assert.Null(caption.FindAncestorOfType<ScrollViewer>()?.FindAncestorOfType<SheetBox>());
            Assert.True(losses.IsEffectivelyVisible);
            Assert.Null(losses.FindAncestorOfType<ScrollViewer>()?.FindAncestorOfType<SheetBox>());
            var (said, button, sheet) = (In(shell, caption).Union(In(shell, losses)), In(shell, convert), In(shell, convert.FindAncestorOfType<SheetBox>()!));
            var window = new Rect(shell.Window.ClientSize);
            Assert.True(window.Contains(said) && sheet.Contains(said), $"the sentences are at {said} in a sheet at {sheet} and a window of {window}");
            Assert.True(window.Contains(button) && sheet.Contains(button), $"the button is at {button} in a sheet at {sheet} and a window of {window}");
            Assert.True(said.Bottom <= button.Top, $"the sentences end at {said.Bottom}, under the button's top at {button.Top}");

            Ticks(shell)[0].Command!.Execute(null);
            shell.Settle();
            Assert.False(caption.IsEffectivelyVisible);
            Assert.False(convert.IsEffectivelyEnabled);
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    }, "# one\n# two\n" + string.Join('\n', Enumerable.Range(0, 20).Select(at => $"NAME_{at}={_imported}")) + "\nLAST=abc #def\n");

    /// <summary>A comment, or a value's text read as one, is gone for good once the file is deleted, so the review counts them and never shows what one says.</summary>
    [Theory]
    [InlineData("# SENTINEL-NOTE\nNEW_KEY=1\n  # OLD_KEY=SENTINEL-NOTE\n#\n", "Conversion doesn’t keep 3 comment lines.")]
    [InlineData("# SENTINEL-NOTE\nNEW_KEY=1\n", "Conversion doesn’t keep 1 comment line.")]
    [InlineData("NEW_KEY=1 # SENTINEL-NOTE\n", "Conversion doesn’t keep the text after ' #' in 1 value.")]
    [InlineData("NEW_KEY=\"1\" # SENTINEL-NOTE\n", "Conversion doesn’t keep the text after ' #' in 1 value.")]
    [InlineData("NEW_KEY=1 # SENTINEL-NOTE\nLAST=abc #SENTINEL-NOTE\n", "Conversion doesn’t keep the text after ' #' in 2 values.")]
    [InlineData("# SENTINEL-NOTE\nNEW_KEY=1\n#\nLAST=abc #SENTINEL-NOTE\n", "Conversion doesn’t keep 2 comment lines or the text after ' #' in 1 value.")]
    [InlineData("NEW_KEY=${HOME}\n", null)]
    [InlineData("\nNEW_KEY=1\n", null)]
    public Task Converting_a_file_says_how_much_of_it_is_lost(string text, string? said) => WithReview((shell, _, _, _) =>
    {
        var losses = shell.Named<TextBlock>("ConvertLosses");
        Assert.True(shell.Named<TextBlock>("ConvertCaption").IsEffectivelyVisible);
        Assert.Equal(said is not null, losses.IsEffectivelyVisible);
        AutomationSurface.AssertNothingExposes(shell.Window, "SENTINEL-NOTE");
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.Contains("SENTINEL-NOTE", StringComparison.Ordinal) == true);

        if (said is not null)
        {
            Assert.Equal(said, losses.Text);
        }

        Ticks(shell)[0].Command!.Execute(null);
        shell.Settle();
        Assert.False(losses.IsEffectivelyVisible, "a file that can only be kept says what conversion loses");
    }, text);

    /// <summary>The lines end between two of them: a line shows with its whole first line or not at all, its type's chip and hairline included.</summary>
    [Theory]
    [InlineData(1280, 800, "NAME_{0}=value")]
    [InlineData(1280, 800, "NAME_{0}=value #cut")]
    [InlineData(720, 520, "NAME_{0}=value")]
    [InlineData(720, 520, "NAME_{0}=value #cut")]
    [InlineData(720, 520, "A_LONG_VARIABLE_NAME_THAT_TAKES_MORE_THAN_ONE_LINE_IN_THE_SMALLEST_WINDOW_{0}=value")]
    public Task Nothing_of_the_next_line_shows_under_the_last(int width, int height, string line) => WithReview((shell, _, _, _) =>
    {
        shell.Window.Width = width;
        shell.Window.Height = height;
        shell.Settle();

        var rows = shell.Named<ItemsControl>("MoveRows");
        var room = In(shell, rows.FindAncestorOfType<ScrollViewer>()!);
        var showing = rows.GetRealizedContainers().Where(row => In(shell, row).Top < room.Bottom - 0.5).ToList();
        Assert.InRange(showing.Count, 1, 19);
        var last = showing[^1].GetVisualDescendants().OfType<Control>().Where(part => part.IsEffectivelyVisible && part is CheckBox or Button).ToList();
        Assert.NotEmpty(last);
        Assert.All(last, part => Assert.True(In(shell, part).Bottom <= room.Bottom + 0.5, $"{part} ends at {In(shell, part).Bottom}, past the lines' end at {room.Bottom}"));
    }, string.Join('\n', Enumerable.Range(0, 20).Select(at => line.Replace("{0}", $"{at}", StringComparison.Ordinal))));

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

    private static Task WithReview(Action<RenderedShell, EnvProjectViewModel, string, Action> check, string? text = null) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-env-review-");
        var project = shell.OpenProject();
        var path = shell.Session.VaultPath!;
        var before = File.ReadAllBytes(path);
        var source = Path.Combine(shell.Home, FolderEnvScan.DotEnvName);
        File.WriteAllText(source, text ?? $"STRIPE_KEY={_imported}\nNEW_KEY={_imported}\n");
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

    private static Rect In(RenderedShell shell, Control control) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(shell.Window)!.Value);

    private static void Key(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        shell.Settle();
    }
}
