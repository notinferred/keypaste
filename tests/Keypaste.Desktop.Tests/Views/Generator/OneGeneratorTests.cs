using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Generator;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Generator;

/// <summary>
/// Every place makes a value in the same window: Apply puts it in the place the window names, Close and Escape leave that place as it was,
/// and the keyboard goes back to what opened it.
/// </summary>
[Trait("Level", "UI")]
public sealed class OneGeneratorTests
{
    [Fact]
    public Task New_item_edit_and_the_title_bar_open_the_same_window_and_change_their_field_only_on_Apply() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        shell.Tap(shell.Named<Button>("NewEntryGenerate"));
        Assert.Equal(("New item", "Password"), Opened(shell));
        items.Generators.Shown!.Generator.Length = 33;
        Assert.False(items.NewItem!.Password.HasValue);
        shell.Tap(shell.Named<Button>("UseGenerated"));
        Assert.Equal(33, items.NewItem.Password.MaskedLength);
        AssertClosed(shell, "NewEntryGenerate");
        items.CancelAddCommand.Execute(null);
        RenderedShell.Drain();

        items.Selected = items.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        items.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        Assert.Equal(("github", "Password"), Opened(shell));
        WindowInput.Escape(shell.Front);
        RenderedShell.Drain();
        AssertClosed(shell, "ReplacementPasswordGenerate");
        Assert.Equal(RenderedShell.Current, items.Detail.NewPassword.Compose());

        // Return applies the value from a setting, and the form behind does not save.
        shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        var chosen = items.Generators.Shown!.Reveal();
        shell.Named<Slider>("LengthSlider").Focus();
        WindowInput.Enter(shell.Front);
        RenderedShell.Drain();
        AssertClosed(shell, "ReplacementPasswordGenerate");
        Assert.Equal(chosen, items.Detail.NewPassword.Compose());
        Assert.True(items.Detail.IsEditing);
        items.Detail.CancelCommand.Execute(null);
        RenderedShell.Drain();

        // With nothing to fill it names no place, and Close and Copy take the place of Cancel and Apply.
        shell.Tap(shell.Named<Button>("GenerateButton"));
        Assert.Null(shell.Shell.Generators.Shown!.Place);
        Assert.False(shell.Named<Button>("UseGenerated").IsEffectivelyVisible || shell.Named<Button>("CopyBesideGenerated").IsEffectivelyVisible);
        Assert.Equal("Close", shell.Named<Button>("CloseGenerator").Content);
        var made = shell.Shell.Generators.Shown.Reveal();
        shell.Tap(shell.Named<Button>("CopyGenerated"));
        Assert.Equal(made, shell.Clipboard.Content);
        Assert.IsType<GeneratorWindow>(shell.Front);
        Assert.StartsWith("Generated password copied", shell.Named<TextBlock>("GeneratorNote").Text, StringComparison.Ordinal);
    });

    /// <summary>The screen the shell opens on asks the same window as every later one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_first_screen_after_the_unlock_opens_the_window(bool isNew) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-first-");
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);

        if (isNew)
        {
            items.BeginAddCommand.Execute(null);
            items.NewItem!.OpenGeneratorCommand.Execute(null);
        }
        else
        {
            items.Selected = items.Rows.Single(row => row.Title == "github");
            items.Detail!.GeneratePasswordCommand.Press();
        }

        shell.Settle();
        Assert.IsType<GeneratorWindow>(shell.Front);
    });

    /// <summary>With the generator in front its keys are its own: none acts on the item or the window behind it, and only Lock and Quit reach the app.</summary>
    [Fact]
    public Task Its_keys_reach_the_app_only_for_Lock_and_Quit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-chords-");
        shell.OpenPane();
        var generators = shell.Shell.Generators;
        generators.Open(new GeneratorWindowViewModel(generators, shell.Shell.Clipboard, _ => Task.FromResult<KeepFailure?>(null), new GeneratorUse(new GeneratorPlace("CRON_SECRET", "to shopfront dev"), _ => true) { FromCard = true }));
        shell.Settle();
        Assert.False(shell.Shell.IsCovered);

        var reach = shell.Commands.All.Where(command => command.Keys is [var keys, ..] && shell.Commands.ForChord(keys.Key, keys.KeyModifiers) is not null).Select(command => command.Header);
        Assert.Empty(reach.Except([Resources.Strings.LockLabel, Resources.Strings.QuitKeypaste]));
        Assert.All(shell.Commands.All.Where(command => command.Header is var header && header != Resources.Strings.LockLabel && header != Resources.Strings.QuitKeypaste), command => Assert.False(command.MenuCommand().CanExecute(null), command.Header));

        shell.PressCommand(PhysicalKey.W);
        shell.Settle();
        Assert.Null(generators.Shown);
        Assert.True(shell.Window.IsVisible);
        Assert.NotNull(shell.Commands.ForChord(Key.W, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control));
    });

    [Fact]
    public Task The_app_waits_behind_it_and_a_lock_closes_it_and_forgets_the_value() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-lock-");
        shell.Tap(shell.Named<Button>("GenerateButton"));
        Assert.True(shell.Named<Border>("GeneratorShade").IsEffectivelyVisible);
        Assert.True(shell.Shell.IsCovered);
        var shown = shell.Shell.Generators.Shown!;

        shell.PressLock();

        Assert.Same(shell.Window, shell.Front);
        Assert.True(shown.Value.IsZeroed);
        Assert.Null(shown.Reveal());
    });

    [Fact]
    public Task It_opens_alone_while_the_apps_window_is_closed_and_keeps_what_is_copied() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-alone-");
        shell.Window.Hide();
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();

        Assert.IsType<GeneratorWindow>(shell.Front);
        Assert.Null(shell.Front.Owner);
        Assert.False(shell.Window.IsVisible);
        Assert.True(shell.Named<SelectableReveal>("GeneratedValue").IsRevealed);
        WindowInput.Enter(shell.Front);
        shell.Settle();
        Assert.Single(shell.Session.Unlocked!.ReadGeneratorHistory());
        shell.Window.Show();
    });

    /// <summary>The window keeps its size and every control its place whatever is set, so nothing moves under the pointer.</summary>
    [Fact]
    public Task Nothing_changes_size_or_moves_whatever_is_set() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-size-");
        shell.Tap(shell.Named<Button>("GenerateButton"));
        var generator = shell.Shell.Generators.Shown!.Generator;
        var before = Places();

        generator.Length = GeneratorViewModel.MinimumLength;
        Assert.Equal(before, Places());
        generator.Length = GeneratorViewModel.MaximumLength;
        Assert.Equal(before, Places());
        generator.Uppercase = generator.Lowercase = generator.Digits = generator.Symbols = false;
        Assert.NotNull(shell.Named<TextBlock>("GeneratorNote").Text);
        Assert.Equal(before, Places());
        generator.UseWords = true;
        Assert.Equal(before, Places());
        generator.WordCount = GeneratorViewModel.MaximumWords;
        Assert.Equal(before, Places());

        (Size, double, double, double) Places()
        {
            shell.Settle();
            shell.Front.UpdateLayout();
            double Top(string name) => shell.Named<Control>(name).TranslatePoint(default, shell.Front)!.Value.Y;
            return (shell.Front.ClientSize, Top("GeneratorKind"), Top(generator.UseWords ? "WordsSlider" : "LengthSlider"), Top("CloseGenerator"));
        }
    });

    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task A_long_value_scrolls_in_its_two_lines_and_is_applied_whole(int zoom) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);
        try
        {
            using var shell = new RenderedShell("keypaste-one-generator-long-");
            var detail = shell.OpenPane();
            detail.GeneratePasswordCommand.Execute(null);
            shell.Settle();
            var box = shell.Named<ScrollViewer>("GeneratedValueBox");
            Assert.InRange(box.Extent.Height, 1, box.Viewport.Height);
            shell.Shell.Generators.Shown!.Generator.Length = 64;
            shell.Settle();
            Assert.Equal(46, box.Extent.Height, 1.0);
            Assert.InRange(box.Extent.Height, 1, box.Viewport.Height + 0.5);
            shell.Shell.Generators.Shown!.Generator.Length = GeneratorViewModel.MaximumLength;
            shell.Settle();

            var value = shell.Named<SelectableReveal>("GeneratedValue");
            Assert.Equal(46, box.Viewport.Height, 1.0);
            Assert.True(box.Extent.Height > 3 * box.Viewport.Height);
            Assert.True(value.Focus(NavigationMethod.Tab));
            Press(PhysicalKey.End, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
            Assert.Equal(box.Extent.Height, box.Offset.Y + box.Viewport.Height, 2.0);
            Press(PhysicalKey.Home, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
            Assert.Equal(0, box.Offset.Y);

            var whole = value.Rendered;
            Assert.Equal(GeneratorViewModel.MaximumLength, whole.Length);
            shell.Tap(shell.Named<Button>("UseGenerated"));
            Assert.True(detail.NewPassword.Holds(whole));

            void Press(PhysicalKey key, RawInputModifiers modifiers)
            {
                shell.Front.KeyPressQwerty(key, modifiers);
                shell.Front.KeyReleaseQwerty(key, modifiers);
                shell.Settle();
            }
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });

    [Theory]
    [InlineData("300", 256)]
    [InlineData("5", 8)]
    [InlineData("50", 50)]
    public Task Return_applies_the_length_the_box_was_typed_to_held_to_its_range(string typed, int length) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-typed-");
        var detail = shell.OpenPane();
        detail.GeneratePasswordCommand.Execute(null);
        shell.Settle();
        var box = shell.Named<NumericUpDown>("LengthNumber").GetVisualDescendants().OfType<TextBox>().Single();
        Assert.True(box.Focus(NavigationMethod.Tab));
        box.SelectAll();

        foreach (var digit in typed)
        {
            shell.Front.KeyTextInput(digit.ToString());
            RenderedShell.Drain();
        }

        WindowInput.Enter(shell.Front);
        shell.Settle();
        Assert.Null(detail.Generators.Shown);
        Assert.Equal(length, detail.NewPassword.Length);
    });

    /// <summary>On a screen too low for it at 200%, the body scrolls to its last setting and the foot stays.</summary>
    [Fact]
    public Task At_double_size_on_a_small_screen_every_control_can_be_reached() => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(200);
        try
        {
            using var shell = new RenderedShell("keypaste-generator-fit-");
            shell.Tap(shell.Named<Button>("GenerateButton"));
            var window = (GeneratorWindow)shell.Front;
            window.OpensOn = () => new Keypaste.Desktop.Views.Shell.ScreenArea(new PixelRect(0, 0, 1280, 720), 1);
            window.InvalidateMeasure();
            ((Control)window.Content!).InvalidateMeasure();
            shell.Settle();
            Assert.InRange(window.ClientSize.Height, 1, 720);
            Assert.InRange(window.ClientSize.Width, 1, 1280);

            foreach (var name in (string[])["AvoidLookalikes", "GeneratedValue", "CloseGenerator"])
            {
                var control = shell.Named<Control>(name);
                Assert.True(control.Focus(NavigationMethod.Tab), name);
                shell.Settle();
                var at = control.TranslatePoint(new Point(0, control.Bounds.Height), window)!.Value.Y;
                Assert.InRange(at, 1, window.ClientSize.Height);
            }
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });

    /// <summary>A request that takes another's place waits a second before Apply, so a press meant for the first never fills the second.</summary>
    [Fact]
    public Task A_request_that_takes_anothers_place_is_applied_only_after_a_second() => HeadlessSession.On(() =>
    {
        var clock = new ManualClock(AppClock.Start);
        using var clipboard = new Keypaste.Desktop.Clipboard.ClipboardCountdown(new FakeClipboard(), clock);
        using var first = new Keypaste.Desktop.Presentation.SecretField(clipboard);
        using var second = new Keypaste.Desktop.Presentation.SecretField(clipboard);
        var generators = new Generators(clock: clock);
        Open(first);
        Open(second);

        generators.Shown!.UseCommand.Press();
        Assert.False(first.HasValue || second.HasValue);
        clock.Advance(Generators.Settles);
        generators.Shown!.UseCommand.Press();
        Assert.False(first.HasValue);
        Assert.True(second.HasValue);
        Assert.Null(generators.Shown);

        void Open(Keypaste.Desktop.Presentation.SecretField field) =>
            generators.Open(new GeneratorWindowViewModel(generators, clipboard, _ => Task.FromResult<KeepFailure?>(null), new GeneratorUse(new GeneratorPlace("github", "Password"), GeneratorUse.Into(field)) { Target = field }));
    });

    private static (string? Name, string? Detail) Opened(RenderedShell shell)
    {
        RenderedShell.Drain();
        Assert.IsType<GeneratorWindow>(shell.Front);
        Assert.Same(shell.Window, shell.Front.Owner);
        return (shell.Named<TextBlock>("GeneratorPlaceName").Text, shell.Named<TextBlock>("GeneratorPlaceDetail").Text);
    }

    private static void AssertClosed(RenderedShell shell, string opener)
    {
        Assert.Same(shell.Window, shell.Front);
        Assert.Equal(opener, (shell.Window.FocusManager?.GetFocusedElement() as Control)?.Name);
    }
}
