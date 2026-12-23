using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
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

    /// <summary>A secret typed or pasted into a plainly named field hides as it does in Edit, and leaves none of itself in the plain box.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_secret_in_a_plainly_named_field_hides_and_leaves_nothing_in_the_plain_box(bool pasted) => HeadlessSession.On(async () =>
    {
        const string token = "ghp_0123456789abcdefghijABCDEFGHIJ012345";
        using var shell = new RenderedShell("keypaste-new-item-leftover-");
        var (added, plain) = PlainField(shell);
        await SwappedSecret.EnterAsync(shell.Window, plain, token, pasted);

        Assert.Equal((FieldType.Secret, true, string.Empty), (added.Type, added.IsProtected, added.Value));
        Assert.True(added.Secret.Holds(token), "the masked input does not hold the token as it was entered");
        SwappedSecret.AssertGone(shell.Window, plain, token);

        WindowInput.Backspace(shell.Window, token.Length);
        Assert.Equal(string.Empty, added.ComposeValue());

        added.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        RenderedShell.Drain();
        SwappedSecret.AssertGone(shell.Window, plain, token);
        Assert.Equal(string.Empty, added.ComposeValue());
    });

    [Fact]
    public Task A_guess_that_swaps_the_editor_keeps_the_caret() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-caret-");
        var (added, plain) = PlainField(shell);
        SwappedSecret.TypeInTheMiddle(shell.Window, plain);

        Assert.True(added.TakesSecret);
        Assert.True(added.Secret.Holds(SwappedSecret.TypedInTheMiddle), "the keys after the swap landed elsewhere in the token");
        SwappedSecret.AssertGone(shell.Window, plain, SwappedSecret.TypedInTheMiddle);
    });

    /// <summary>A type the person chose stays theirs, whatever is typed after.</summary>
    [Fact]
    public Task A_chosen_type_stays_while_a_secret_is_typed() => HeadlessSession.On(() =>
    {
        const string token = "ghp_0123456789abcdefghijABCDEFGHIJ012345";
        using var shell = new RenderedShell("keypaste-new-item-chosen-");
        var (added, plain) = PlainField(shell);
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        WindowInput.Type(shell.Window, token);

        Assert.Equal((FieldType.Text, token, token), (added.Type, added.Value, plain.Text));
    });

    // A field named Host in New item's sheet, with the keyboard in its plain box.
    private static (NewItemCustomField Field, TextBox Plain) PlainField(RenderedShell shell)
    {
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        items.NewItem!.AddFieldCommand.Execute(null);
        RenderedShell.Drain();
        var added = Assert.Single(items.NewItem.AddedCustomFields);
        added.Name = "Host";
        RenderedShell.Drain();
        var plain = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => ReferenceEquals(box.DataContext, added) && !box.Classes.Contains("field-name") && box.IsEffectivelyVisible);
        WindowInput.Click(shell.Window, plain);
        return (added, plain);
    }

    private static Control Focused(RenderedShell shell) => Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());

    private static string? Spoken(Control control) =>
        AutomationProperties.GetName(control) is { Length: > 0 } name ? name : ControlAutomationPeer.CreatePeerForElement(control).GetName();
}
