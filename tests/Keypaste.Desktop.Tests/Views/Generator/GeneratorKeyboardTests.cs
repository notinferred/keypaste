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
/// The generator from the keyboard (209, A16, A17): Tab walks the popover in reading order and stays in it, every stop named by what it
/// is, never by a value; the history takes Tab through each kept value's eye, Copy and Delete, then Clear history and Close.
/// </summary>
[Trait("Level", "UI")]
public sealed class GeneratorKeyboardTests
{
    [Fact]
    public Task The_popover_takes_Tab_in_reading_order_and_keeps_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-keys-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        shell.Named<Button>("NewEntryGenerate").Focus(NavigationMethod.Tab);
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        // Opened from the keyboard, it takes the keyboard on New value, with the ring.
        Assert.Equal("RegenerateGenerated", Focused(shell).Name);
        var card = shell.Named<SheetBox>("GeneratorCard");
        var walked = Walk(shell, 13);

        Assert.All(walked, stop => Assert.True(card.IsVisualAncestorOf(stop) || stop == card, $"{stop.Name} is outside the popover"));
        Assert.All(walked, stop => Assert.False(string.IsNullOrEmpty(Spoken(stop)), $"{stop.Name} has no name"));
        Assert.Equal(
            ["PasswordKind", "PassphraseKind", "LengthSlider", "UseUppercase", "UseLowercase", "UseDigits", "UseSymbols", "AdvancedToggle", "CopyGenerated", "UseGenerated"],
            walked.Select(stop => NameOf(stop)).Where(name => name is not ("RevealGenerated" or "RegenerateGenerated")).Take(10));
        Assert.Equal(["GeneratedValue", "RevealGenerated", "RegenerateGenerated"], walked.Skip(10).Select(NameOf));
        Assert.Contains(walked, stop => NameOf(stop) == "RegenerateGenerated");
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
        shell.Window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
        RenderedShell.Drain();
        Assert.Same(close, Focused(shell));
        Assert.Equal(before, close.Bounds);
        Assert.Single(layer.Children);
        Assert.Same(close, Assert.Single(Walk(shell, 1)));
        Assert.Single(layer.Children);
        shell.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();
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
        WindowInput.Leave(shell.Window);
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
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            RenderedShell.Drain();
            stops.Add(Focused(shell));
        }

        return stops;
    }

    private static Control Focused(RenderedShell shell) => Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());

    private static string? Spoken(Control control) =>
        AutomationProperties.GetName(control) is { Length: > 0 } name ? name : ControlAutomationPeer.CreatePeerForElement(control).GetName();
}
