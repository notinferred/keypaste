using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

[Trait("Level", "UI")]
public sealed class FormFieldTests
{
    [Theory]
    [InlineData("field-rest", "news@acme.dev", "KpLineUnder")]
    [InlineData("field-placeholder", "", "KpLineUnder")]
    [InlineData("field-editing", "news@acme.dev", "KpEditLine")]
    [InlineData("field-error", "news@acme", "KpDangerLine")]
    public Task The_sheet_draws_a_form_field_in_each_state(string id, string text, string line) => HeadlessSession.On(() =>
    {
        var part = ComponentSheet.Parts.Single(part => part.Id == id);
        Assert.Equal((420, 50), (part.Width, part.Height));
        var field = Assert.IsType<TextBox>(part.Build());
        Assert.Contains("field", field.Classes);
        Assert.Equal(text, field.Text);
        var window = Show(field);
        if (id == "field-editing")
        {
            field.Focus(NavigationMethod.Tab);
        }

        if (id == "field-placeholder")
        {
            Assert.Equal("Username or email", field.PlaceholderText);
            Assert.Equal(((ISolidColorBrush)Brush("KpDim")).Color, Assert.IsAssignableFrom<ISolidColorBrush>(field.PlaceholderForeground).Color);
            Assert.Equal(1, field.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == field.PlaceholderText && text.IsEffectivelyVisible).Opacity);
        }

        var words = field.GetVisualDescendants().OfType<TextPresenter>().Single();
        Assert.Equal(0, words.TranslatePoint(default, field)!.Value.X);

        Assert.Equal(id == "field-error", field.Classes.Contains(":error"));
        AssertLine(field, line);
        window.Close();
    });

    [Theory]
    [InlineData(nameof(TextBox))]
    [InlineData(nameof(AutoCompleteBox))]
    [InlineData(nameof(NumericUpDown))]
    public Task A_placeholder_is_dim_at_rest_under_the_pointer_and_with_the_keyboard(string kind) => HeadlessSession.On(() =>
    {
        const string words = "Example";
        Control field = kind switch
        {
            nameof(TextBox) => new TextBox { PlaceholderText = words },
            nameof(AutoCompleteBox) => new AutoCompleteBox { PlaceholderText = words },
            nameof(NumericUpDown) => new NumericUpDown { PlaceholderText = words },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var window = Show(field);
        AssertDim("at rest");
        WindowInput.Hover(window, field);
        AssertDim("under the pointer");
        WindowInput.Leave(window);
        field.GetVisualDescendants().OfType<TextBox>().Append(field as TextBox).First(box => box is not null)!.Focus(NavigationMethod.Tab);
        AssertDim("with the keyboard");
        window.Close();

        void AssertDim(string state)
        {
            WindowInput.Drain();
            var placeholder = field.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == words && text.IsEffectivelyVisible);
            var colour = Assert.IsAssignableFrom<ISolidColorBrush>(placeholder.Foreground).Color;
            Assert.True(((ISolidColorBrush)Brush("KpDim")).Color == colour, $"{kind}'s placeholder is {colour} {state}");
            Assert.Equal(1, placeholder.Opacity);
        }
    });

    [Theory]
    [InlineData(nameof(TextBox))]
    [InlineData(nameof(MaskedInput))]
    [InlineData(nameof(ComboBox))]
    [InlineData("fw-row")]
    public Task An_edit_or_error_line_draws_a_pixel_above_the_hairlines_place_and_moves_nothing(string kind) => HeadlessSession.On(() =>
    {
        Control field = kind switch
        {
            nameof(TextBox) => new TextBox { Text = "example", Classes = { "field" } },
            nameof(MaskedInput) => new MaskedInput { Classes = { "field" } },
            nameof(ComboBox) => new ComboBox { ItemsSource = new[] { "One" }, SelectedIndex = 0, Classes = { "field" } },
            _ => new Border { Classes = { "fw-row" }, Child = new Grid { Children = { new TextBlock { Text = "example", VerticalAlignment = VerticalAlignment.Center } } } },
        };
        var window = Show(field);
        var next = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Next");
        var words = field.GetVisualDescendants().OfType<Control>().First(part => part is TextPresenter or SecretEditor or TextBlock);
        var rest = (LineFoot(), Place(words), Place(next));
        Assert.Equal(34, rest.Item1);

        if (field.Focusable)
        {
            field.Focus(NavigationMethod.Pointer);
            WindowInput.Drain();
            Assert.Equal((33, rest.Item2, rest.Item3), (LineFoot(), Place(words), Place(next)));
        }

        field.SetValue(DataValidationErrors.HasErrorsProperty, true);
        WindowInput.Drain();
        Assert.Equal((33, rest.Item2, rest.Item3), (LineFoot(), Place(words), Place(next)));

        if (field is MaskedInput secret)
        {
            next.Focus();
            secret.Editor!.Focus(NavigationMethod.Tab);
            WindowInput.Drain();
            Assert.Equal((33, rest.Item2, rest.Item3), (LineFoot(), Place(words), Place(next)));
            var cue = field.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "ErrorFocus");
            Assert.Equal(31, cue.TranslatePoint(new Point(0, cue.Bounds.Height), window)!.Value.Y - 8);
        }

        window.Close();

        Rect Place(Control part) => new(part.TranslatePoint(default, window)!.Value, part.Bounds.Size);

        double LineFoot()
        {
            var line = field as Border ?? field.GetVisualDescendants().OfType<Border>().Single(part => part.Name is "PART_BorderElement" or "Frame" or "Background");
            return line.TranslatePoint(new Point(0, line.Bounds.Height), window)!.Value.Y - 8;
        }
    });

    /// <summary>The eye ends where the field's line does, in the middle of its own target and highlight, which can be pressed to its edge.</summary>
    [Fact]
    public Task A_secret_fields_eye_ends_with_its_line_and_sits_in_the_middle_of_its_highlight() => HeadlessSession.On(() =>
    {
        using var clipboard = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var typed = new SecretField(clipboard);
        var field = new MaskedInput { Classes = { "field" }, Sink = typed };
        var window = Show(field);
        var eye = field.Eye!;
        var target = Place(eye);
        var icon = Place(eye.GetVisualDescendants().OfType<KpIcon>().Single());

        Assert.Equal(Place(field).Right, icon.Right, 0.5);
        Assert.Equal(target.Center.X, icon.Center.X, 0.5);
        Assert.Equal(target.Center.Y, icon.Center.Y, 0.5);
        Assert.Contains(eye, (window.InputHitTest(new Point(target.Right - 1, target.Center.Y)) as Visual)!.GetSelfAndVisualAncestors());
        window.Close();

        Rect Place(Control part) => new(part.TranslatePoint(default, window)!.Value, part.Bounds.Size);
    });

    [Fact]
    public Task A_secret_field_draws_its_placeholder_and_caret_as_a_text_field_does() => HeadlessSession.On(() =>
    {
        foreach (var secret in new[] { new MaskedInput { Classes = { "field" } }, new MaskedInput { Classes = { "bare" } } })
        {
            var text = new TextBox { Classes = { "field" }, Text = "example" };
            var window = new Window { Content = new StackPanel { Children = { text, secret } } };
            window.Show();
            WindowInput.Drain();
            Assert.Equal(Brush("KpDim"), secret.Editor!.PlaceholderBrush);
            var line = text.GetVisualDescendants().OfType<TextPresenter>().Single().TextLayout.TextLines[0];
            Assert.Equal(line.Height, secret.Editor.CaretHeight, 0.5);
            window.Close();
        }
    });

    [Theory]
    [InlineData(nameof(TextBox))]
    [InlineData(nameof(MaskedInput))]
    [InlineData(nameof(ComboBox))]
    public Task Error_wins_over_focus_until_the_field_is_corrected(string kind) => HeadlessSession.On(() =>
    {
        Control field = kind switch
        {
            nameof(TextBox) => new TextBox { Text = "example" },
            nameof(MaskedInput) => new MaskedInput(),
            nameof(ComboBox) => new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0 },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        field.Classes.Add("field");
        var window = Show(field);
        AssertLine(field, "KpLineUnder");
        WindowInput.Hover(window, field);
        AssertLine(field, "KpLineUnder");
        field.Focus(NavigationMethod.Tab);
        AssertLine(field, "KpEditLine");
        field.SetValue(DataValidationErrors.HasErrorsProperty, true);
        AssertLine(field, "KpDangerLine");
        Assert.Contains(":error", field.Classes);
        WindowInput.Leave(window);
        window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Next").Focus();
        AssertLine(field, "KpDangerLine");
        field.Focus(NavigationMethod.Tab);
        field.SetValue(DataValidationErrors.HasErrorsProperty, false);
        AssertLine(field, "KpEditLine");
        Assert.DoesNotContain(":error", field.Classes);
        field.IsEnabled = false;
        AssertLine(field, "KpLineUnder");
        window.Close();
    });

    [Fact]
    public Task A_refused_secret_stays_in_the_editor_and_out_of_automation() => HeadlessSession.On(() =>
    {
        using var clipboard = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var typed = new SecretField(clipboard);
        var field = new MaskedInput
        {
            Classes = { "field" },
            Sink = typed,
        };
        AutomationProperties.SetName(field, "Current password");
        var window = Show(field);
        field.Focus(NavigationMethod.Tab);
        const string sample = "example-form-value";
        WindowInput.Type(window, sample);
        field.MaskedLength = typed.Length;
        field.SetValue(DataValidationErrors.HasErrorsProperty, true);
        AssertLine(field, "KpDangerLine");
        Assert.Equal(sample.Length, typed.Length);
        Assert.Same(field.Editor, window.FocusManager!.GetFocusedElement());
        Assert.True(field.Editor!.AlwaysMasked);
        Assert.Empty(field.GetVisualDescendants().OfType<TextBox>());
        Assert.Null(ControlAutomationPeer.CreatePeerForElement(field.Editor).GetProvider<IValueProvider>());
        Assert.Null(ControlAutomationPeer.CreatePeerForElement(field).GetProvider<IValueProvider>());
        AutomationSurface.AssertNamedByPurpose(field);
        AutomationSurface.AssertNothingExposes(field, sample);
        var target = field.Eye!;
        Assert.Equal(new Size(24, 24), target.Bounds.Size);
        var eye = new Rect(target.Bounds.Size).TransformToAABB(target.TransformToVisual(field)!.Value);
        Assert.Equal(field.Bounds.Width + 5, eye.Right, 0.5);
        Assert.True(eye.Top >= 0 && eye.Bottom <= field.Bounds.Height, $"the eye's target runs from {eye.Top} to {eye.Bottom} in a field {field.Bounds.Height} high");
        window.Close();
    });

    [Fact]
    public Task A_project_adds_a_variable_and_renames_a_stage_in_a_row_like_the_others() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-project-fields-", vault => ProjectVariables.Set(vault, "billing", "prod", "EXAMPLE_KEY", "demo"));
        var project = shell.OpenProject();
        project.Paste.FocusCommand.Execute(null);
        shell.Settle();
        var name = shell.Named<TextBox>("NewVariableName");
        var row = shell.Named<FieldRow>("AddRow");
        var listed = shell.Window.GetVisualDescendants().OfType<FieldRow>().First(found => found.IsEffectivelyVisible && found.Classes.Contains("variable-row"));
        Assert.True(name.IsFocused);
        Assert.Equal(listed.Bounds.Height, row.Bounds.Height);
        Assert.Equal(listed.TranslatePoint(default, shell.Window)!.Value.X, row.TranslatePoint(default, shell.Window)!.Value.X);

        project.BeginRenameStage("prod");
        shell.Settle();
        var stage = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(input => input is { Name: "StageRenameBox", IsEffectivelyVisible: true });
        Assert.True(stage.IsFocused);
        var line = stage.FindAncestorOfType<Border>()!;
        Assert.Contains("name-line", line.Classes);
        Assert.Equal(30, line.Bounds.Height);
        var own = stage.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_BorderElement");
        stage.Text = "dev";
        shell.Settle();
        Assert.True(project.HasStageRenameProblem);
        Assert.Contains(":error", stage.Classes);
        Assert.Equal(Application.Current!.FindResource(stage.ActualThemeVariant, "KpDangerLine"), line.BoxShadow);
        Assert.Equal(default, own.BoxShadow);
        Assert.Equal(30, line.Bounds.Height);
        stage.Text = "preview";
        shell.Settle();
        Assert.False(project.HasStageRenameProblem);
        Assert.DoesNotContain(":error", stage.Classes);
        Assert.Equal(Application.Current!.FindResource(stage.ActualThemeVariant, "KpEditLine"), line.BoxShadow);
        WindowInput.Escape(shell.Window);
        Assert.False(project.IsRenamingStage);
    });

    [Fact]
    public Task Correcting_a_refused_setup_clears_its_message_and_line_without_exposing_the_key() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-setup-feedback-");
        var pane = shell.OpenPane();
        pane.BeginSetTotpCommand.Press();
        shell.Settle();
        var field = shell.Named<MaskedInput>("NewTotp");
        field.Focus(NavigationMethod.Tab);
        const string refused = "otpauth://hotp/example?secret=GEZDGNBVGY3TQOJQ&counter=1";
        WindowInput.Type(shell.Window, refused);
        pane.ConfirmSetTotpCommand.Press();
        shell.Settle();
        Assert.True(pane.HasTotpSetupProblem);
        Assert.Equal(refused.Length, field.MaskedLength);
        AssertLine(field, "KpDangerLine");
        AutomationSurface.AssertNothingExposes(shell.Window, refused);

        WindowInput.Type(shell.Window, "0");
        shell.Settle();
        Assert.False(pane.HasSetupCode);
        Assert.True(pane.HasTotpSetupProblem);
        Assert.True(shell.Named<TextBlock>("TotpSetupProblem").IsEffectivelyVisible);

        pane.NewTotp.Clear();
        const string sample = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        WindowInput.Type(shell.Window, sample);
        shell.Settle();
        Assert.True(pane.HasSetupCode);
        Assert.False(pane.HasTotpSetupProblem);
        Assert.True(shell.Named<BoxedTable>("SetupCodeCheck").IsEffectivelyVisible);
        Assert.False(shell.Named<TextBlock>("TotpSetupProblem").IsEffectivelyVisible);
        AssertLine(field, "KpEditLine");
        AutomationSurface.AssertNothingExposes(shell.Window, sample);
        pane.CancelSetTotpCommand.Press();
        Assert.True(pane.NewTotp.IsZeroed);
    });

    private static Window Show(Control field)
    {
        var window = new Window
        {
            Width = 420,
            Height = 100,
            Content = new StackPanel { Margin = new Thickness(8), Children = { field, new Button { Name = "Next", Content = "Next" } } },
        };
        window.Show();
        DrawnFrame.AssertDrawn(window);
        return window;
    }

    private static void AssertLine(Control field, string line)
    {
        WindowInput.Drain();
        var border = field.GetVisualDescendants().OfType<Border>().Single(b => b.Name is "PART_BorderElement" or "Frame" or "Background");
        Assert.Equal(34, field.Bounds.Height);
        if (field is ComboBox)
        {
            var overlay = field.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "HighlightBackground");
            Assert.Equal(default, overlay.BorderThickness);
        }

        Assert.Equal(default, border.BorderThickness);
        Assert.Equal(default, border.CornerRadius);
        Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(border.Background).Color.A);
        Assert.Equal(Application.Current!.FindResource(field.ActualThemeVariant, line), border.BoxShadow);
    }

    private static IBrush Brush(string key) => (IBrush)Application.Current!.FindResource(Application.Current!.ActualThemeVariant, key)!;
}
