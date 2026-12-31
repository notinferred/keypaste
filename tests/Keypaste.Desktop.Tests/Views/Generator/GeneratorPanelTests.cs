using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.Views.Generator;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Generator;

/// <summary>The generator's panel: its size, its slider of lengths, where a passphrase's lines end, and menus that keep their own keys and presses.</summary>
[Trait("Level", "UI")]
public sealed class GeneratorPanelTests
{
    [Fact]
    public Task It_is_480_wide_with_a_close_button_of_30_in_its_top_right_corner() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-size-");
        var card = shell.Named<SheetBox>("GeneratorCard");
        var close = shell.Named<Button>("CloseGeneratorCross");
        var at = close.TranslatePoint(default, card)!.Value;
        Assert.Equal(480, card.Bounds.Width);
        Assert.Equal((new Size(30, 30), new Point(480 - 16 - 30, 16)), (close.Bounds.Size, at));
        Assert.Equal(18, Assert.IsType<KpIcon>(close.Content).Size);
        Assert.Contains("primary", shell.Named<Button>("CopyGenerated").Classes);

        shell.Tap(close);
        Assert.Null(shell.Shell.Generators.Shown);
    });

    /// <summary>Up to 64 takes most of the travel, 256 is its end, and every length between has a place that gives it back.</summary>
    [Fact]
    public Task The_length_slider_gives_most_of_its_travel_to_usual_lengths_and_reaches_every_one() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-slider-");
        var slider = shell.Named<LengthSlider>("LengthSlider");
        var generator = shell.Shell.Generators.Shown!.Generator;

        Assert.Equal((0, 0.36, 0.82, 1), (slider.PlaceOf(8), Math.Round(slider.PlaceOf(20), 3), Math.Round(slider.PlaceOf(64), 3), slider.PlaceOf(256)));
        Assert.All(Enumerable.Range(8, 249), length => Assert.Equal(length, slider.LengthAt(slider.PlaceOf(length))));

        Assert.True(slider.Focus(NavigationMethod.Tab));
        Press(PhysicalKey.Home, 8);
        Press(PhysicalKey.ArrowLeft, 8);
        Press(PhysicalKey.ArrowRight, 9);
        Press(PhysicalKey.ArrowUp, 10);
        Press(PhysicalKey.ArrowDown, 9);
        Press(PhysicalKey.PageUp, 19);
        Press(PhysicalKey.PageDown, 9);
        Press(PhysicalKey.End, 256);
        Press(PhysicalKey.ArrowRight, 256);
        Press(PhysicalKey.ArrowLeft, 255);

        // What the pointer sets is a whole length, and the thumb stands at it.
        slider.Value = slider.PlaceOf(40) + 0.001;
        Assert.Equal((40, slider.PlaceOf(40)), (generator.Length, slider.Value));

        generator.Length = 100;
        shell.Settle();
        var spoken = ControlAutomationPeer.CreatePeerForElement(slider).GetProvider<IRangeValueProvider>()!;
        Assert.Equal((100, 8, 256, 1), (spoken.Value, spoken.Minimum, spoken.Maximum, spoken.SmallChange));
        spoken.SetValue(33);
        Assert.Equal(33, generator.Length);

        void Press(PhysicalKey key, int length)
        {
            Tap(shell, key);
            Assert.Equal(length, generator.Length);
        }
    });

    [Fact]
    public Task A_drag_along_the_slider_reaches_every_usual_length_and_both_ends() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-drag-");
        var slider = shell.Named<LengthSlider>("LengthSlider");
        var generator = shell.Shell.Generators.Shown!.Generator;
        Point At(double x) => slider.TranslatePoint(new Point(x, slider.Bounds.Height / 2), shell.Front)!.Value;

        shell.Front.MouseDown(At(slider.Bounds.Width / 2), MouseButton.Left);
        Assert.InRange(generator.Length, 30, 60);
        var reached = new HashSet<int>();

        for (var x = 0d; x <= slider.Bounds.Width; x += 0.5)
        {
            shell.Front.MouseMove(At(x), RawInputModifiers.LeftMouseButton);
            reached.Add(generator.Length);
        }

        Assert.Empty(Enumerable.Range(8, 57).Except(reached));
        shell.Front.MouseMove(At(slider.Bounds.Width + 20), RawInputModifiers.LeftMouseButton);
        Assert.Equal(256, generator.Length);
        shell.Front.MouseMove(At(-20), RawInputModifiers.LeftMouseButton);
        Assert.Equal(8, generator.Length);
        shell.Front.MouseUp(At(-20), MouseButton.Left);
    });

    /// <summary>Each line of a passphrase ends after a separator, and a password's lines are full.</summary>
    [Fact]
    public Task A_passphrases_lines_end_after_a_separator() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-words-");
        var shown = shell.Shell.Generators.Shown!;
        shown.Generator.UseWords = true;
        shown.Generator.WordCount = 32;
        shown.Generator.Separator = "_";
        shell.Settle();
        var value = shell.Named<SelectableReveal>("GeneratedValue");
        var text = value.Rendered;
        Assert.Equal('_', value.BreaksAfter);
        var ends = Ends();
        Assert.True(ends.Count > 5);
        Assert.All(ends, end => Assert.Equal('_', text[end - 1]));

        // A separator that ends no line within its room leaves the word cut, so nothing runs past the box.
        value.BreaksAfter = '!';
        Assert.NotEmpty(Ends());

        shown.Generator.UseWords = false;
        shown.Generator.Length = 100;
        shell.Settle();
        Assert.Null(value.BreaksAfter);

        List<int> Ends()
        {
            var style = new LineStyle(value.RenderedFontFamily, value.RenderedFontSize, value.LineHeight, value.Foreground, null, null, value.FillsLines, value.BreaksAfter);
            using var lines = style.Layout(text, value.Bounds.Width, 0);
            Assert.All(lines.TextLines, line => Assert.True(line.Width <= value.Bounds.Width + 0.5));
            return [.. lines.TextLines.SkipLast(1).Select(line => line.FirstTextSourceIndex + line.Length)];
        }
    });

    /// <summary>Return and Escape in an open menu choose and close it there, and neither uses the value nor closes the window.</summary>
    [Fact]
    public Task An_open_menu_keeps_Return_and_Escape() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-menu-");
        var generators = shell.Shell.Generators;
        var kind = shell.Named<ComboBox>("GeneratorKind");
        Assert.True(kind.Focus(NavigationMethod.Tab));
        Tap(shell, PhysicalKey.Enter);
        Assert.True(kind.IsDropDownOpen);
        Tap(shell, PhysicalKey.Escape);
        Assert.False(kind.IsDropDownOpen);
        Assert.NotNull(generators.Shown);

        Tap(shell, PhysicalKey.Enter);
        Tap(shell, PhysicalKey.ArrowDown);
        Tap(shell, PhysicalKey.Enter);
        Assert.True(generators.Shown!.Generator.UseWords);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.NotNull(generators.Shown);
    });

    /// <summary>A separator an item remembers joins the menu as the one chosen, and stays offered once another is.</summary>
    [Fact]
    public Task A_remembered_separator_is_the_menus_choice() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-between-");
        var generator = shell.Shell.Generators.Shown!.Generator;
        generator.UseWords = true;
        shell.Settle();
        var between = shell.Named<ComboBox>("SeparatorBetween");
        Assert.Equal((".", 3), (generator.Separator, between.ItemCount));

        generator.Separator = "\\";
        shell.Settle();
        Assert.Equal(("\\", 3, 4), (generator.Separator, between.SelectedIndex, between.ItemCount));
        Assert.Contains('\\', shell.Named<SelectableReveal>("GeneratedValue").Rendered);

        between.SelectedIndex = 1;
        Assert.Equal(("_", 4), (generator.Separator, between.ItemCount));
    });

    /// <summary>A press on the title moves the window; one on a menu opens it.</summary>
    [Fact]
    public Task The_window_moves_by_its_title_and_not_by_a_menu() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-move-");
        var window = Assert.IsType<GeneratorWindow>(shell.Front);
        var moves = 0;
        window.StartMove = _ => moves++;

        shell.Tap(shell.Named<TextBlock>("GeneratorTitle"));
        Assert.Equal(1, moves);
        shell.Tap(shell.Named<ComboBox>("GeneratorKind"));
        Assert.Equal(1, moves);
        Assert.True(shell.Named<ComboBox>("GeneratorKind").IsDropDownOpen);
    });

    /// <summary>The foot says the strength in one word, its bits in its tooltip, until there is something to say in its place.</summary>
    [Fact]
    public Task A_note_takes_the_strengths_place() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-foot-");
        var strength = shell.Named<TextBlock>("StrengthWord");
        var shown = shell.Shell.Generators.Shown!;
        Assert.Equal((shown.Strength, shown.StrengthTip), (strength.Text, ToolTip.GetTip(strength)));
        Assert.Matches("^About [0-9]+ bits", shown.StrengthTip);

        shown.Generator.Uppercase = shown.Generator.Lowercase = shown.Generator.Digits = shown.Generator.Symbols = false;
        shell.Settle();
        Assert.False(strength.IsVisible);
        Assert.Equal("Choose at least one kind of character.", shell.Named<TextBlock>("GeneratorNote").Text);
        Assert.DoesNotContain(shell.Named<TextBlock>("GeneratorNote").TextLayout.TextLines, line => line.HasCollapsed);
    });

    /// <summary>A long name is cut on screen, named whole in its tooltip and to a screen reader, and its detail stays readable.</summary>
    [Fact]
    public Task A_long_name_is_cut_only_on_screen() => HeadlessSession.On(() =>
    {
        const string long_ = "The shared account of the whole design team and everyone who ever joins it";
        using var shell = new RenderedShell("keypaste-panel-name-");
        var generators = shell.Shell.Generators;
        generators.Open(new GeneratorWindowViewModel(generators, shell.Shell.Clipboard, _ => Task.FromResult<KeepFailure?>(null), new GeneratorUse(new GeneratorPlace(long_, "Password · Work"), _ => true)));
        shell.Settle();
        var name = shell.Named<TextBlock>("GeneratorPlaceName");
        Assert.True(name.TextLayout.TextLines[0].HasCollapsed);
        Assert.Equal((long_, long_), (ToolTip.GetTip(name), ControlAutomationPeer.CreatePeerForElement(name).GetName()));
        var detail = shell.Named<TextBlock>("GeneratorPlaceDetail");
        Assert.Equal("Password · Work", detail.Text);
        Assert.True(detail.IsEffectivelyVisible);
        Assert.Equal("Cancel", shell.Named<Button>("CloseGenerator").Content);
        Assert.True(shell.Named<Button>("CopyBesideGenerated").IsEffectivelyVisible);
    });

    private static RenderedShell Opened(string prefix)
    {
        var shell = new RenderedShell(prefix);
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        return shell;
    }

    private static void Tap(RenderedShell shell, PhysicalKey key)
    {
        shell.Front.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Front.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }
}
