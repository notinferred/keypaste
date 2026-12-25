using Avalonia;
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

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// The item pane from the keyboard: each field row a screen reader reaches says its name, and the agent mark's words with it; a plain value
/// the keyboard reaches to select draws the focus ring; the Add field row is no stop of its own, its button is; and a field being edited
/// names its type chip and its menu by the field.
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemPaneKeyboardTests
{
    [Fact]
    public Task A_field_row_says_its_name_and_its_agent_mark() => HeadlessSession.On(() =>
    {
        using var shell = Open();
        var row = Row(shell, "API_TOKEN");

        Assert.True(row.Focusable);
        Assert.Equal("API_TOKEN", Spoken(row));

        Detail(shell).Fields.Single(field => field.Name == "API_TOKEN").HasAgentMark = true;
        RenderedShell.Drain();

        Assert.Equal("API_TOKEN, " + Resources.Strings.AnAgentUsedItRecently, Spoken(row));
    });

    [Fact]
    public Task A_selectable_value_draws_the_focus_ring_and_Add_field_is_no_stop_of_its_own() => HeadlessSession.On(() =>
    {
        using var shell = Open();

        Assert.NotNull(shell.Named<SelectableValueText>("UsernameText").FocusAdorner);
        Assert.NotNull(shell.Named<SelectableValueText>("CreatedText").FocusAdorner);

        var add = shell.Named<Button>("AddEditedField");
        Assert.False(add.FindAncestorOfType<FieldRow>()!.Focusable, "the Add field row is a stop with nothing to say");
        Assert.True(add.Focusable);
    });

    [Fact]
    public Task A_field_being_edited_names_its_type_chip_and_its_menu_by_the_field() => HeadlessSession.On(() =>
    {
        using var shell = Open();
        Detail(shell).EditCommand.Press();
        RenderedShell.Drain();

        var edited = shell.Window.GetVisualDescendants().OfType<Control>()
            .First(row => row.Name == "EditedField" && row.IsEffectivelyVisible && row.DataContext is EditedFieldRow { OpenedName: "API_TOKEN" });
        Control In(string name) => edited.GetVisualDescendants().OfType<Control>().Single(control => control.Name == name);

        Assert.DoesNotContain(edited.GetVisualDescendants().OfType<Button>(), button => button.Name == "EditedFieldType" && button.IsEffectivelyVisible);
        ((EditedFieldRow)edited.DataContext!).ChangeTypeCommand.Press();
        shell.Settle();
        Assert.Equal("Type of API_TOKEN: guessed Secret", Spoken(In("EditedFieldType")));
        Assert.Equal(Resources.Strings.MoreForValue.Replace("{0}", "API_TOKEN", StringComparison.Ordinal), Spoken(In("EditedFieldMenu")));
    });

    /// <summary>A row on the pane, an item's field or a stage's variable, is lit wherever the pointer is on it, the space between its name and its
    /// value too, and lights and outlines itself 12 past each side in the selected row's corners, with nothing cutting the ends off.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_row_lights_across_its_empty_space_and_takes_one_line_from_the_keyboard(bool variable) => HeadlessSession.On(() =>
    {
        using var shell = variable ? new RenderedShell("keypaste-row-look-") : Open();
        if (variable)
        {
            shell.OpenProject();
        }

        var row = variable
            ? shell.Window.GetVisualDescendants().OfType<FieldRow>().First(field => field.Classes.Contains("variable-row"))
            : Row(shell, "Username");
        var fill = row.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Fill" && part.TemplatedParent == row);
        var hover = row.FindResource(row.ActualThemeVariant, "KpFillHover");
        WindowInput.Leave(shell.Window);
        Assert.NotEqual(hover, fill.Background);

        var width = row.Bounds.Width;
        foreach (var x in new[] { -6, width * 0.02, width * 0.2, width * 0.31, width * 0.5, width * 0.7, width + 6 })
        {
            WindowInput.Leave(shell.Window);
            shell.Window.MouseMove(row.TranslatePoint(new Point(x, row.Bounds.Height / 2), shell.Window)!.Value);
            Assert.True(row.IsPointerOver, $"{x} along its {width}, the row has no pointer");
            Assert.Equal(hover, fill.Background);
        }

        var whole = new Rect(-12, 0, row.Bounds.Width + 24, row.Bounds.Height);
        Assert.Equal(whole, fill.Bounds);
        Assert.DoesNotContain(fill.GetVisualAncestors().OfType<Control>().Where(part => part.ClipToBounds), part =>
            part.TranslatePoint(default, row)!.Value.X > -12 || part.TranslatePoint(new Point(part.Bounds.Width, 0), row)!.Value.X < whole.Right);

        Assert.True(row.Focus(NavigationMethod.Tab));
        RenderedShell.Drain();
        var line = AdornerLayer.GetAdornerLayer(row)!.Children.OfType<Border>().Single(part => AdornerLayer.GetAdornedElement(part) == row);
        Assert.Equal(whole.Size, line.Bounds.Size);
        Assert.Equal(fill.CornerRadius, line.CornerRadius);
        Assert.Equal(1, line.BoxShadow.Count);
        Assert.Equal((1, true), (line.BoxShadow[0].Spread, line.BoxShadow[0].IsInset));
    });

    /// <summary>A press on the empty part of a row being typed in, an edited item's or New item's, leaves the keyboard in its field.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_press_beside_the_field_being_typed_in_leaves_the_keyboard_in_it(bool newItem) => HeadlessSession.On(() =>
    {
        using var shell = Open();
        if (newItem)
        {
            ((EntriesViewModel)shell.Shell.Content!).BeginAddCommand.Execute(null);
        }
        else
        {
            Detail(shell).EditCommand.Press();
        }

        RenderedShell.Drain();
        shell.Frame();

        var row = Row(shell, "Username");
        Assert.Contains(newItem ? "draft" : "editing", row.Classes);
        var field = row.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible);
        WindowInput.Click(shell.Window, field);

        var label = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label");
        var start = label.TranslatePoint(new Point(label.Bounds.Width, 0), row)!.Value.X;
        var end = field.TranslatePoint(default, row)!.Value.X;
        foreach (var x in new[] { -6, (start + end) / 2, row.Bounds.Width + 6 })
        {
            var at = row.TranslatePoint(new Point(x, row.Bounds.Height / 2), shell.Window)!.Value;
            shell.Window.MouseDown(at, MouseButton.Left);
            shell.Window.MouseUp(at, MouseButton.Left);
            RenderedShell.Drain();
            Assert.True(field.IsKeyboardFocusWithin, $"a press {x} along the row took the keyboard from its field");
        }
    });

    /// <summary>A card that comes in front while an item saves keeps the keyboard as the save ends, whether or not anything in it has the focus, and the item has it again once its window is back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_card_in_front_keeps_the_keyboard_as_a_save_ends(bool typing) => HeadlessSession.On(() =>
    {
        using var shell = Open();
        var detail = Detail(shell);
        var typedInCard = new TextBox();
        var card = new Window { Width = 200, Height = 100, Content = typedInCard };
        var star = shell.Named<Button>("FavoriteItem");
        var was = detail.IsFavorite;

        using (new HeldSave(shell))
        {
            star.Focus(NavigationMethod.Tab);
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.True(detail.IsSaving);
            card.Show();
            WindowInput.PutInFront(card, shell.Window);

            if (typing)
            {
                typedInCard.Focus();
            }
        }

        shell.Settle();
        Assert.Equal(!was, detail.IsFavorite);
        Assert.Equal(typing, typedInCard.IsFocused);
        Assert.False(shell.Window.FocusManager!.GetFocusedElement() is Visual taken && TopLevel.GetTopLevel(taken) == shell.Window, "the item took the keyboard from the card");
        card.Close();
        WindowInput.ActivateFromAnotherApp(shell.Window);
        shell.Settle();
        Assert.True(shell.Window.FocusManager!.GetFocusedElement() is Control back && shell.Named<ContentControl>("EntryPane").IsVisualAncestorOf(back), $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
    });

    private static RenderedShell Open()
    {
        var shell = new RenderedShell("keypaste-pane-keyboard-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        shell.Frame();
        return shell;
    }

    private static EntryDetailViewModel Detail(RenderedShell shell) => ((EntriesViewModel)shell.Shell.Content!).Detail!;

    private static FieldRow Row(RenderedShell shell, string label) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().First(row => row.Label == label && row.IsEffectivelyVisible);

    private static string? Spoken(Control control) =>
        AutomationProperties.GetName(control) is { Length: > 0 } name ? name : ControlAutomationPeer.CreatePeerForElement(control).GetName();
}
