using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// New item from the keyboard (final 1105, A18): the title takes the keyboard as it opens, and Tab walks the header's Cancel, then each row
/// in reading order, its value before its row's buttons, Add field, the kind's tile and back to the title, every stop named.
/// </summary>
[Trait("Level", "UI")]
public sealed class NewItemKeyboardTests
{
    [Fact]
    public Task Tab_walks_the_header_then_each_row_in_reading_order_every_stop_named() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-keys-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        Assert.Equal("NewItemTitle", Focused(shell).Name);
        List<string> names = [];

        for (var step = 0; step < 40 && (names.Count == 0 || names[^1] != Resources.Strings.Title); step++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            RenderedShell.Drain();
            names.Add(Spoken(Focused(shell)) ?? string.Empty);
        }

        Assert.All(names, name => Assert.False(string.IsNullOrEmpty(name), "a stop has no name: " + string.Join(" → ", names)));
        string[] order =
        [
            Resources.Strings.Cancel, Resources.Strings.Username, Resources.Strings.Password, Resources.Strings.GenerateAPassword, Resources.Strings.URL,
            Resources.Strings.OneTimeCode, Resources.Strings.AddSetupKey, Resources.Strings.Notes, Resources.Strings.AddField, Resources.Strings.Title,
        ];
        Assert.Equal(order, order.Where(names.Contains));
        Assert.True(order.Select(name => names.IndexOf(name)).SequenceEqual(order.Select(name => names.IndexOf(name)).Order()), string.Join(" → ", names));
    });

    /// <summary>A pasted token swaps the value's plain box for the masked one, which takes the keyboard with it, its caret after the token.</summary>
    [Fact]
    public Task A_guess_that_swaps_the_editor_keeps_the_keyboard_in_the_row() => HeadlessSession.On(() =>
    {
        const string token = "ghp_0123456789abcdefghijABCDEFGHIJ012345";
        using var shell = new RenderedShell("keypaste-new-item-swap-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        items.NewItem!.AddFieldCommand.Execute(null);
        RenderedShell.Drain();
        var added = Assert.Single(items.NewItem.AddedCustomFields);
        added.Name = "Host";
        RenderedShell.Drain();

        WindowInput.Click(shell.Window, shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => ReferenceEquals(box.DataContext, added) && !box.Classes.Contains("field-name") && box.IsEffectivelyVisible));
        shell.Window.KeyTextInput(token);
        RenderedShell.Drain();
        Assert.True(added.TakesSecret);
        var masked = shell.Window.GetVisualDescendants().OfType<MaskedInput>().Single(input => ReferenceEquals(input.DataContext, added));
        Assert.True(masked.IsKeyboardFocusWithin, $"the keyboard went to {shell.Window.FocusManager!.GetFocusedElement()}");

        WindowInput.Type(shell.Window, "-z");
        Assert.True(added.Secret.Holds(token + "-z"));
    });

    private static Control Focused(RenderedShell shell) => Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());

    private static string? Spoken(Control control) =>
        AutomationProperties.GetName(control) is { Length: > 0 } name ? name : ControlAutomationPeer.CreatePeerForElement(control).GetName();
}
