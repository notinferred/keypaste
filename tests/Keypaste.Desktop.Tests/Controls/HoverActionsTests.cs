using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

[Trait("Level", "UI")]
public sealed class HoverActionsTests
{
    [Fact]
    public Task Hover_and_focus_offer_the_password_actions_without_revealing_or_copying_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-hover-secret-");
        shell.Window.Width = 1400;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        shell.Settle();
        var password = shell.Named<CopyableValue>("CopyPasswordValue");
        var secret = shell.Named<RevealedValue>("CurrentPassword");
        var slot = password.CopyButton.FindAncestorOfType<HoverActions>()!;
        var row = password.FindAncestorOfType<FieldRow>()!;
        var label = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label");
        var copy = password.CopyButton;
        var eye = password.RevealToggle;
        var other = shell.Named<CopyableValue>("CopyUrl");

        Assert.Equal(0, slot.Opacity);
        shell.Hover(label);
        Assert.Equal(1, slot.Opacity);
        Assert.False(password.KeyHints);
        Assert.Equal(0, other.CopyButton.FindAncestorOfType<HoverActions>()!.Opacity);
        Assert.Equal(26, copy.Bounds.Height);
        Assert.Equal(26, eye.Bounds.Height);
        Assert.Equal(eye.Bounds.Right + 4, copy.Bounds.Left);
        var glyph = copy.GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.Name == "CopyGlyph");
        Assert.Equal(14, glyph.Size);
        var word = Word(copy, Strings.Copy);
        Assert.Equal(12, word.FontSize);
        Assert.Equal(6, word.TranslatePoint(default, copy)!.Value.X - glyph.TranslatePoint(new Point(glyph.Bounds.Width, 0), copy)!.Value.X);
        Assert.True(Word(copy, Strings.Copy).IsEffectivelyVisible);
        Assert.True(Word(eye, Strings.Reveal).IsEffectivelyVisible);
        WindowInput.Leave(shell.Window);
        Assert.Equal(0, slot.Opacity);

        password.Width = 180;
        shell.Settle();
        Assert.Equal(26, copy.Bounds.Width);
        Assert.Equal(26, eye.Bounds.Width);
        Assert.False(Word(copy, Strings.Copy).IsEffectivelyVisible);
        Assert.False(Word(eye, Strings.Reveal).IsEffectivelyVisible);
        Assert.Equal(Strings.Reveal, ToolTip.GetTip(eye));
        Assert.Equal("Reveal Password", AutomationProperties.GetName(eye));
        Assert.True(eye.Focus(NavigationMethod.Tab));
        shell.Settle();
        Assert.Equal(1, slot.Opacity);
        Assert.Equal(new string('•', RevealedValue.MaskDots), secret.Rendered);
        Assert.False(secret.IsRevealed);
        Assert.Null(shell.Clipboard.Content);
        Assert.All(RenderedShell.Secrets, text => AutomationSurface.AssertNothingExposes(shell.Window, text));

        // Return on a button belongs to the button each time, including immediately after the last press.
        foreach (var showing in new[] { true, false })
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            shell.Settle();
            Assert.Equal(showing, secret.IsRevealed);
            Assert.True(eye.IsFocused);
            Assert.False(entries.Detail!.IsEditing);
            Assert.Equal(26, eye.Bounds.Width);
            Assert.Equal(26, copy.Bounds.Width);
            Assert.Null(shell.Clipboard.Content);
            Assert.All(RenderedShell.Secrets, text => AutomationSurface.AssertNothingExposes(shell.Window, text));
        }

        password.Width = double.NaN;
        shell.Settle();
        Assert.True(Word(copy, Strings.Copy).IsEffectivelyVisible);
        Assert.True(Word(eye, Strings.Reveal).IsEffectivelyVisible);
        Assert.True(eye.IsFocused);
    });

    [Fact]
    public Task A_nested_tag_and_a_disabled_action_keep_their_own_targets_and_focus_scope() => HeadlessSession.On(() =>
    {
        var presses = 0;
        var command = new RelayCommand(() => presses++, () => false);
        var remove = new Button { Classes = { "icon" }, Width = 24, Height = 24, Content = "×" };
        var chipSlot = new HoverActions { Content = remove };
        var tag = new TagChip { Classes = { "item-tag", "action-row" }, Content = chipSlot };
        var copy = new CopyableValue { Command = command, Subject = "Name", Content = new TextBlock { Text = "Demo" } };
        var row = new FieldRow { Label = "Name", Content = copy, Actions = tag };
        var window = new Window { Width = 600, Height = 100, Content = row };
        window.Show();
        try
        {
            WindowInput.Drain();
            var slot = copy.CopyButton.FindAncestorOfType<HoverActions>()!;
            Assert.Equal(0.35, slot.Opacity);
            Assert.Equal(52, slot.Bounds.Width);
            Assert.Equal(24, copy.CopyButton.Bounds.Width);
            Assert.Equal(0, chipSlot.Opacity);
            WindowInput.Hover(window, copy);
            Assert.Equal(1, slot.Opacity);
            Assert.False(copy.CopyButton.IsEffectivelyEnabled);
            Assert.False(copy.CopyButton.Focus(NavigationMethod.Tab));
            Assert.Equal(0, chipSlot.Opacity);
            WindowInput.Leave(window);
            Assert.True(remove.Focus(NavigationMethod.Tab));
            WindowInput.Drain();
            Assert.Equal(1, chipSlot.Opacity);
            Assert.Equal((24d, 24d), (remove.Bounds.Width, remove.Bounds.Height));
            Assert.Equal((38d, 24d), (tag.Bounds.Width, tag.Bounds.Height));
            Assert.Equal(remove.Bounds.Size, chipSlot.Bounds.Size);
            DrawnFrame.AssertDrawn(window);
            foreach (var edge in new[] { new Point(12, 1), new Point(1, 12), new Point(12, 23), new Point(23, 12) })
            {
                window.MouseMove(remove.TranslatePoint(edge, window)!.Value);
                WindowInput.Drain();
                Assert.True(remove.IsPointerOver, $"the chip misses {edge} at {remove.Bounds} inside {chipSlot.Bounds}");
            }

            Assert.Equal(0, presses);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task A_value_keeps_the_action_it_names_when_room_or_the_action_changes() => HeadlessSession.On(() =>
    {
        var opened = 0;
        var copied = 0;
        var value = new CopyableValue
        {
            Words = true,
            Subject = "Email",
            Content = new SelectableValueText { Text = "billing@acme.dev" },
            Command = new RelayCommand(() => copied++),
            CommandClick = new RelayCommand(() => opened++),
        };
        var window = new Window { Content = value, Width = 500, Height = 100 };
        window.Show();
        try
        {
            WindowInput.Drain();
            var button = value.OpenButton;
            Assert.True(Word(button, Strings.Open).IsEffectivelyVisible);
            value.ClickVerb = Strings.Write;
            value.ClickIcon = "mail";
            WindowInput.Hover(window, value);
            Assert.True(Word(button, Strings.Write).IsEffectivelyVisible);
            Assert.Equal("mail", button.GetVisualDescendants().OfType<KpIcon>().Single().Icon);
            value.Width = 160;
            WindowInput.Drain();
            Assert.False(Word(button, Strings.Write).IsEffectivelyVisible);
            Assert.Equal("Write Email", ToolTip.GetTip(button));
            Assert.Equal("Write Email", AutomationProperties.GetName(button));
            Assert.Equal((0, 0), (opened, copied));
            WindowInput.Tap(window, button);
            Assert.Equal((1, 0), (opened, copied));
            value.Width = double.NaN;
            WindowInput.Drain();
            Assert.True(Word(button, Strings.Write).IsEffectivelyVisible);
            WindowInput.Tap(window, value.CopyButton);
            Assert.Equal((1, 1), (opened, copied));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Certificate_and_reference_keep_named_actions_when_the_words_give_way() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-hover-fields-", Seed);
        shell.Window.Width = 1440;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "TLS");
        shell.Settle();

        foreach (var (name, verb) in new[] { ("SaveCertificateCopy", Strings.SaveACopy), ("GoToSource", Strings.GoToField) })
        {
            var button = Assert.Single(shell.Window.GetVisualDescendants().OfType<Button>(), b => b.Name == name && b.IsEffectivelyVisible);
            var row = button.FindAncestorOfType<FieldRow>()!;
            var field = button.FindAncestorOfType<FieldCell>()!;
            var slot = button.FindAncestorOfType<HoverActions>()!;
            Assert.Equal(0, slot.Opacity);
            Assert.True(row.Focus(NavigationMethod.Tab));
            shell.Settle();
            Assert.Equal(1, slot.Opacity);
            Assert.True(Word(button, verb).IsEffectivelyVisible);
            Assert.True(Word(slot, ShortcutText.EditHint).IsEffectivelyVisible);
            Assert.Equal(26, button.Bounds.Height);
            field.Width = 144;
            shell.Settle();
            Assert.False(Word(button, verb).IsEffectivelyVisible);
            Assert.Equal(26, button.Bounds.Width);
            Assert.Equal(verb, ToolTip.GetTip(button));
            Assert.Contains(verb, AutomationProperties.GetName(button), StringComparison.OrdinalIgnoreCase);
            field.Width = double.NaN;
            shell.Settle();
            Assert.True(Word(button, verb).IsEffectivelyVisible);
            Assert.Equal("TLS", entries.Selected!.Title);
            Assert.Null(shell.Clipboard.Content);
        }

        static void Seed(Vault vault)
        {
            var source = new EntryName(string.Empty, "Source");
            vault.AddEntry(new VaultEntry { Title = "Source" });
            Assert.True(vault.SetFields(source, [new FieldWrite("TOKEN", "hidden", Type: FieldType.Secret)]));
            vault.AddEntry(new VaultEntry { Title = "TLS" });
            var certificate = FieldScreensExport.DemoCertificate("api.acme.dev", AppClock.Start.AddDays(20), "api.acme.dev");
            Assert.True(vault.SetFields(new EntryName(string.Empty, "TLS"),
            [
                new FieldWrite("Chain", certificate, Type: FieldType.Certificate),
                new FieldWrite("Linked", FieldReferences.To(source with { Uuid = vault.EntryUuid(source) }, "TOKEN"), Type: FieldType.Reference),
            ]));
        }
    });

    [Fact]
    public Task Copy_returns_as_soon_as_the_longer_confirmation_expires_without_a_resize() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-hover-copied-");
        var clock = new ManualClock();
        shell.Window.SetValue(CopyableValue.ClockProperty, clock);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        shell.Settle();
        var value = shell.Named<CopyableValue>("CopyUsername");
        var username = shell.Named<SelectableValueText>("UsernameText");
        var copy = value.CopyButton;
        var fullWidth = copy.Bounds.Width;
        Assert.True(copy.Focus(NavigationMethod.Tab));
        value.Width = Math.Ceiling(username.TextLayout.Width) + 26 + (4 + 26) + fullWidth + 2;
        shell.Settle();
        Assert.True(Word(copy, Strings.Copy).IsEffectivelyVisible);
        var width = value.Bounds.Width;
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Eventually.Holds(() => { RenderedShell.Drain(); return value.ShowsCheck; }, TimeSpan.FromSeconds(5), "the copy was not confirmed");
        shell.Settle();
        Assert.False(Word(copy, Strings.Copied).IsEffectivelyVisible);
        Assert.Equal(26, copy.Bounds.Width);
        Assert.True(copy.IsFocused);
        clock.Advance(CopyableValue.CheckShownFor);
        shell.Settle();
        Assert.False(value.ShowsCheck);
        Assert.True(Word(copy, Strings.Copy).IsEffectivelyVisible);
        Assert.Equal(width, value.Bounds.Width);
        Assert.Equal(fullWidth, copy.Bounds.Width);
        Assert.True(copy.IsFocused);
        Assert.Equal(1, shell.Clipboard.SetCount);
        Assert.Equal("me", shell.Clipboard.Content);
    });

    [Fact]
    public Task The_add_row_keeps_its_type_whole_beside_the_value_in_the_smallest_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-hover-picker-", vault => ProjectVariables.Set(vault, "billing", "prod", "EXAMPLE_KEY", "demo"));
        shell.Window.Width = WindowChrome.MinimumWidth;
        shell.Window.Height = WindowChrome.MinimumHeight;
        var project = shell.OpenProject();
        project.Paste.FocusCommand.Press();
        project.Paste.NewName = "API_TOKEN";
        shell.Settle();
        var row = shell.Named<FieldRow>("AddRow");
        var value = shell.Named<SecretEditor>("NewVariableValue");
        var chip = shell.Named<ContentControl>("NewVariableType").GetVisualDescendants().OfType<Button>().Single();
        Rect At(Visual visual) => new(visual.TranslatePoint(default, row)!.Value, visual.Bounds.Size);
        Assert.True(At(chip).Right <= row.Bounds.Width + 0.5, $"the type {At(chip)} passes the row's end {row.Bounds.Width}");
        Assert.True(At(value).Right <= At(chip).Left + 0.5, $"the value {At(value)} runs under the type {At(chip)}");
        Assert.True(value.Bounds.Width >= 100, $"the value has {value.Bounds.Width} left");
        Assert.All(chip.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible), text => Assert.False(text.TextLayout.TextLines.Any(line => line.HasCollapsed), $"{text.Text} is cut"));
        Assert.Equal("Type of API_TOKEN: guessed Secret", AutomationProperties.GetName(chip));
        Assert.True(chip.Focus(NavigationMethod.Tab));
    });

    private static TextBlock Word(Control part, string text) =>
        part.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == text);
}
