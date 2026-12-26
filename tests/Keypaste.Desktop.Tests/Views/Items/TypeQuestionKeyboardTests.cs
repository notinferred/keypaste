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

/// <summary>An item's question about a type that gives agents more: it has the keyboard on Cancel while it is open, and its field has it after.</summary>
[Trait("Level", "UI")]
public sealed class TypeQuestionKeyboardTests
{
    [Theory]
    [InlineData(PhysicalKey.Escape)]
    [InlineData(PhysicalKey.Enter)]
    public Task Escape_and_Return_keep_the_type(PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-type-question-", RenderedShell.AddPrivateKey);
        var detail = Ask(shell);
        var cancel = shell.Named<Button>("CancelLoosening");
        Assert.True(cancel.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");

        for (var press = 0; press < 3; press++)
        {
            Press(shell, PhysicalKey.Tab);
            Assert.True(shell.Named<SheetBox>("TypeLoosening").IsKeyboardFocusWithin, "Tab left the question");
        }

        Press(shell, PhysicalKey.Tab);
        Assert.True(cancel.IsFocused);
        Press(shell, key);

        Assert.False(detail.ShowsLoosening);
        Assert.Equal(FieldType.PrivateKey, detail.Fields.Single(row => row.Name == RenderedShell.PrivateKeyField).Type);
        AssertOnTheField(shell);
    });

    [Fact]
    public Task Confirming_gives_the_keyboard_to_the_field_once_it_is_saved() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-type-question-", RenderedShell.AddPrivateKey);
        var detail = Ask(shell);
        Press(shell, PhysicalKey.Tab);
        Assert.True(shell.Named<Button>("ConfirmLoosening").IsFocused);
        Press(shell, PhysicalKey.Enter);

        Assert.False(detail.ShowsLoosening);
        Assert.Equal(FieldType.Text, detail.Fields.Single(row => row.Name == RenderedShell.PrivateKeyField).Type);
        AssertOnTheField(shell);
    });

    /// <summary>A card in front as the question opens or closes keeps the keyboard, and the question or its field has it once the window is in front again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_card_in_front_keeps_the_keyboard(bool closes) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-type-question-", RenderedShell.AddPrivateKey);
        var typedInCard = new TextBox();
        var card = new Window { Width = 200, Height = 100, Content = typedInCard };
        var detail = Ask(shell, closes ? null : OpenCard);

        if (closes)
        {
            OpenCard();
            detail.Loosening!.Cancel.Execute(null);
        }

        shell.Settle();
        WindowInput.Type(card, "for the card");
        Assert.Equal("for the card", typedInCard.Text);
        Assert.Equal(!closes, detail.ShowsLoosening);
        card.Close();
        WindowInput.ActivateFromAnotherApp(shell.Window);

        if (closes)
        {
            AssertOnTheField(shell);
        }
        else
        {
            Assert.True(shell.Named<Button>("CancelLoosening").IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        }

        void OpenCard()
        {
            card.Show();
            WindowInput.PutInFront(card, shell.Window);
            typedInCard.Focus();
        }
    });

    // From the field's own ⋯ with the keyboard, as a person opens Type.
    private static EntryDetailViewModel Ask(RenderedShell shell, Action? justBefore = null)
    {
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        shell.Settle();
        var detail = items.Detail!;
        var row = Row(shell);
        var action = row.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && button.Focusable);
        Assert.True(action.Focus(NavigationMethod.Tab));
        detail.Fields.Single(field => field.Name == RenderedShell.PrivateKeyField).TypePopoverCommand!.Execute(null);
        shell.Settle();
        var asText = detail.TypePopover!.Menu.Options.Single(option => option.Type == FieldType.Text);
        justBefore?.Invoke();
        asText.Command.Execute(asText);
        shell.Settle();
        Assert.True(detail.ShowsLoosening);
        return detail;
    }

    private static FieldRow Row(RenderedShell shell) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row is { DataContext: EntryFieldRow { Name: RenderedShell.PrivateKeyField }, IsEffectivelyVisible: true });

    private static void AssertOnTheField(RenderedShell shell) =>
        Assert.True(Row(shell).IsKeyboardFocusWithin, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }
}
