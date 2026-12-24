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
    /// <summary>Save gives the keyboard to the part it refuses, wherever that is.</summary>
    [Theory]
    [InlineData("an altered title", "NewItemTitle")]
    [InlineData("no key name", "NewItemKeyName")]
    [InlineData("no key value", "NewItemKeyValue")]
    [InlineData("an unnamed field", "")]
    public Task Save_on_a_new_item_puts_the_keyboard_where_it_is_refused(string why, string input) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-refused-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddOfKindCommand.Press(why.Contains("key", StringComparison.Ordinal) ? ItemTemplate.ApiKey : ItemTemplate.Login);
        shell.Settle();
        var form = entries.NewItem!;
        form.Title = why == "an altered title" ? "a\u202Eb" : "fresh";
        if (why == "no key value")
        {
            form.KeyName = "LIVE_NAME";
        }

        if (why == "an unnamed field")
        {
            form.AddFieldCommand.Press();
            shell.Settle();
            form.CustomFields[^1].Secret.Replace("value");
            form.CustomFields[^1].Value = form.CustomFields[^1].TakesSecret ? string.Empty : "value";
        }

        shell.Settle();
        var save = shell.Named<Button>("CreateItem");
        save.Focus(NavigationMethod.Tab);
        shell.Tap(save);
        shell.Settle();
        Assert.True(entries.IsAdding, "it saved");
        var refused = input.Length > 0
            ? shell.Named<Control>(input)
            : shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Classes.Contains("field-name") && ReferenceEquals(box.DataContext, form.CustomFields[^1]));
        Assert.True(refused.IsKeyboardFocusWithin, $"refused for {why}, the keyboard did not reach it");
    });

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
        await SwappedSecret.EnterAsync(shell, plain, token, pasted);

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

    /// <summary>
    /// Every key typed into a field's value stays in it, whatever the value looks like on the way, and its type is guessed from the whole value
    /// once the keyboard leaves the box. Only a secret's shape changes the box under the keys, to hide them.
    /// </summary>
    [Theory]
    [InlineData("truenas.local", FieldType.Text)]
    [InlineData("true ", FieldType.Checkbox)]
    [InlineData("true", FieldType.Checkbox)]
    [InlineData("falsehood", FieldType.Text)]
    [InlineData("2026-12-01 14:30", FieldType.Text)]
    [InlineData("2026-12-01 ", FieldType.Text)]
    [InlineData("2026-12-01", FieldType.Date)]
    [InlineData("sam@northwind.dev", FieldType.Email)]
    [InlineData("sam@northwind.dev or it@northwind.dev", FieldType.Text)]
    [InlineData("https://eu.example.com", FieldType.Url)]
    [InlineData("https://eu.example.com and https://us.example.com", FieldType.Text)]
    [InlineData("8080", FieldType.Text)]
    [InlineData("123456", FieldType.Text)]
    [InlineData("a=b", FieldType.Text)]
    [InlineData("otpauth://totp/Acme:sam?secret=JBSWY3DPEHPK3PXP", FieldType.OneTimeCode)]
    public Task A_typed_value_is_kept_whole_and_typed_when_left(string typed, FieldType type) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-typed-");
        var (added, _) = PlainField(shell);

        foreach (var c in typed)
        {
            WindowInput.Type(shell.Window, c.ToString());
            Assert.True(added.Type == FieldType.Text || added.TakesSecret, $"the type became {added.Type} under the keys");
        }

        Assert.Equal(typed, added.ComposeValue());
        shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => ReferenceEquals(box.DataContext, added) && box.Classes.Contains("field-name")).Focus();
        RenderedShell.Drain();

        Assert.Equal((type, true, typed), (added.Type, added.IsTypeGuessed, added.ComposeValue()));
    });

    [Theory]
    [InlineData("2026-12-01", FieldType.Date)]
    [InlineData("true", FieldType.Checkbox)]
    [InlineData("https://eu.example.com", FieldType.Url)]
    public Task A_pasted_value_is_typed_once_left(string pasted, FieldType type) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-new-item-pasted-");
        var (added, plain) = PlainField(shell);
        await SwappedSecret.EnterAsync(shell, plain, pasted, pasted: true);

        Assert.Equal(FieldType.Text, added.Type);
        shell.Window.GetVisualDescendants().OfType<TextBox>().First(box => ReferenceEquals(box.DataContext, added) && box.Classes.Contains("field-name")).Focus();
        RenderedShell.Drain();

        Assert.Equal((type, pasted), (added.Type, added.ComposeValue()));
    });

    /// <summary>Keys that arrive before the window's queue runs follow the value behind the mask, so a token sent in one burst is kept whole.</summary>
    [Theory]
    [InlineData("ghp_0123456789abcdefghijABCDEFGHIJ012345")]
    [InlineData("2026-12-01 14:30")]
    public Task A_burst_of_keys_is_kept_whole(string typed) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-burst-");
        var (added, plain) = PlainField(shell);
        SwappedSecret.Burst(shell.Window, typed);

        Assert.Equal(typed, added.ComposeValue());

        if (added.TakesSecret)
        {
            SwappedSecret.AssertGone(shell.Window, plain, typed);
        }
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
