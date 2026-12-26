using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>A change saved from the item's pane turns the pane off and draws its fields again, and the keyboard is still where the person left it.</summary>
[Trait("Level", "UI")]
public sealed class PaneKeyboardTests
{
    private static readonly EntryName _item = new(string.Empty, "Sample");

    [Theory]
    [InlineData("ChecksChoice")]
    [InlineData("BrowserFillChoice")]
    public Task Choosing_a_mark_keeps_the_keyboard_on_its_choice(string name) => On((shell, detail) =>
    {
        var choice = shell.Named<ComboBox>(name);
        Hold(choice);

        Key(shell, PhysicalKey.Space);
        Assert.True(choice.IsDropDownOpen);
        Key(shell, PhysicalKey.ArrowDown);
        Key(shell, PhysicalKey.Enter);

        Assert.False(choice.IsDropDownOpen);
        Assert.True(((ItemMarkChoice)choice.SelectedItem!).Marked);
        Assert.Same(choice, Held(shell));

        // An arrow on the closed choice changes it at once.
        Key(shell, PhysicalKey.ArrowUp);
        Assert.False(((ItemMarkChoice)choice.SelectedItem!).Marked);
        Assert.Same(choice, Held(shell));
    });

    [Fact]
    public Task Toggling_a_checkbox_field_keeps_the_keyboard_on_it() => On((shell, detail) =>
    {
        Hold(CheckBoxOf(shell, "Production"));

        for (var press = 0; press < 2; press++)
        {
            Key(shell, PhysicalKey.Space);
            var box = CheckBoxOf(shell, "Production");
            Assert.Equal(press == 1, box.IsChecked);
            Assert.Same(box, Held(shell));
        }
    });

    [Theory]
    [InlineData("Region", "Production")]
    [InlineData("Zone", "Production")]
    public Task Removing_a_field_gives_the_keyboard_to_the_field_in_its_place(string removed, string next) => On((shell, detail) =>
    {
        detail.Fields.Single(field => field.Name == removed).RemoveCommand!.Execute(null);
        shell.Settle();
        Hold(shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Command == detail.ConfirmRemoveFieldCommand));

        Key(shell, PhysicalKey.Enter);

        Assert.DoesNotContain(detail.Fields, field => field.Name == removed);
        Assert.Same(CheckBoxOf(shell, next), Held(shell));
    });

    [Fact]
    public Task Confirming_a_type_keeps_the_keyboard_on_its_field() => On((shell, detail) =>
    {
        Hold(shell.Named<Button>("ConfirmHeldType"));

        Key(shell, PhysicalKey.Enter);

        Assert.Null(detail.Fields.Single(field => field.Name == "Region").HeldAs);
        var held = Assert.IsAssignableFrom<Control>(Held(shell));
        Assert.Contains(ItemEditTests.FieldRowOf(shell, "Region"), held.GetSelfAndVisualAncestors());
    }, shell => Assert.Null(shell.Session.ConfirmTypes(_item, [("Region", FieldType.Secret)])));

    /// <summary>The keyboard that moved on while a save ran stays where it went.</summary>
    [Fact]
    public Task A_save_never_takes_the_keyboard_from_another_place() => On((shell, detail) =>
    {
        Hold(shell.Named<ListBox>("Rows").GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.IsSelected));
        var there = Held(shell);
        Assert.NotNull(there);

        detail.ToggleFavoriteCommand.Execute(null);
        shell.Settle();

        Assert.Same(there, Held(shell));
    });

    private static Task On(Action<RenderedShell, EntryDetailViewModel> check, Action<RenderedShell>? before = null) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-pane-keyboard-", vault =>
            vault.CreateEntry(
                new VaultEntry { Title = _item.Title, Username = "sam", Password = "p" },
                [
                    new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text),
                    new FieldWrite("Production", "true", Protect: false, Type: FieldType.Checkbox),
                    new FieldWrite("Zone", "a", Protect: false, Type: FieldType.Text),
                ],
                []));
        before?.Invoke(shell);
        shell.Window.Width = 1400;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == _item.Title);
        shell.Settle();
        shell.Frame();
        check(shell, entries.Detail!);
    });

    private static void Hold(Control control)
    {
        control.BringIntoView();
        RenderedShell.Drain();
        Assert.True(control.Focus(NavigationMethod.Tab));
    }

    private static CheckBox CheckBoxOf(RenderedShell shell, string field) =>
        Assert.Single(ItemEditTests.FieldRowOf(shell, field).GetVisualDescendants().OfType<CheckBox>());

    private static IInputElement? Held(RenderedShell shell) => shell.Window.FocusManager?.GetFocusedElement();

    private static void Key(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
        shell.Frame();
    }
}
