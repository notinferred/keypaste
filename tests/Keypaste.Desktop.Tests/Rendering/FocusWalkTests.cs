using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>The keyboard walk must see the line on the containing surface and reject a caret or a departing ring alone.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class FocusWalkTests
{
    [Fact]
    public Task A_refused_password_keeps_its_error_and_shows_where_Tab_landed() => HeadlessSession.On(() =>
    {
        var before = new Button { Content = "Before" };
        var field = new MaskedInput { Classes = { "field" } };
        AutomationProperties.SetName(field, "Password");
        field.SetValue(DataValidationErrors.HasErrorsProperty, true);
        var window = new Window { Width = 360, Height = 180, Content = new StackPanel { Spacing = 12, Children = { before, field } } };
        window.Show();
        try
        {
            Assert.True(before.Focus(NavigationMethod.Pointer));
            WindowInput.Drain();
            var frame = field.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Frame");
            Assert.Equal(frame.FindResource(field.ActualThemeVariant, "KpDangerLine"), frame.BoxShadow);
            Assert.DoesNotContain(StateChecks.Walk(window), line => line.EndsWith("draws no focus", StringComparison.Ordinal));
            var cue = field.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "ErrorFocus");
            Assert.True(before.Focus(NavigationMethod.Pointer));
            Assert.True(field.Editor!.Focus(NavigationMethod.Tab));
            WindowInput.Drain();
            Assert.Equal(frame.FindResource(field.ActualThemeVariant, "KpDangerLine"), frame.BoxShadow);
            Assert.Equal(frame.FindResource(field.ActualThemeVariant, "KpEditLine"), cue.BoxShadow);

            Assert.True(before.Focus(NavigationMethod.Pointer));
            WindowInput.Drain();
            Assert.Equal(default, cue.BoxShadow);
            Assert.True(field.Editor.Focus(NavigationMethod.Pointer));
            WindowInput.Drain();
            Assert.Equal(default, cue.BoxShadow);
            Assert.Equal(frame.FindResource(field.ActualThemeVariant, "KpDangerLine"), frame.BoxShadow);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_masked_fields_line_sits_below_its_editor(bool removeLine) => HeadlessSession.On(() =>
    {
        var before = new Button { Content = "Before" };
        var field = new MaskedInput { Classes = { "field" } };
        AutomationProperties.SetName(field, "Password");
        var window = new Window { Width = 360, Height = 180, Content = new StackPanel { Spacing = 12, Children = { before, field } } };
        window.Show();
        try
        {
            Assert.True(before.Focus(NavigationMethod.Pointer));
            WindowInput.Drain();
            var frame = field.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Frame");
            Assert.True(frame.Bounds.Height > field.Editor!.Bounds.Height + 8);
            CheckLine(window, frame, "PART_Editor", removeLine);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Moving_from_an_item_row_to_its_editor_needs_a_visible_edit_line(bool removeLine) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-focus-line-");
        var pane = shell.OpenPane();
        pane.EditCommand.Press();
        pane.AddNoteCommand.Press();
        RenderedShell.Drain();
        var notes = shell.Named<SecretEditor>("DraftNotes");
        var row = notes.FindAncestorOfType<FieldRow>()!;
        var surface = row.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Surface" && part.TemplatedParent == row);
        Assert.True(row.Focus(NavigationMethod.Tab));
        WindowInput.Drain();
        CheckLine(shell.Window, surface, "DraftNotes", removeLine);
    });

    [Fact]
    public Task An_invalid_connection_string_shows_keyboard_focus_above_its_error() => HeadlessSession.On(() =>
    {
        var inputs = new StateChecks.Inputs(StateChecks.Committed());
        var sample = Assert.Single(inputs.Named("A18-new-item-suggestions--connection-not-read"));
        var drawn = false;
        var missing = ScreenDrawing.DrawSamples([sample], ScreenDrawing.NoExport, 1280, 1, (window, _) =>
        {
            var field = window.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == "NewItemConnectionString" && input.IsEffectivelyVisible);
            var row = field.FindAncestorOfType<FieldRow>()!;
            var surface = row.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Surface" && part.TemplatedParent == row);
            var danger = surface.FindResource(row.ActualThemeVariant, "KpDangerLine");
            Assert.Equal(danger, surface.BoxShadow);
            Assert.DoesNotContain(StateChecks.Walk(window), line => line.EndsWith("draws no focus", StringComparison.Ordinal));

            var cue = row.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "ErrorFocus" && part.TemplatedParent == row);
            var title = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NewItemTitle" && box.IsEffectivelyVisible);
            Assert.True(title.Focus(NavigationMethod.Pointer));
            Assert.True(field.Editor!.Focus(NavigationMethod.Tab));
            WindowInput.Drain();
            Assert.Equal(danger, surface.BoxShadow);
            Assert.Equal(surface.FindResource(row.ActualThemeVariant, "KpEditLine"), cue.BoxShadow);
            Assert.Equal(2, cue.Margin.Bottom);
            var error = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "NewItemConnectionStringNote" && text.IsEffectivelyVisible);
            var reason = error.Text;
            Assert.False(string.IsNullOrEmpty(reason));
            WindowInput.Click(window, field.Editor);
            Assert.True(error.IsEffectivelyVisible);
            Assert.Equal(reason, error.Text);
            Assert.Equal(danger, surface.BoxShadow);
            Assert.Equal(default, cue.BoxShadow);

            Assert.True(title.Focus(NavigationMethod.Pointer));
            WindowInput.Drain();
            Assert.Equal(default, cue.BoxShadow);
            Assert.True(field.Editor.Focus(NavigationMethod.Pointer));
            WindowInput.Drain();
            Assert.Equal(default, cue.BoxShadow);
            Assert.Equal(danger, surface.BoxShadow);
            drawn = true;
        });
        Assert.Empty(missing);
        Assert.True(drawn);
    });

    [Fact]
    public Task An_unavailable_new_value_keeps_the_keyboard_in_the_generator() => HeadlessSession.On(() =>
    {
        var inputs = new StateChecks.Inputs(StateChecks.Committed());
        var sample = Assert.Single(inputs.Named("A16-generator-passphrase-advanced--too-strict"));
        var checkedPopover = false;
        var missing = ScreenDrawing.DrawSamples([sample], ScreenDrawing.NoExport, 1280, 1, (window, _) =>
        {
            var body = window.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "GeneratorBody" && panel.IsEffectivelyVisible);
            var regenerate = body.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RegenerateGenerated");
            Assert.False(regenerate.IsEffectivelyEnabled);
            var preview = body.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.Name == "GeneratedValue");
            Assert.False(preview.IsRevealed);
            Assert.Empty(preview.Rendered);
            var selected = body.GetVisualDescendants().OfType<RadioButton>().Single(button => button.IsChecked == true && button.Classes.Contains("generator-chip"));
            var focused = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
            Assert.True(focused == selected, $"New value is disabled. Expected {selected.Name}, found {focused.Name}.");
            var report = StateChecks.Walk(window);
            Assert.DoesNotContain(report, line => line.EndsWith("draws no focus", StringComparison.Ordinal));
            Assert.True(body.IsKeyboardFocusWithin);
            Assert.True(selected.IsChecked);
            checkedPopover = true;
        });
        Assert.Empty(missing);
        Assert.True(checkedPopover);
    });

    private static void CheckLine(Window window, Border surface, string editorName, bool removeLine)
    {
        if (removeLine)
        {
            surface.BoxShadow = default;
        }

        var report = StateChecks.Walk(window);
        var missing = report.Where(line => line.EndsWith("draws no focus", StringComparison.Ordinal)).ToArray();
        if (removeLine)
        {
            Assert.Contains(editorName, Assert.Single(missing), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(missing);
        }
    }
}
