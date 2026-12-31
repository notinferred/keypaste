using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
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

    /// <summary>Anywhere in the row's height between the label and the number moves the thumb there at once, with the keyboard, and never the window.</summary>
    [Theory]
    [InlineData("LengthSlider", -15)]
    [InlineData("LengthSlider", 15)]
    [InlineData("WordsSlider", -15)]
    [InlineData("WordsSlider", 15)]
    public Task A_press_off_the_line_moves_the_thumb_there_and_goes_on_as_a_drag(string name, double off) => HeadlessSession.On(() =>
    {
        using var shell = OpenedOn(name);
        var slider = shell.Named<Slider>(name);
        var window = Assert.IsType<GeneratorWindow>(shell.Front);
        var moves = 0;
        window.StartMove = _ => moves++;
        var before = Set(shell, name);

        shell.Front.MouseDown(At(shell, slider, 0.6, off), MouseButton.Left);
        Assert.NotEqual(before, Set(shell, name));
        Assert.Equal(At(shell, slider, 0.6).X, Centre(shell, slider), slider is LengthSlider ? 2.0 : 5.0);
        Assert.True(slider.IsFocused);
        Assert.Equal(0, moves);

        shell.Front.MouseMove(At(shell, slider, 0.2, off), RawInputModifiers.LeftMouseButton);
        Assert.Equal(At(shell, slider, 0.2).X, Centre(shell, slider), slider is LengthSlider ? 4.0 : 5.0);
        shell.Front.MouseUp(At(shell, slider, 0.2, off), MouseButton.Left);
        var left = Set(shell, name);
        shell.Front.MouseMove(At(shell, slider, 0.9, off));
        Assert.Equal(left, Set(shell, name));

        Tap(shell, PhysicalKey.ArrowRight);
        Assert.Equal(left + 1, Set(shell, name));
    });

    /// <summary>The label belongs to the slider: a press on it, or anywhere in the row that isn't the slider or the number, gives the slider the keyboard and changes nothing.</summary>
    [Theory]
    [InlineData("LengthSlider", 16, 19)]
    [InlineData("LengthSlider", 90, 1)]
    [InlineData("LengthSlider", 438, 19)]
    [InlineData("WordsSlider", 16, 19)]
    [InlineData("WordsSlider", 2, 36)]
    public Task A_press_on_the_label_gives_the_slider_the_keyboard(string name, double x, double y) => HeadlessSession.On(() =>
    {
        using var shell = OpenedOn(name);
        var slider = shell.Named<Slider>(name);
        var row = slider.FindAncestorOfType<FieldRow>()!;
        var moves = 0;
        Assert.IsType<GeneratorWindow>(shell.Front).StartMove = _ => moves++;
        var before = Set(shell, name);
        var at = row.TranslatePoint(new Point(x, y), shell.Front)!.Value;

        shell.Front.MouseDown(at, MouseButton.Left);
        shell.Front.MouseMove(At(shell, slider, 0.9), RawInputModifiers.LeftMouseButton);
        shell.Front.MouseUp(At(shell, slider, 0.9), MouseButton.Left);

        Assert.True(slider.IsFocused);
        Assert.Equal((before, 0), (Set(shell, name), moves));
        Tap(shell, PhysicalKey.ArrowRight);
        Assert.Equal(before + 1, Set(shell, name));
    });

    [Theory]
    [InlineData("LengthSlider", 256, 8)]
    [InlineData("WordsSlider", 32, 6)]
    public Task A_drag_goes_on_past_the_window_until_the_release(string name, int most, int least) => HeadlessSession.On(() =>
    {
        using var shell = OpenedOn(name);
        var slider = shell.Named<Slider>(name);
        shell.Front.MouseDown(At(shell, slider, 1), MouseButton.Left);
        Assert.Equal(most, Set(shell, name));
        shell.Front.MouseMove(new Point(shell.Front.Width + 300, -200), RawInputModifiers.LeftMouseButton);
        Assert.Equal(most, Set(shell, name));
        shell.Front.MouseMove(new Point(At(shell, slider, 0.5).X, -200), RawInputModifiers.LeftMouseButton);
        Assert.InRange(Set(shell, name), least + 1, most - 1);
        shell.Front.MouseMove(new Point(-300, shell.Front.Height + 300), RawInputModifiers.LeftMouseButton);
        Assert.Equal(least, Set(shell, name));
        shell.Front.MouseUp(new Point(-300, shell.Front.Height + 300), MouseButton.Left);
        shell.Front.MouseMove(At(shell, slider, 0.5));
        Assert.Equal(least, Set(shell, name));
    });

    /// <summary>A thumb caught off its centre stays under the pointer where it was caught.</summary>
    [Theory]
    [InlineData("LengthSlider", 5)]
    [InlineData("LengthSlider", -5)]
    [InlineData("WordsSlider", 5)]
    [InlineData("WordsSlider", -5)]
    public Task A_thumb_caught_off_its_centre_never_jumps(string name, double caught) => HeadlessSession.On(() =>
    {
        using var shell = OpenedOn(name);
        var slider = shell.Named<Slider>(name);
        var before = Set(shell, name);
        var from = new Point(Centre(shell, slider) + caught, At(shell, slider, 0).Y);

        shell.Front.MouseDown(from, MouseButton.Left);
        shell.Front.MouseMove(from, RawInputModifiers.LeftMouseButton);
        Assert.Equal(before, Set(shell, name));

        shell.Front.MouseMove(from + new Vector(60, 0), RawInputModifiers.LeftMouseButton);
        Assert.Equal(from.X + 60 - caught, Centre(shell, slider), slider is LengthSlider ? 2.0 : 5.0);
        shell.Front.MouseMove(from, RawInputModifiers.LeftMouseButton);
        Assert.Equal(before, Set(shell, name));
        shell.Front.MouseUp(from, MouseButton.Left);
    });

    /// <summary>The slider's room is the row's whole height and all there is between the label's column and the number, which the row's height does not grow for.</summary>
    [Theory]
    [InlineData("LengthSlider", "LengthNumber")]
    [InlineData("WordsSlider", "WordsNumber")]
    public Task The_whole_row_between_the_label_and_the_number_answers(string name, string number) => HeadlessSession.On(() =>
    {
        using var shell = OpenedOn(name);
        var slider = shell.Named<Slider>(name);
        var row = slider.FindAncestorOfType<FieldRow>()!;
        Assert.Equal((38, 38), (row.Bounds.Height, slider.Bounds.Height));
        var start = slider.TranslatePoint(default, row)!.Value.X;
        Assert.Equal(14 + 110, start, 1.0);
        Assert.Equal(shell.Named<Control>(number).TranslatePoint(default, row)!.Value.X, start + slider.Bounds.Width, 0.5);

        foreach (var at in (Point[])[new(1, 1), new(slider.Bounds.Width - 1, 1), new(1, 36), new(slider.Bounds.Width - 1, 36)])
        {
            var hit = shell.Front.InputHitTest(slider.TranslatePoint(at, shell.Front)!.Value) as Visual;
            Assert.True(hit is not null && (hit == slider || slider.IsVisualAncestorOf(hit)), $"{at} is not the slider's");
        }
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

    /// <summary>A strength is only ever the shown value's: none is said while a long one is estimated, and what stands beside it stays where it was.</summary>
    [Fact]
    public Task No_strength_shows_while_a_long_value_is_estimated() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-estimate-");
        var shown = shell.Shell.Generators.Shown!;
        var history = shell.Named<Button>("OpenHistoryFromGenerator");
        double Left() => history.TranslatePoint(default, shell.Front)!.Value.X;
        shown.Generator.Uppercase = shown.Generator.Lowercase = shown.Generator.Symbols = false;
        shown.Generator.Length = 8;
        shell.Settle();
        Assert.Equal("Weak", shown.Strength);
        var left = Left();

        shown.Generator.Length = 200;
        Assert.Equal((null, string.Empty, string.Empty), (shown.StrengthBits, shown.Strength, shown.StrengthTip));
        shell.Front.UpdateLayout();
        Assert.Equal(left, Left());
        Assert.Empty(shell.Named<TextBlock>("StrengthWord").Text ?? string.Empty);
    });

    /// <summary>The window calls a passphrase one, on screen, to a screen reader and on the clipboard's countdown.</summary>
    [Fact]
    public Task A_passphrase_is_called_one() => HeadlessSession.On(() =>
    {
        using var shell = Opened("keypaste-panel-named-");
        var shown = shell.Shell.Generators.Shown!;
        var value = shell.Named<SelectableReveal>("GeneratedValue");
        Assert.Equal("Generated password", ControlAutomationPeer.CreatePeerForElement(value).GetName());
        shown.Generator.UseWords = true;
        shell.Settle();
        Assert.Equal("Generated passphrase", ControlAutomationPeer.CreatePeerForElement(value).GetName());
        Assert.Equal("Hide the passphrase", ControlAutomationPeer.CreatePeerForElement(shell.Named<RevealButton>("RevealGenerated")).GetName());
        shown.MakeAnotherCommand.Execute(null);
        Assert.Equal("New passphrase ready", shown.Said);
        shell.Tap(shell.Named<Button>("CopyGenerated"));
        Assert.StartsWith("Generated passphrase copied", shown.Note, StringComparison.Ordinal);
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

    /// <summary>A long value's strength comes after the value, which never waits for it, and is the last value's however fast the slider passed the others.</summary>
    [Theory]
    [InlineData("LengthSlider")]
    [InlineData("WordsSlider")]
    public Task A_long_values_strength_follows_the_slider(string name) => HeadlessSession.On(() =>
    {
        using var shell = OpenedOn(name);
        var shown = shell.Shell.Generators.Shown!;

        foreach (var along in (double[])[0.7, 0.9, 1])
        {
            shell.Front.MouseDown(At(shell, shell.Named<Slider>(name), along), MouseButton.Left);
            shell.Front.MouseUp(At(shell, shell.Named<Slider>(name), along), MouseButton.Left);
        }

        Eventually.Holds(
            () =>
            {
                RenderedShell.Drain();
                return shown.StrengthBits == shown.Value.EstimateBits();
            },
            TimeSpan.FromSeconds(20),
            "the strength never followed");
        Assert.Equal("Strong", shown.Strength);
    });

    private static RenderedShell OpenedOn(string slider)
    {
        var shell = Opened("keypaste-panel-pointer-");
        var generator = shell.Shell.Generators.Shown!.Generator;
        generator.UseWords = slider == "WordsSlider";
        generator.WordCount = 12;
        shell.Settle();

        // A press is found by what was last drawn.
        using var drawn = shell.Front.CaptureRenderedFrame();
        return shell;
    }

    private static int Set(RenderedShell shell, string slider)
    {
        shell.Settle();
        var generator = shell.Shell.Generators.Shown!.Generator;
        return slider == "WordsSlider" ? generator.WordCount : generator.Length;
    }

    // A place along the thumb's travel, from 0 to 1, and how far off the line.
    private static Point At(RenderedShell shell, Slider slider, double along, double off = 0)
    {
        var track = slider.GetVisualDescendants().OfType<Track>().Single();
        var thumb = track.Thumb!.Bounds.Width;
        return track.TranslatePoint(new Point((thumb / 2) + (along * (track.Bounds.Width - thumb)), (track.Bounds.Height / 2) + off), shell.Front)!.Value;
    }

    private static double Centre(RenderedShell shell, Slider slider)
    {
        shell.Settle();
        var thumb = slider.GetVisualDescendants().OfType<Track>().Single().Thumb!;
        return thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, 0), shell.Front)!.Value.X;
    }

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
