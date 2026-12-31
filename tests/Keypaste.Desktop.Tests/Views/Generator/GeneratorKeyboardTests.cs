using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Generator;

/// <summary>
/// The generator from the keyboard (209, A16, A17): Tab walks the window in reading order and stays in it, every stop named by what it
/// is, never by a value; the history takes Tab through each kept value's eye, Copy and Delete, then Clear history and Close.
/// </summary>
[Trait("Level", "UI")]
public sealed class GeneratorKeyboardTests
{
    [Fact]
    public Task The_window_takes_Tab_in_reading_order_and_keeps_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-keys-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        shell.Named<Button>("NewEntryGenerate").Focus(NavigationMethod.Tab);
        shell.Front.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Front.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        // Opened from the keyboard, it takes the keyboard on Apply, with the ring, so Return again uses the password.
        Assert.Equal("UseGenerated", Focused(shell).Name);
        var card = shell.Named<SheetBox>("GeneratorCard");
        AssertWalk("GeneratedValue", "RevealGenerated", "RegenerateGenerated", "CopyGenerated", "PasswordKind", "PassphraseKind", "LengthSlider", "LengthNumber", "UseUppercase", "UseLowercase", "UseDigits", "UseSymbols", "AvoidLookalikes", "CloseGenerator", "UseGenerated");

        void AssertWalk(params string[] names)
        {
            var walked = Walk(shell, names.Length);
            Assert.All(walked, stop => Assert.True(card.IsVisualAncestorOf(stop) || stop == card, $"{stop.Name} is outside the popover"));
            Assert.All(walked, stop => Assert.False(string.IsNullOrEmpty(Spoken(stop)), $"{stop.Name} has no name"));
            Assert.Equal(names, walked.Select(NameOf));
        }
    });

    /// <summary>A held Return repeats, and the popover opens with the keyboard on Apply, so a repeat must not use a value nobody has seen.</summary>
    [Fact]
    public Task Return_still_held_from_opening_does_not_apply() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-held-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        var form = items.NewItem!;
        shell.Named<Button>("NewEntryGenerate").Focus(NavigationMethod.Tab);
        Down(3);
        Assert.Equal("UseGenerated", Focused(shell).Name);
        Assert.NotNull(form.Generators.Shown);
        Assert.False(form.Password.HasValue);
        Up();

        // Pressed anew, it applies.
        Down(1);
        Up();
        Assert.Null(form.Generators.Shown);
        Assert.True(form.Password.HasValue);

        void Down(int times)
        {
            for (var i = 0; i < times; i++)
            {
                shell.Front.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                RenderedShell.Drain();
            }
        }

        void Up()
        {
            shell.Front.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RenderedShell.Drain();
        }
    });

    /// <summary>Closing gives the keyboard back to Generate, where a repeat of the key that closed the popover must not open it again.</summary>
    [Theory]
    [InlineData("UseGenerated")]
    [InlineData("CloseGenerator")]
    [InlineData("LengthSlider")]
    public Task Return_still_held_from_closing_does_not_open_it_again(string pressed) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-held-closing-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        var form = items.NewItem!;
        shell.Named<Button>("NewEntryGenerate").Focus(NavigationMethod.Tab);
        Press();
        Release();
        RenderedShell.Drain();
        Assert.True(shell.Named<Control>(pressed).Focus(NavigationMethod.Tab));

        for (var i = 0; i < 3; i++)
        {
            Press();
            Assert.Null(form.Generators.Shown);
            Assert.Equal("NewEntryGenerate", Focused(shell).Name);
        }

        Release();
        Press();
        Assert.NotNull(form.Generators.Shown);
        Release();

        void Press()
        {
            shell.Front.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        void Release()
        {
            shell.Front.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RenderedShell.Drain();
        }
    });

    [Fact]
    public Task Settings_that_make_no_password_keep_the_keyboard_in_the_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-refused-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        RenderedShell.Drain();
        var popover = shell.Shell.Generators.Shown!;

        foreach (var kind in (string[])["UseUppercase", "UseLowercase", "UseDigits", "UseSymbols"])
        {
            shell.Named<ToggleButton>(kind).Focus(NavigationMethod.Tab);
            shell.Front.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            shell.Front.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        Assert.Equal("A generated password needs at least one kind of character.", popover.Generator.Error);
        Assert.False(popover.HasValue);
        Assert.False(shell.Named<Button>("CopyGenerated").IsEffectivelyEnabled);
        Assert.Equal("UseSymbols", Focused(shell).Name);
        var card = shell.Named<SheetBox>("GeneratorCard");
        Assert.All(Walk(shell, 8), stop => Assert.True(card.IsVisualAncestorOf(stop), $"{stop.Name} is outside the popover"));
    });

    [Fact]
    public Task On_its_own_the_generator_leads_to_its_history() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-to-history-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        RenderedShell.Drain();
        shell.Tap(shell.Named<Button>("OpenHistoryFromGenerator"));
        RenderedShell.Drain();

        Assert.Null(shell.Shell.Generators.Shown);
        Assert.NotNull(shell.Shell.GeneratorHistory);
    });

    [Theory]
    [InlineData(RawInputModifiers.None)]
    [InlineData(RawInputModifiers.Shift)]
    public Task Tabbing_to_the_only_stop_in_an_empty_history_shows_its_ring(RawInputModifiers modifiers) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-history-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.OpenGeneratorHistoryCommand.Execute(null);
        RenderedShell.Drain();
        var close = shell.Named<Button>("CloseGeneratorHistory");
        Assert.Same(close, Focused(shell));
        Assert.Equal("Close", Spoken(close));
        var layer = AdornerLayer.GetAdornerLayer(close)!;
        Assert.Empty(layer.Children);
        var before = close.Bounds;
        shell.Front.KeyPressQwerty(PhysicalKey.Tab, modifiers);
        shell.Front.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
        RenderedShell.Drain();
        Assert.Same(close, Focused(shell));
        Assert.Equal(before, close.Bounds);
        Assert.Single(layer.Children);
        Assert.Same(close, Assert.Single(Walk(shell, 1)));
        Assert.Single(layer.Children);
        shell.Front.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Front.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Null(shell.Shell.GeneratorHistory);
    });

    [Fact]
    public Task Clear_history_takes_the_keyboard_on_Cancel_and_returns_it_to_a_visible_button() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-clear-history-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        using var value = new Keypaste.Core.SecretBuffer();
        value.Append("made-up-value");
        shell.Session.Unlocked!.KeepGenerated(value, null);
        shell.Shell.OpenGeneratorHistoryCommand.Execute(null);
        RenderedShell.Drain();
        var history = shell.Shell.GeneratorHistory!;
        var clear = shell.Named<Button>("ClearGeneratorHistory");
        Assert.True(clear.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Front);
        Assert.True(history.IsConfirmingClear);
        Assert.Same(shell.Named<Button>("CancelClearHistory"), Focused(shell));

        WindowInput.Escape(shell.Front);
        Assert.Same(history, shell.Shell.GeneratorHistory);
        Assert.False(history.IsConfirmingClear);
        Assert.Single(history.Rows);
        Assert.Same(clear, Focused(shell));

        WindowInput.Enter(shell.Front);
        WindowInput.Enter(shell.Front);
        Assert.Same(clear, Focused(shell));
        Assert.Single(history.Rows);

        WindowInput.Enter(shell.Front);
        Walk(shell, 2);
        WindowInput.Escape(shell.Front);
        Assert.Same(history, shell.Shell.GeneratorHistory);
        Assert.Same(clear, Focused(shell));

        WindowInput.Enter(shell.Front);
        Assert.Same(shell.Named<Button>("ConfirmClearHistory"), Assert.Single(Walk(shell, 1)));
        WindowInput.Enter(shell.Front);
        Assert.Empty(history.Rows);
        Assert.Same(shell.Named<Button>("CloseGeneratorHistory"), Focused(shell));
        WindowInput.Escape(shell.Front);
        Assert.Null(shell.Shell.GeneratorHistory);
    });

    [Fact]
    public Task The_history_takes_Tab_through_each_values_buttons_then_its_foot() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-keys-history-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        using (var value = new Keypaste.Core.SecretBuffer())
        {
            value.Append("Kq7-kept-value");
            shell.Session.Unlocked!.KeepGenerated(value, null);
        }

        shell.Shell.OpenGeneratorHistoryCommand.Execute(null);
        RenderedShell.Drain();
        var close = shell.Named<Button>("CloseGeneratorHistory");
        Assert.True(close.Focus(NavigationMethod.Tab));
        var masked = shell.Named<RevealedValue>("HistoryValue");
        var row = masked.GetVisualAncestors().OfType<Border>().Single(border => border.Classes.Contains("generator-history-row"));
        var slot = Assert.Single(row.GetVisualDescendants().OfType<HoverActions>());
        var buttons = slot.GetVisualDescendants().OfType<Button>().ToArray();
        Assert.Equal(3, buttons.Length);
        Assert.Equal(0, slot.Opacity);
        shell.Hover(masked);
        Assert.Equal(1, slot.Opacity);
        Assert.All(buttons, button => Assert.Equal((26d, 26d), (button.Bounds.Width, button.Bounds.Height)));
        Assert.Equal(buttons[0].Bounds.Right + 2, buttons[1].Bounds.Left);
        WindowInput.Leave(shell.Front);
        Assert.Equal(0, slot.Opacity);
        var stops = Walk(shell, 1);
        Assert.Same(buttons[0], stops[0]);
        Assert.Equal(1, slot.Opacity);
        stops.AddRange(Walk(shell, 4));
        Assert.Equal(0, slot.Opacity);
        Assert.False(masked.IsRevealed);
        Assert.Null(shell.Clipboard.Content);
        var walked = stops.Select(Spoken).ToList();

        Assert.Equal(5, walked.Count);
        Assert.Equal(Resources.Strings.ClearHistory, walked[^2]);
        Assert.Equal(Resources.Strings.Close, walked[^1]);
        Assert.All(walked, name => Assert.False(string.IsNullOrEmpty(name)));
        Assert.DoesNotContain(walked, name => name!.Contains("Kq7-kept-value", StringComparison.Ordinal));
    });

    // The named control a stop belongs to: the stop itself, or the slider or box whose inner part takes the keyboard.
    private static string? NameOf(Control stop) =>
        stop.Name is { Length: > 0 } name && !name.StartsWith("PART_", StringComparison.Ordinal) ? name : stop.GetVisualAncestors().OfType<Control>().FirstOrDefault(parent => parent.Name is { Length: > 0 } named && !named.StartsWith("PART_", StringComparison.Ordinal))?.Name;

    private static List<Control> Walk(RenderedShell shell, int steps)
    {
        List<Control> stops = [];

        for (var step = 0; step < steps; step++)
        {
            shell.Front.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            shell.Front.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            RenderedShell.Drain();
            stops.Add(Focused(shell));
        }

        return stops;
    }

    private static Control Focused(RenderedShell shell) => Assert.IsAssignableFrom<Control>(shell.Front.FocusManager!.GetFocusedElement());

    private static string? Spoken(Control control) =>
        AutomationProperties.GetName(control) is { Length: > 0 } name ? name : ControlAutomationPeer.CreatePeerForElement(control).GetName();
}
