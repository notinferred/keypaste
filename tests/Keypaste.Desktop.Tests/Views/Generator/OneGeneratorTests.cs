using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Generator;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Generator;

/// <summary>
/// Every form makes a value with the same generator, one popover at the field that opened it: Use puts it in the field,
/// Cancel, Escape or a click outside leaves the field as it was, and the keyboard goes back to that field's button.
/// </summary>
[Trait("Level", "UI")]
public sealed class OneGeneratorTests
{
    [Fact]
    public Task A_projects_replace_form_takes_the_generators_value_only_on_Apply() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-");
        var project = shell.OpenProject();
        project.BeginReplace(project.Variables[0]);
        RenderedShell.Drain();

        shell.Tap(shell.Named<Button>("ReplacementEnvGenerate"));
        AssertOnePopoverAt(shell, "ReplacementEnvGenerate");

        // A click outside the popover cancels it.
        shell.TapOutside();
        Assert.Null(project.ReplacementGenerator);
        Assert.False(project.ReplacementValue.HasValue);

        shell.Tap(shell.Named<Button>("ReplacementEnvGenerate"));
        var chosen = project.ReplacementGenerator!.Reveal();
        shell.Tap(shell.Named<Button>("UseGenerated"));

        Assert.Null(project.ReplacementGenerator);
        Assert.Equal(chosen, project.ReplacementValue.Compose());
        Assert.True(project.IsReplacing);
    });

    [Fact]
    public Task New_item_edit_and_a_field_form_open_the_same_popover_and_change_their_field_only_on_Apply() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-sheet-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        var typed = items.NewItem!.Password.Compose();
        shell.Tap(shell.Named<Button>("NewEntryGenerate"));
        AssertOnePopoverAt(shell, "NewEntryGenerate");
        items.NewItem.GeneratorPopover!.Generator.Length = 33;
        Assert.Equal(typed, items.NewItem.Password.Compose());
        shell.Tap(shell.Named<Button>("UseGenerated"));
        Assert.Equal(33, items.NewItem.Password.MaskedLength);
        Assert.Null(items.NewItem.GeneratorPopover);
        items.CancelAddCommand.Execute(null);
        RenderedShell.Drain();

        items.Selected = items.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        items.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        AssertOnePopoverAt(shell, "ReplacementPasswordGenerate");
        Assert.True(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);
        // A click outside the popover cancels it.
        shell.TapOutside();
        Assert.Equal(RenderedShell.Current, items.Detail.NewPassword.Compose());
        Assert.Equal("ReplacementPasswordGenerate", (shell.Window.FocusManager?.GetFocusedElement() as Control)?.Name);

        // Escape cancels wherever focus sits in it, and the keyboard goes back to the field's button.
        shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        RenderedShell.Drain();
        shell.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Null(items.Detail.GeneratorPopover);
        Assert.Equal(RenderedShell.Current, items.Detail.NewPassword.Compose());
        Assert.Equal("ReplacementPasswordGenerate", (shell.Window.FocusManager?.GetFocusedElement() as Control)?.Name);

        // Return applies the value from a setting's box, and the form around it does not save.
        shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        RenderedShell.Drain();
        var chosen = items.Detail.GeneratorPopover!.Reveal();
        items.Detail.GeneratorPopover!.OpenSettingsCommand.Execute(null);
        RenderedShell.Drain();
        shell.Named<Slider>("LengthSlider").Focus();
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Null(items.Detail.GeneratorPopover);
        Assert.Equal(chosen, items.Detail.NewPassword.Compose());
        Assert.True(items.Detail.IsEditing);
        items.Detail.NewPassword.Clear();
        RenderedShell.Drain();

        // A choice the generator refuses leaves Apply off.
        shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        var panel = items.Detail.GeneratorPopover!;
        panel.Generator.Uppercase = false;
        panel.Generator.Lowercase = false;
        panel.Generator.Digits = false;
        panel.Generator.Symbols = false;
        RenderedShell.Drain();
        Assert.False(shell.Named<Button>("UseGenerated").IsEffectivelyEnabled);
        panel.CancelCommand.Execute(null);
        items.Detail.CancelCommand.Execute(null);
        RenderedShell.Drain();

        shell.Shell.OpenGeneratorCommand.Execute(null);
        RenderedShell.Drain();
        AssertOnePopoverAt(shell, "NewButton");
        Assert.False(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);
        // On its own, with no field to use it in, Copy is the one action and the filled button.
        Assert.True(shell.Named<Button>("CopyGenerated").IsEffectivelyVisible);
        Assert.Contains("primary", shell.Named<Button>("CopyGenerated").Classes);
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
        detail.GeneratorPopover!.OpenSettingsCommand.Execute(null);
        RenderedShell.Drain();
        var box = shell.Named<NumericUpDown>("LengthNumber").GetVisualDescendants().OfType<TextBox>().Single();
        Assert.True(box.Focus(NavigationMethod.Tab));
        box.SelectAll();

        foreach (var digit in typed)
        {
            shell.Window.KeyTextInput(digit.ToString());
            RenderedShell.Drain();
        }

        WindowInput.Enter(shell.Window);
        RenderedShell.Drain();
        Assert.Null(detail.GeneratorPopover);
        Assert.Equal(length, detail.NewPassword.Length);
    });

    [Fact]
    public Task A_typed_length_uses_the_field_line_and_passes_the_sliders_end() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-inputs-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Shell.GeneratorPopover!.OpenSettingsCommand.Execute(null);
        RenderedShell.Drain();

        var number = shell.Named<NumericUpDown>("LengthNumber");
        Assert.Equal(26, number.Bounds.Height);
        var typed = number.GetVisualDescendants().OfType<TextBox>().Single();
        var line = typed.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_BorderElement");
        Assert.True(typed.Focus(NavigationMethod.Tab));
        RenderedShell.Drain();
        Assert.Equal(Application.Current!.FindResource(line.ActualThemeVariant, "KpEditLine"), line.BoxShadow);

        number.Value = 100;
        RenderedShell.Drain();
        Assert.Equal(100, shell.Shell.GeneratorPopover!.Generator.Length);
        Assert.Equal(64, shell.Named<Slider>("LengthSlider").Value);
        Assert.True(shell.Named<Slider>("LengthSlider").Focus(NavigationMethod.Tab));
        RenderedShell.Drain();
        Assert.Equal(Application.Current!.FindResource(line.ActualThemeVariant, "KpLineUnder"), line.BoxShadow);
    });

    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task The_length_and_word_count_show_their_largest_number_whole(int zoom) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);
        using var shell = new RenderedShell("keypaste-one-generator-digits-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        RenderedShell.Drain();
        shell.Shell.GeneratorPopover!.OpenMoreCommand.Execute(null);
        var generator = shell.Shell.GeneratorPopover!.Generator;
        generator.Length = GeneratorViewModel.MaximumLength;
        RenderedShell.Drain();
        AssertWhole(shell, "LengthNumber");

        generator.UseWords = true;
        generator.WordCount = GeneratorViewModel.MaximumWords;
        RenderedShell.Drain();
        AssertWhole(shell, "WordsNumber");
    });

    [Theory]
    [InlineData(1280, 800, 100, FlowDirection.LeftToRight)]
    [InlineData(860, 720, 200, FlowDirection.LeftToRight)]
    [InlineData(720, 620, 200, FlowDirection.RightToLeft)]
    public Task The_generator_keeps_long_values_and_the_last_control_in_reach(int width, int height, int zoom, FlowDirection direction) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);
        try
        {
            using var shell = new RenderedShell("keypaste-generator-fit-");
            // A smaller screen caps the zoomed window even when the shell still has its 720 px minimum.
            shell.Window.MinWidth = width;
            shell.Window.MinHeight = height;
            shell.Window.Width = width;
            shell.Window.Height = height;
            shell.Window.FlowDirection = direction;
            shell.Shell.OpenGeneratorCommand.Execute(null);
            var generator = shell.Shell.GeneratorPopover!.Generator;
            generator.Length = GeneratorViewModel.MaximumLength;
            shell.Shell.GeneratorPopover!.OpenMoreCommand.Execute(null);
            shell.Settle();

            var layer = shell.Named<Canvas>("PopoverLayer");
            var card = shell.Named<SheetBox>("GeneratorCard");
            var preview = shell.Named<RevealedValue>("GeneratedValue");
            var box = shell.Named<ScrollViewer>("GeneratedValueBox");
            var available = new Rect(shell.Window.ClientSize).TransformToAABB(shell.Window.TransformToVisual(layer)!.Value);
            Assert.Equal(width * 100d / zoom, available.Width, 1.0);
            Assert.Equal(Math.Min(340, available.Width - 16), card.Bounds.Width, 1.0);
            Assert.InRange(card.Bounds.Left, available.Left + 7, available.Right - card.Bounds.Width - 7);
            Assert.InRange(card.Bounds.Top, available.Top + 7, available.Bottom - card.Bounds.Height - 7);
            Assert.Equal(15, preview.RenderedFontSize);
            Assert.Equal(FlowDirection.LeftToRight, preview.FlowDirection);
            Assert.Equal(GeneratorViewModel.MaximumLength, preview.Rendered.Length);
            AssertScrollable();

            var settings = shell.Named<ScrollViewer>("GeneratorScroll");
            var last = shell.Named<CheckBox>("AvoidLookalikes");
            Assert.True(last.Focus(NavigationMethod.Tab));
            shell.Settle();
            var origin = last.TranslatePoint(default, settings)!.Value;
            Assert.InRange(origin.Y, -1, settings.Bounds.Height - last.Bounds.Height + 1);
            Assert.InRange(origin.X, -1, settings.Bounds.Width - last.Bounds.Width + 1);

            var copy = shell.Named<Button>("CopyGenerated");
            Assert.True(copy.Focus(NavigationMethod.Tab));
            shell.Settle();
            var bottom = copy.TranslatePoint(new Point(0, copy.Bounds.Height), card)!.Value.Y;
            Assert.InRange(bottom, copy.Bounds.Height, card.Bounds.Height);

            generator.UseWords = true;
            generator.WordCount = GeneratorViewModel.MaximumWords;
            shell.Settle();
            AssertScrollable();

            void AssertScrollable()
            {
                Assert.True(preview.IsRevealed);
                Assert.InRange(box.Viewport.Height, 59, 60);
                Assert.True(box.Extent.Height > box.Viewport.Height);
                Assert.Equal(0, box.Offset.Y);
                Assert.InRange(box.Extent.Width, 1, box.Viewport.Width + 1);
                box.ScrollToEnd();
                shell.Settle();
                Assert.Equal(box.Extent.Height, box.Viewport.Height + box.Offset.Y, 1.0);
            }
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });

    /// <remarks>
    /// The value keeps one box however long it is, so dragging Length or Words never moves the slider under the pointer, and the
    /// card keeps its size: with its settings open both modes show three lines, and a longer value scrolls inside the box.
    /// </remarks>
    [Fact]
    public Task The_sliders_stay_put_however_long_the_value_grows() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-long-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        RenderedShell.Drain();
        var generator = shell.Shell.GeneratorPopover!.Generator;

        shell.Shell.GeneratorPopover!.OpenMoreCommand.Execute(null);
        var shortest = Placed(shell, generator, () => generator.Length = 8, "LengthSlider");
        var longest = Placed(shell, generator, () => generator.Length = 128, "LengthSlider");
        Assert.Equal(shortest, longest);

        generator.UseWords = true;
        var fewest = Placed(shell, generator, () => generator.WordCount = GeneratorViewModel.MinimumWords, "WordsSlider");
        var most = Placed(shell, generator, () => generator.WordCount = GeneratorViewModel.MaximumWords, "WordsSlider");
        Assert.Equal(fewest, most);
    });

    /// <summary>The value's scroll bar is the app's own, hidden or kept as the system says, and its room is always kept, so no line moves when it appears.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_values_scroll_bar_is_the_apps_and_never_moves_its_lines(bool barsHide) => HeadlessSession.On(() =>
    {
        var app = (App)Application.Current!;
        app.ScrollBarsAutoHide = barsHide;
        try
        {
            using var shell = new RenderedShell("keypaste-one-generator-bar-");
            shell.Shell.OpenGeneratorCommand.Execute(null);
            shell.Shell.GeneratorPopover!.OpenSettingsCommand.Execute(null);
            shell.Settle();
            var box = shell.Named<ScrollViewer>("GeneratedValueBox");
            var value = shell.Named<RevealedValue>("GeneratedValue");
            var bar = box.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.Orientation == Orientation.Vertical);
            Assert.False(bar.IsVisible);
            var room = value.Bounds.Width;

            shell.Shell.GeneratorPopover!.Generator.Length = GeneratorViewModel.MaximumLength;
            shell.Settle();
            Assert.True(bar.IsVisible);
            Assert.Equal(barsHide, bar.AllowAutoHide);
            Assert.Equal(!barsHide, bar.IsExpanded);
            Assert.Equal(room, value.Bounds.Width);

            var slider = shell.Named<Slider>("LengthSlider").TranslatePoint(default, shell.Window)!.Value;
            shell.Hover(bar);
            shell.Settle();
            Assert.Equal(room, value.Bounds.Width);
            Assert.Equal(slider, shell.Named<Slider>("LengthSlider").TranslatePoint(default, shell.Window)!.Value);
            Assert.True(value.TranslatePoint(new Point(room, 0), box)!.Value.X <= bar.TranslatePoint(default, box)!.Value.X, "the bar covers the value");
        }
        finally
        {
            app.ScrollBarsAutoHide = true;
        }
    });

    [Fact]
    public Task The_links_start_where_the_settings_do() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-links-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        var first = Left(shell.Named<Button>("OpenGeneratorSettings"));
        var history = Left(shell.Named<Button>("OpenHistoryFromGenerator"));
        shell.Shell.GeneratorPopover!.OpenSettingsCommand.Execute(null);
        shell.Settle();
        var length = Left(shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Text == Resources.Strings.Length));
        Assert.Equal((length, length, length), (first, history, Left(shell.Named<Button>("OpenMoreSettings"))));

        double Left(Control control) => control.TranslatePoint(default, shell.Window)!.Value.X;
    });

    // The slider's top and the card's height once the value is set and drawn, with the value shown in the clear.
    private static (double SliderTop, double CardHeight) Placed(RenderedShell shell, GeneratorViewModel generator, Action set, string slider)
    {
        set();
        RenderedShell.Drain();
        shell.Frame();
        Assert.True(shell.Named<RevealedValue>("GeneratedValue").IsRevealed, "the value is not shown");
        Assert.Null(generator.Error);
        var placed = shell.Named<Slider>(slider);
        var top = placed.TranslatePoint(default, shell.Window)!.Value.Y;
        return (top, shell.Named<SheetBox>("GeneratorCard").Bounds.Height);
    }

    // The slider's number at the row's end, its largest drawn whole.
    private static void AssertWhole(RenderedShell shell, string number)
    {
        shell.Frame();
        var text = shell.Window.GetVisualDescendants().OfType<TextPresenter>().Single(control => control.IsEffectivelyVisible && control.FindAncestorOfType<NumericUpDown>()?.Name == number);
        Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.5, $"{number} draws {text.TextLayout.Width:F1} of text in {text.Bounds.Width:F1}");
    }

    // One popover, 340 wide when there is room, its right edge with the control that opened it, under or over it and never on it.
    private static void AssertOnePopoverAt(RenderedShell shell, string anchor)
    {
        RenderedShell.Drain();
        var popover = Assert.Single(shell.Window.GetVisualDescendants().OfType<GeneratorPopover>());
        Assert.True(popover.IsEffectivelyVisible);
        var card = shell.Named<SheetBox>("GeneratorCard");
        Assert.Equal(340, card.Bounds.Width);

        var opener = shell.Named<Button>(anchor);
        var at = new Rect(opener.TranslatePoint(default, shell.Window)!.Value, opener.Bounds.Size);
        // A field's generator hangs from its row, its right edge with the row's (A16); any other from the control that opened it.
        Visual hung = opener.FindAncestorOfType<FieldRow>() ?? (Visual)opener;
        var edge = new Rect(hung.TranslatePoint(default, shell.Window)!.Value, hung.Bounds.Size);
        var drawn = new Rect(card.TranslatePoint(default, shell.Window)!.Value, card.Bounds.Size);
        Assert.False(drawn.Intersects(at), $"the popover covers {anchor}");
        Assert.True(Math.Abs(drawn.Right - edge.Right) < 1 || drawn.Left <= 8.5, $"the popover's right edge {drawn.Right:F0} is not {anchor}'s {edge.Right:F0}");
        Assert.InRange(drawn.Bottom, 0, shell.Window.Bounds.Height);
    }
}
