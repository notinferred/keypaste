using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// Every form makes a value with the same generator, one popover at the field that opened it: Use puts it in the field,
/// Cancel, Escape or a click outside leaves the field as it was, and the keyboard goes back to that field's button.
/// </summary>
[Trait("Level", "UI")]
public sealed class OneGeneratorTests
{
    [Fact]
    public Task A_projects_replace_form_takes_the_generators_value_only_on_Use() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-one-generator-");
        var project = shell.OpenProject();
        project.BeginReplace(project.Variables[0]);
        RenderedShell.Drain();

        shell.Tap(shell.Named<Button>("ReplacementEnvGenerate"));
        AssertOnePopoverAt(shell, "ReplacementEnvGenerate");

        shell.Tap(shell.Named<Button>("CancelGenerator"));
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
    public Task New_item_edit_and_a_field_form_open_the_same_popover_and_change_their_field_only_on_Use() => HeadlessSession.On(() =>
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
        items.Detail!.EditPartCommand.Press(ItemParts.Password);
        RenderedShell.Drain();
        shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        AssertOnePopoverAt(shell, "ReplacementPasswordGenerate");
        Assert.True(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);
        shell.Tap(shell.Named<Button>("CancelGenerator"));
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

        // Return uses the value from a setting's box, and the form around it does not save.
        shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        RenderedShell.Drain();
        var chosen = items.Detail.GeneratorPopover!.Reveal();
        shell.Named<NumericUpDown>("LengthNumber").Focus();
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Null(items.Detail.GeneratorPopover);
        Assert.Equal(chosen, items.Detail.NewPassword.Compose());
        Assert.True(items.Detail.IsEditingPassword);
        items.Detail.NewPassword.Clear();
        RenderedShell.Drain();

        // A choice the generator refuses leaves Use off.
        shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        var panel = items.Detail.GeneratorPopover!;
        panel.Generator.Uppercase = false;
        panel.Generator.Lowercase = false;
        panel.Generator.Digits = false;
        panel.Generator.Symbols = false;
        RenderedShell.Drain();
        Assert.False(shell.Named<Button>("UseGenerated").IsEffectivelyEnabled);
        panel.CancelCommand.Execute(null);
        items.Detail.RestoreCommand.Execute(null);
        RenderedShell.Drain();

        shell.Shell.OpenGeneratorCommand.Execute(null);
        RenderedShell.Drain();
        AssertOnePopoverAt(shell, "NewButton");
        Assert.False(shell.Named<Button>("UseGenerated").IsEffectivelyVisible);
        Assert.True(shell.Named<Button>("CopyGenerated").IsEffectivelyVisible);
        Assert.True(shell.Named<Button>("CloseStandaloneGenerator").IsEffectivelyVisible);
        Assert.False(shell.Named<Button>("CancelGenerator").IsEffectivelyVisible);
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
        var generator = shell.Shell.GeneratorPopover!.Generator;
        generator.Length = GeneratorViewModel.MaximumLength;
        RenderedShell.Drain();
        AssertWhole(shell, Strings.Length);

        generator.UseWords = true;
        generator.WordCount = GeneratorViewModel.MaximumWords;
        RenderedShell.Drain();
        AssertWhole(shell, Strings.Words);
    });

    private static void AssertWhole(RenderedShell shell, string stepper)
    {
        shell.Frame();
        var box = shell.Window.GetVisualDescendants().OfType<NumericUpDown>().Single(control => control.IsEffectivelyVisible && AutomationProperties.GetName(control) == stepper);
        var text = box.GetVisualDescendants().OfType<TextPresenter>().Single();
        var shown = box.GetVisualDescendants().OfType<ScrollContentPresenter>().Single();
        Assert.True(text.TextLayout.Width <= shown.Bounds.Width + 0.5, $"{stepper} draws {text.TextLayout.Width:F1} of text in {shown.Bounds.Width:F1}");
    }

    // One popover, DESIGN's generator-width of 340, its right edge with the control that opened it, under or over it and never on it.
    private static void AssertOnePopoverAt(RenderedShell shell, string anchor)
    {
        RenderedShell.Drain();
        var popover = Assert.Single(shell.Window.GetVisualDescendants().OfType<GeneratorPopover>());
        Assert.True(popover.IsEffectivelyVisible);
        var card = shell.Named<SheetBox>("GeneratorCard");
        Assert.Equal(340, card.Bounds.Width);

        var opener = shell.Named<Button>(anchor);
        var at = new Rect(opener.TranslatePoint(default, shell.Window)!.Value, opener.Bounds.Size);
        var drawn = new Rect(card.TranslatePoint(default, shell.Window)!.Value, card.Bounds.Size);
        Assert.False(drawn.Intersects(at), $"the popover covers {anchor}");
        Assert.True(Math.Abs(drawn.Right - at.Right) < 1 || drawn.Left <= 8.5, $"the popover's right edge {drawn.Right:F0} is not {anchor}'s {at.Right:F0}");
        Assert.InRange(drawn.Bottom, 0, shell.Window.Bounds.Height);
    }
}
