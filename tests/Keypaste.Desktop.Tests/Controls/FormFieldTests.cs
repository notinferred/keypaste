using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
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
        Assert.True(field.IsKeyboardFocusWithin, "the sheet did not start on the key");
        Assert.True(shell.Named<Border>("TotpSetupSheet").IsVisualAncestorOf(field));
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
        Assert.Equal("Enter the current code on github.com to finish", shell.Named<TextBlock>("SetupFinish").Text);
        AssertLine(field, "KpEditLine");
        AutomationSurface.AssertNothingExposes(shell.Window, sample);
        pane.CancelSetTotpCommand.Press();
        shell.Settle();
        Assert.True(pane.NewTotp.IsZeroed);
        Assert.False(shell.Named<Border>("TotpSetupSheet").IsVisible);
    });

    /// <summary>The one-time code's sheet names the item's own site also once it changed, goes round Key, Cancel and Save by Tab, saves by Return and gives the keyboard back to where it was.</summary>
    [Fact]
    public Task The_one_time_code_s_sheet_is_filled_in_and_saved_by_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-setup-keyboard-");
        var pane = shell.OpenPane();
        pane.EditCommand.Press();
        shell.Settle();
        pane.DraftUrl = "https://example.org/login";
        pane.SaveCommand.Press();
        shell.Settle();
        Assert.False(pane.IsEditing);
        var before = shell.Named<Button>("AddItemNote");
        before.Focus(NavigationMethod.Tab);
        shell.Settle();

        pane.BeginSetTotpCommand.Press();
        shell.Settle();
        var key = shell.Named<MaskedInput>("NewTotp");
        WindowInput.Type(shell.Window, "GEZDGNBVGY3TQOJQ");
        shell.Settle();
        Assert.Equal("Enter the current code on example.org to finish", shell.Named<TextBlock>("SetupFinish").Text);

        Control[] stops = [shell.Named<Button>("CancelTotp"), shell.Named<Button>("SaveTotp")];

        foreach (var stop in stops)
        {
            Press(PhysicalKey.Tab);
            Assert.True(stop.IsFocused, $"Tab stopped at {shell.Window.FocusManager!.GetFocusedElement()} instead of {stop.Name}");
        }

        Press(PhysicalKey.Tab);
        Assert.True(key.IsKeyboardFocusWithin, "Tab left the sheet");
        Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(stops[1].IsFocused);
        Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(key.IsKeyboardFocusWithin);

        Press(PhysicalKey.Enter);
        Assert.False(pane.IsSettingTotp, "Return did not save");
        Assert.False(pane.CanAddTotp);
        Assert.True(pane.NewTotp.IsZeroed);
        Assert.True(shell.Named<Button>("AddItemNote").IsFocused, "the keyboard did not go back");

        void Press(PhysicalKey pressed, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            shell.Window.KeyPressQwerty(pressed, modifiers);
            shell.Window.KeyReleaseQwerty(pressed, modifiers);
            shell.Settle();
        }
    });

    /// <summary>
    /// The setup key shows while it is entered and hides as an edit's secrets do, its draft kept; the window coming back shows what its leaving
    /// hid, and the person's next key or click what a menu or the time hid.
    /// </summary>
    [Theory]
    [InlineData("focus")]
    [InlineData("minimize")]
    [InlineData("hide")]
    [InlineData("menu")]
    [InlineData("time")]
    public Task The_setup_key_shows_while_it_is_entered_and_hides_as_an_edit_s_secrets_do(string trigger) => HeadlessSession.On(() =>
    {
        const string key = "GEZDGNBVGY3TQOJQ";
        using var shell = new RenderedShell("keypaste-setup-shown-");
        var pane = shell.OpenPane();
        pane.BeginSetTotpCommand.Press();
        shell.Settle();
        var field = shell.Named<MaskedInput>("NewTotp");
        var editor = field.Editor!;
        WindowInput.Type(shell.Window, key);
        shell.Settle();
        Assert.True(editor.ShowsValue, "the key is hidden while it is entered");
        Assert.False(field.Eye!.IsEffectivelyVisible);
        Assert.False(editor.CanCopy);
        AutomationSurface.AssertNothingExposes(shell.Window, key);

        switch (trigger)
        {
            case "focus":
                WindowInput.Deactivate(shell.Window);
                break;
            case "minimize":
                shell.Window.WindowState = WindowState.Minimized;
                break;
            case "hide":
                shell.Window.Hide();
                break;
            case "menu":
                editor.ContextFlyout!.ShowAt(editor);
                break;
            default:
                shell.Clock.Advance(Mask.HideRevealedAfter);
                break;
        }

        RenderedShell.Drain();
        Assert.True(pane.IsSettingTotp, $"{trigger} closed the sheet");
        Assert.True(pane.IsSetupMasked, $"{trigger} did not hide the key");
        Assert.Equal(new string('•', key.Length), editor.Drawn);
        Assert.Equal(key, pane.NewTotp.Compose());
        AutomationSurface.AssertNothingExposes(shell.Window, key);

        editor.ContextFlyout!.Hide();
        shell.Window.WindowState = WindowState.Normal;
        shell.Window.Show();
        shell.Window.Activate();
        shell.Settle();
        Assert.True(editor.IsFocused, $"{trigger} left the keyboard on {shell.Window.FocusManager!.GetFocusedElement()}");
        var needsAPress = trigger is "menu" or "time";
        Assert.Equal(!needsAPress, editor.ShowsValue);

        if (needsAPress)
        {
            WindowInput.Click(shell.Window, field);
            shell.Settle();
            Assert.True(editor.ShowsValue, "a click in the sheet did not show the key again");
        }

        pane.CancelSetTotpCommand.Press();
        shell.Settle();
        Assert.False(pane.IsSetupMasked);
        Assert.True(pane.NewTotp.IsZeroed);
    });

    /// <summary>A save the vault refuses leaves the sheet open with its key, the keyboard in it.</summary>
    [Fact]
    public Task A_refused_save_keeps_the_setup_and_the_keyboard_in_its_sheet() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-setup-refused-");
        RefuseSaves(shell);
        var pane = shell.OpenPane();
        pane.BeginSetTotpCommand.Press();
        shell.Settle();
        WindowInput.Type(shell.Window, "GEZDGNBVGY3TQOJQ");
        shell.Named<Button>("SaveTotp").Focus(NavigationMethod.Tab);
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.True(pane.IsSettingTotp && pane.NewTotp.HasValue);
        Assert.True(shell.Named<Button>("SaveTotp").IsFocused, $"the keyboard went to {shell.Window.FocusManager!.GetFocusedElement()}");
        shell.Named<MaskedInput>("NewTotp").Editor!.Focus(NavigationMethod.Tab);
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.True(pane.IsSettingTotp);
        Assert.True(shell.Named<MaskedInput>("NewTotp").Editor!.IsFocused, $"the keyboard went to {shell.Window.FocusManager!.GetFocusedElement()}");

        // A refusal that comes before the window has drawn the wait.
        shell.Named<Button>("SaveTotp").Focus(NavigationMethod.Tab);
        pane.ConfirmSetTotpCommand.Execute(null);
        Assert.True(SpinWait.SpinUntil(() => AppVaultSession.WritingVaults.Count == 0, TimeSpan.FromSeconds(30)));
        shell.Settle();
        Assert.True(shell.Named<Button>("SaveTotp").IsFocused, $"the keyboard went to {(shell.Window.FocusManager!.GetFocusedElement() as Control)?.Name}");
    });

    // The first save after an unlock keeps a copy, and a file stands where the copies' folder goes.
    private static void RefuseSaves(RenderedShell shell)
    {
        var backups = VaultBackups.DirectoryFor(shell.Session.VaultPath!);

        if (Directory.Exists(backups))
        {
            Directory.Delete(backups, recursive: true);
        }

        File.WriteAllText(backups, "not a folder");
        Assert.Equal(ReloadOutcome.Reloaded, shell.Session.Reload().Outcome);
        shell.Settle();
    }

    /// <summary>A key pasted once "Hide a revealed value after" has passed shows, as one typed does; one that comes in while the window is behind waits for it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_setup_key_pasted_after_the_time_has_passed_shows(bool inFront) => HeadlessSession.On(() =>
    {
        const string key = "GEZDGNBVGY3TQOJQ";
        using var shell = new RenderedShell("keypaste-setup-pasted-");
        var pane = shell.OpenPane();
        pane.BeginSetTotpCommand.Press();
        shell.Settle();
        var editor = shell.Named<MaskedInput>("NewTotp").Editor!;
        shell.Clock.Advance(Mask.HideRevealedAfter);
        shell.Settle();
        Assert.True(pane.IsSetupMasked);
        shell.Clipboard.ReplaceExternally(key);

        if (inFront)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
            shell.Window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
        }
        else
        {
            WindowInput.Deactivate(shell.Window);
            editor.Paste();
        }

        editor.PasteCompleted.Finish();
        shell.Settle();
        Assert.Equal(key, pane.NewTotp.Compose());
        Assert.Equal(inFront, editor.ShowsValue);
        AutomationSurface.AssertNothingExposes(shell.Window, key);

        shell.Window.Activate();
        shell.Settle();
        Assert.True(editor.ShowsValue, "the pasted key stayed hidden with the window in front");
        shell.Clock.Advance(Mask.HideRevealedAfter);
        shell.Settle();
        Assert.False(editor.ShowsValue, "the pasted key no longer hides in time");
    });

    /// <summary>While the setup saves nothing in its sheet answers, so Cancel or Escape can't close it over a code that is saved anyway.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_setup_sheet_waits_for_its_save(bool refused) => HeadlessSession.On(() =>
    {
        const string key = "GEZDGNBVGY3TQOJQ";
        using var shell = new RenderedShell("keypaste-setup-saving-");

        if (refused)
        {
            RefuseSaves(shell);
        }

        var pane = shell.OpenPane();
        pane.BeginSetTotpCommand.Press();
        shell.Settle();
        var field = shell.Named<MaskedInput>("NewTotp");
        var cancel = shell.Named<Button>("CancelTotp");
        WindowInput.Type(shell.Window, key);
        shell.Settle();
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(5);
        var holding = shell.Session.WritingAsync(() =>
        {
            held.Set();
            release.Wait(timeout, TestContext.Current.CancellationToken);
            return false;
        });
        Assert.True(held.Wait(timeout, TestContext.Current.CancellationToken));

        try
        {
            Press(PhysicalKey.Enter);
            Assert.True(pane.IsSaving);
            Assert.False(release.IsSet);
            Assert.All([field, cancel, shell.Named<Button>("SaveTotp")], (Control part) => Assert.False(part.IsEffectivelyEnabled, $"{part.Name} answers while the save runs"));
            Assert.False(pane.CancelSetTotpCommand.CanExecute(null));
            Assert.False(pane.ConfirmSetTotpCommand.CanExecute(null));
            Press(PhysicalKey.Escape);
            shell.Window.KeyTextInput("A");
            Dispatcher.UIThread.RunJobs();
            Assert.True(pane.IsSettingTotp, "Escape closed the sheet while its save ran");
            Assert.False(shell.Shell.HasDiscardPrompt);
            Assert.Equal(key, pane.NewTotp.Compose());
        }
        finally
        {
            release.Set();
            holding.Finish();
        }

        shell.Settle();
        Assert.Equal(refused, pane.IsSettingTotp);
        Assert.Equal(refused, pane.CanAddTotp);

        if (refused)
        {
            Assert.Equal(key, pane.NewTotp.Compose());
            Assert.True(field.Editor!.IsFocused, $"the keyboard went to {shell.Window.FocusManager!.GetFocusedElement()}");
            var reason = shell.Shell.EntriesInView!.Error;
            Assert.False(string.IsNullOrEmpty(reason), "nothing says why the code was not saved");
            Assert.DoesNotContain(key, reason, StringComparison.Ordinal);
        }

        void Press(PhysicalKey pressed)
        {
            shell.Window.KeyPressQwerty(pressed, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(pressed, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
    });

    /// <summary>The app's commands leave the item behind the sheet as it is, with the keyboard on the key or a button.</summary>
    [Theory]
    [InlineData(PhysicalKey.Delete)]
    [InlineData(PhysicalKey.D)]
    [InlineData(PhysicalKey.N)]
    public Task The_setup_sheet_keeps_the_app_s_commands_off_the_item_behind_it(PhysicalKey command) => HeadlessSession.On(() =>
    {
        const string key = "GEZDGNBVGY3TQOJQ";
        using var shell = new RenderedShell("keypaste-setup-covers-");
        var pane = shell.OpenPane();
        var entries = shell.Shell.EntriesInView!;
        var items = entries.Rows.Count;
        var newMenus = 0;
        shell.Shell.NewMenuRequested += (_, _) => newMenus++;
        pane.BeginSetTotpCommand.Press();
        shell.Settle();
        WindowInput.Type(shell.Window, key);
        shell.Named<Button>("CancelTotp").Focus(NavigationMethod.Tab);
        Press();
        shell.Settle();
        Assert.Same(pane, entries.Detail);
        Assert.Equal(items, entries.Rows.Count);
        Assert.Equal(0, newMenus);
        Assert.True(pane.IsSettingTotp);
        Assert.Equal(key, pane.NewTotp.Compose());

        // Without the sheet the same key does act, so the test would see it.
        pane.CancelSetTotpCommand.Press();
        shell.Settle();
        Press();
        shell.Settle();
        Assert.True(newMenus > 0 || entries.Rows.Count != items || !ReferenceEquals(entries.Detail, pane), "the key does nothing here at all");

        void Press()
        {
            // Move to Trash is ⌘⌫ on a Mac and Delete alone elsewhere.
            if (command != PhysicalKey.Delete)
            {
                shell.PressCommand(command);
            }
            else if (OperatingSystem.IsMacOS())
            {
                shell.PressCommand(PhysicalKey.Backspace);
            }
            else
            {
                shell.Window.KeyPressQwerty(command, RawInputModifiers.None);
                shell.Window.KeyReleaseQwerty(command, RawInputModifiers.None);
            }
        }
    });

    /// <summary>A lock while the key shows drops the draft and wipes it.</summary>
    [Fact]
    public Task A_lock_drops_the_setup_key_being_entered() => HeadlessSession.On(() =>
    {
        const string key = "GEZDGNBVGY3TQOJQ";
        using var shell = new RenderedShell("keypaste-setup-lock-");
        var pane = shell.OpenPane();
        pane.BeginSetTotpCommand.Press();
        shell.Settle();
        WindowInput.Type(shell.Window, key);
        shell.PressLock();
        shell.UntilLocked();
        Assert.False(pane.IsSettingTotp);
        Assert.True(pane.NewTotp.IsZeroed);
        AutomationSurface.AssertNothingExposes(shell.Window, key);
    });

    /// <summary>Return held since the menu that opened the sheet neither saves nor refuses what is entered; a fresh one saves.</summary>
    [Fact]
    public Task Return_held_from_the_menu_that_opens_the_setup_does_not_save() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-setup-held-");
        var pane = shell.OpenPane();
        var opens = new MenuItem { Header = "Add one-time code…" };
        opens.Click += (_, _) => pane.BeginSetTotpCommand.Press();
        var menu = new MenuFlyout { Items = { opens } };
        menu.ShowAt(shell.Named<Button>("EntryMenu"));
        RenderedShell.Drain();
        opens.Focus(NavigationMethod.Directional);
        RenderedShell.Drain();
        Hold(1);
        Menus.WaitOutTheExit(menu);
        shell.Settle();
        Assert.True(shell.Named<MaskedInput>("NewTotp").IsKeyboardFocusWithin, "the menu did not open the sheet on its key");
        Hold(3);
        Assert.False(pane.HasTotpSetupProblem, "the held Return tried to save an empty key");
        pane.NewTotp.Replace("GEZDGNBVGY3TQOJQ");
        Hold(3);
        Assert.True(pane.IsSettingTotp, "the held Return saved");
        Assert.True(pane.CanAddTotp);

        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Hold(1);
        shell.Settle();
        Assert.False(pane.IsSettingTotp, "a fresh Return no longer saves");
        Assert.False(pane.CanAddTotp);

        void Hold(int repeats)
        {
            for (var repeat = 0; repeat < repeats; repeat++)
            {
                shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                RenderedShell.Drain();
            }
        }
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
