using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// New item opens in place in the item pane, beside the list and with no backdrop, as the form of the kind it was opened for: its header, rows,
/// custom fields and Save.
/// </summary>
[Trait("Level", "UI")]
public sealed class NewItemSheetTests
{
    // New item opens as a kind, never on a grid of kinds (310): File's New item by kind makes every template, and no shifted ⌘N opens a grid.
    [Fact]
    public Task File_makes_every_kind_with_no_grid_of_kinds() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-kinds-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var file = shell.Commands.Menus.Single(group => group.Header == Strings.FileMenu).Entries;
        var byKind = file.OfType<AppSubmenu>().Single(submenu => submenu.Header == Strings.NewItemByKind).Entries().OfType<AppCommand>().ToList();
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        Assert.Equal(TemplateChoice.All.Select(choice => choice.MenuLabel), byKind.Select(kind => kind.Header));
        Assert.Null(shell.Commands.ForChord(Key.N, command | KeyModifiers.Shift));

        byKind.Single(kind => kind.Header == TemplateChoice.Of(ItemTemplate.ApiKey).MenuLabel).Run();
        RenderedShell.Drain();
        Assert.Equal(ItemTemplate.ApiKey, items.NewItem!.Template);
        Assert.True(shell.Named<TextBox>("NewItemKeyName").IsEffectivelyVisible);
        Assert.True(shell.Named<Button>("CancelNewItem").IsEffectivelyVisible);
    });

    /// <summary>One place looks typed in: Name's edit line leaves with the keyboard, also while a menu is open on another box, and comes back with it.</summary>
    [Fact]
    public Task Only_a_name_holding_the_keyboard_has_the_edit_line() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-line-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries).BeginAddCommand.Press();
        shell.Settle();
        var title = shell.Named<TextBox>("NewItemTitle");
        var line = title.FindAncestorOfType<FieldCell>()!.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Cell");
        var edit = title.FindResource(title.ActualThemeVariant, "KpEditLine");
        Assert.True(title.IsKeyboardFocusWithin);
        Assert.Equal(edit, line.BoxShadow);

        var password = shell.Named<MaskedInput>("NewEntryPassword").Editor!;
        password.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Assert.Equal(0, line.BoxShadow.Count);
        password.RaiseEvent(new ContextRequestedEventArgs());
        shell.Settle();
        Assert.True(password.ContextFlyout!.IsOpen);
        Assert.Equal(0, line.BoxShadow.Count);
        password.ContextFlyout.Hide();
        Menus.WaitOutTheExit((MenuFlyout)password.ContextFlyout);

        title.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Assert.Equal(edit, line.BoxShadow);
    });

    /// <summary>What one form was typed is gone with it: Undo in the next one brings back nothing, whichever field it was typed in.</summary>
    [Theory]
    [InlineData("NewItemTitle")]
    [InlineData("NewEntryUsername")]
    [InlineData("NewEntryUrl")]
    [InlineData("NewItemNotes")]
    public Task Undo_in_a_new_form_brings_back_nothing_of_the_one_before(string field) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-undo-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Press();
        RenderedShell.Drain();
        var box = Box();
        box.Focus();
        WindowInput.Type(shell.Window, "typed-before");
        Assert.Equal("typed-before", box.Text);
        items.CancelAddCommand.Press();
        RenderedShell.Drain();

        items.BeginAddCommand.Press();
        RenderedShell.Drain();
        box = Box();
        box.Focus();
        Assert.Equal(string.Empty, box.Text ?? string.Empty);
        box.Undo();
        box.Undo();
        Assert.Equal(string.Empty, box.Text ?? string.Empty);
        WindowInput.Type(shell.Window, "x");
        box.Undo();
        Assert.Equal(string.Empty, box.Text ?? string.Empty);

        TextBox Box()
        {
            var named = shell.Named<Control>(field);
            WindowInput.Reveal(shell.Window, named);
            return named as TextBox ?? named.GetVisualDescendants().OfType<TextBox>().First();
        }
    });

    /// <summary>
    /// New item reads as an item's pane does (final 1105, A18): a header with the kind's 36 tile, then the empty title on its edit line with Name in
    /// grey, Cancel and Save at the header's right; then rows, each input borderless in the value's cell with its placeholder, Generate a quiet
    /// button with its words at the password's end, and Add field the rows' last.
    /// </summary>
    [Fact]
    public Task New_item_reads_as_an_items_pane_with_its_header_and_borderless_inputs() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-as-edit-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        var sheet = shell.Named<Border>("NewItemDialog");
        Assert.Contains("item-sheet", sheet.Classes);

        var title = shell.Named<TextBox>("NewItemTitle");
        Assert.Equal(string.Empty, title.Text ?? string.Empty);
        Assert.Equal(Strings.Name, title.PlaceholderText);
        Assert.Contains("item-title", title.Classes);
        Assert.Contains("in-place", title.FindAncestorOfType<FieldCell>()!.Classes);
        var tile = shell.Named<Button>("NewItemTile");
        Assert.Equal(36, tile.Bounds.Width);
        var icon = Assert.Single(tile.GetVisualDescendants().OfType<IconTile>());
        Assert.Equal(tile.Bounds.Size, icon.Bounds.Size);
        Assert.False(icon.Focusable);
        Assert.True(tile.Focusable);
        Assert.True(Left(tile, shell) + tile.Bounds.Width <= Left(title, shell), "the tile is not before the title");

        var rows = shell.Named<ScrollViewer>("NewItemRows").GetVisualDescendants().OfType<FieldRow>().Where(row => row.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Contains("item-field", row.Classes));

        var url = shell.Named<TextBox>("NewEntryUrl");
        Assert.Contains("bare", url.Classes);
        AssertBorderless(url);
        Assert.Equal(Strings.WebsitePlaceholder, url.PlaceholderText);
        var username = shell.Named<UsernameBox>("NewEntryUsername");
        Assert.Contains("bare", username.Classes);
        Assert.Equal(Strings.UsernameOrEmail, username.PlaceholderText);
        Assert.Contains("bare", shell.Named<MaskedInput>("NewEntryPassword").Classes);
        AssertBorderless(shell.Named<MaskedInput>("NewEntryPassword"));
        Assert.Equal(Strings.TypeOrGenerateOne, shell.Named<MaskedInput>("NewEntryPassword").PlaceholderText);
        Assert.Equal(url.FontSize, Assert.Single(shell.Named<MaskedInput>("NewEntryPassword").GetVisualDescendants().OfType<SecretEditor>()).PlaceholderFontSize);

        var generate = shell.Named<Button>("NewEntryGenerate");
        Assert.Contains("ghost", generate.Classes);
        Assert.Contains("row-action", generate.Classes);
        Assert.True(Left(generate, shell) > Left(shell.Named<MaskedInput>("NewEntryPassword"), shell), "Generate is not at the password's end");

        Assert.Contains("field-add", shell.Named<Button>("AddNewItemField").Classes);
        Assert.NotNull(shell.Named<Button>("AddNewItemField").FindAncestorOfType<FieldRow>());

        var save = shell.Named<Button>("CreateItem");
        var cancel = shell.Named<Button>("CancelNewItem");
        Assert.True(Left(cancel, shell) < Left(save, shell), "Cancel is not before Save");
        Assert.True(Left(sheet, shell) + sheet.Bounds.Width - (Left(save, shell) + save.Bounds.Width) < 40, "Save is not at the sheet's right");
        Assert.True(shell.Named<Border>("NewItemHeader").IsVisualAncestorOf(save), "Save is not in the header");
        Assert.True(Top(save, shell) < Top(shell.Named<ScrollViewer>("NewItemRows"), shell), "Save is not above the rows");
        Assert.True(save.IsEffectivelyEnabled, "Save is off without saying what is missing");
    });

    [Fact]
    public Task A_new_database_is_the_lists_chosen_row_and_names_its_variable_in_the_monospace() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-row-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows[0];
        shell.Settle();
        items.BeginAddOfKindCommand.Execute(ItemTemplate.Database);
        shell.Settle();

        var list = shell.Named<ListBox>("Rows");
        var chosen = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>(), row => row.IsSelected);
        Assert.IsType<NewItemRow>(chosen.DataContext);
        Assert.Null(shell.Named<Border>("NewItemDialog").Background);

        var variable = shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Label == "DATABASE_URL" && row.IsEffectivelyVisible);
        Assert.Contains("mono-label", variable.Classes);
        Assert.All(
            shell.Window.GetVisualDescendants().OfType<FieldRow>().Where(row => row.Label == "Host" && row.IsEffectivelyVisible),
            row => Assert.DoesNotContain("mono-label", row.Classes));

        items.CancelAddCommand.Execute(null);
        shell.Settle();
        Assert.All(list.GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.IsSelected), row => Assert.IsType<EntryRow>(row.DataContext));
    });

    [Fact]
    public Task An_invalid_key_name_marks_the_whole_row_until_corrected() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-key-name-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddOfKindCommand.Press(ItemTemplate.ApiKey);
        RenderedShell.Drain();

        var name = shell.Named<TextBox>("NewItemKeyName");
        var row = name.FindAncestorOfType<FieldRow>()!;
        var surface = row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Surface");
        name.Focus(NavigationMethod.Tab);
        name.Text = "bad name";
        RenderedShell.Drain();
        Assert.Equal("bad name", name.Text);
        Assert.True(shell.Named<TextBlock>("NewItemKeyNameProblem").IsEffectivelyVisible);
        Assert.Contains(":error", row.Classes);
        Assert.Equal(Application.Current!.FindResource(row.ActualThemeVariant, "KpDangerLine"), surface.BoxShadow);

        name.Text = "EXAMPLE_KEY";
        RenderedShell.Drain();
        Assert.False(shell.Named<TextBlock>("NewItemKeyNameProblem").IsEffectivelyVisible);
        Assert.DoesNotContain(":error", row.Classes);
        Assert.Equal(Application.Current!.FindResource(row.ActualThemeVariant, "KpEditLine"), surface.BoxShadow);
    });

    /// <summary>A database's connection string is a borderless masked row like the rest, still filling the rows under it when one is pasted.</summary>
    [Fact]
    public Task A_databases_connection_string_is_a_borderless_row_that_fills_the_rest() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-new-item-connection-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddOfKindCommand.Press(ItemTemplate.Database);
        RenderedShell.Drain();

        var connection = shell.Named<MaskedInput>("NewItemConnectionString");
        Assert.Contains("bare", connection.Classes);
        AssertBorderless(connection);
        Assert.Contains("item-field", connection.FindAncestorOfType<FieldRow>()!.Classes);

        shell.Clipboard.Plant("postgres://app:pw@db.example.com:5432/shop");
        await items.NewItem!.ConnectionString.Paste();
        RenderedShell.Drain();
        Assert.Equal("db.example.com", shell.Named<TextBox>("NewItemHost").Text);
        Assert.Contains("bare", shell.Named<TextBox>("NewItemHost").Classes);
    });

    /// <summary>The DATABASE_URL a new database builds says in words that it is built from the fields above (A18), never its KeePass placeholders.</summary>
    [Fact]
    public Task A_databases_url_preview_names_the_fields_it_is_built_from_in_words() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-url-preview-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddOfKindCommand.Press(ItemTemplate.Database);
        RenderedShell.Drain();
        items.NewItem!.Engine = Core.DatabaseEngines.All[0];
        items.NewItem.Username = "app";
        RenderedShell.Drain();

        var row = shell.Named<ItemsControl>("NewItemTrailFields").GetVisualDescendants().OfType<FieldRow>().Single(field => field.Label == Core.DatabaseEngines.UrlField);
        var words = row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && text.Classes.Contains("built")).ToList();
        Assert.Equal([Strings.BuiltFromTheFields], words.Select(text => text.Text));
        Assert.DoesNotContain(row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible), text => text.Text?.Contains('{', StringComparison.Ordinal) == true);
    });

    /// <summary>An input in New item is typed borderless in its row, as a field edited in place is: no box or fill round it, only its row's placeholder.</summary>
    private static void AssertBorderless(Control input)
    {
        var edge = input.GetVisualDescendants().OfType<Border>().First(border => border.Name is "PART_BorderElement" or "Frame");
        Assert.True(edge.BorderThickness == default, $"{input.Name} draws a box of {edge.BorderThickness}");
        Assert.True(edge.Background is null or Avalonia.Media.ISolidColorBrush { Color.A: 0 }, $"{input.Name} draws a fill");
    }


    [Fact]
    public Task Every_direct_way_to_a_form_opens_it_in_the_pane_with_its_template() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-sheet-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var file = shell.Commands.Menus.Single(group => group.Header == Strings.FileMenu).Entries;
        var newItem = file.OfType<AppCommand>().Single(command => command.Header == Strings.NewItemLabel);
        var byKind = file.OfType<AppSubmenu>().Single(submenu => submenu.Header == Strings.NewItemByKind).Entries().OfType<AppCommand>().ToList();

        (Action Open, ItemTemplate Kind)[] ways =
        [
            (() =>
            {
                var (menu, _) = shell.OpenMenu("NewButton");
                Menus.Choose(menu, menu.Items.OfType<MenuItem>().Single(item => Equals(item.CommandParameter, ItemTemplate.Card)));
            }, ItemTemplate.Card),
            (() => TakeLogin(newItem.Run), ItemTemplate.Login),
            (() => TakeLogin(shell.Commands.ForChord(newItem.Keys[0].Key, newItem.Keys[0].KeyModifiers)!.Run), ItemTemplate.Login),
            (byKind[^1].Run, TemplateChoice.All[^1].Template),
        ];

        foreach (var (open, kind) in ways)
        {
            open();
            RenderedShell.Drain();

            var sheet = shell.Named<Border>("NewItemDialog");
            Assert.True(sheet.IsEffectivelyVisible);
            Assert.Equal(kind, items.NewItem!.Template);
            Assert.Equal(string.Empty, shell.Named<TextBox>("NewItemTitle").Text ?? string.Empty);
            Assert.Null(shell.Shell.GeneratorPopover);

            items.CancelAddCommand.Execute(null);
            RenderedShell.Drain();
            Assert.False(sheet.IsEffectivelyVisible);
        }

        // New item… opens New's menu, where Login is the row chosen.
        void TakeLogin(Action openMenu)
        {
            openMenu();
            RenderedShell.Drain();
            var menu = (MenuFlyout)shell.Named<Button>("NewButton").Flyout!;
            Menus.Choose(menu, menu.Items.OfType<MenuItem>().Single(row => row.IsSelected));
        }
    });

    [Fact]
    public Task A_login_form_has_its_rows_and_custom_fields_with_add_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-rows-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        Assert.Same(shell.Named<TextBox>("NewItemTitle"), shell.Window.FocusManager?.GetFocusedElement());
        Assert.Equal(Strings.Save, shell.Named<Button>("CreateItem").Content);
        Assert.Equal(Strings.NoFolder, shell.Named<TextBlock>("NewItemLocation").Text);

        var addField = shell.Named<Button>("AddNewItemField");
        Assert.Null(addField.Flyout);
        shell.Tap(addField);
        RenderedShell.Drain();

        // The row starts empty with its name holding the keyboard, and its chip opens the grouped type menu on the guess.
        var added = Assert.Single(items.NewItem!.CustomFields);
        var rows = shell.Named<ItemsControl>("NewItemCustomFields");
        Assert.True(rows.IsEffectivelyVisible);
        var name = Assert.IsType<TextBox>(shell.Window.FocusManager?.GetFocusedElement());
        Assert.Contains("field-name", name.Classes);
        Assert.Same(added, name.DataContext);

        WindowInput.Type(shell.Window, "Region");
        Assert.Equal("Region", added.Name);
        var chip = rows.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "EditedFieldType");
        Assert.True(chip.IsEffectivelyVisible);
        Assert.Contains(chip.GetVisualDescendants().OfType<TagChip>(), guessed => guessed.IsEffectivelyVisible && guessed.Classes.Contains("guessed"));
        Assert.IsType<FieldTypeMenuView>(Assert.IsType<Popover>(chip.Flyout).Content);
    });

    [Fact]
    public Task A_rows_label_is_at_its_left_and_goes_above_while_the_form_is_too_narrow_for_both() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-labels-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        var field = shell.Named<UsernameBox>("NewEntryUsername");
        var row = field.FindAncestorOfType<FieldRow>()!;
        var label = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label");

        Assert.True(Left(label, shell) + label.Bounds.Width <= Left(field, shell), "the label stands left of its field");
        Assert.True(Math.Abs(Top(label, shell) - Top(field, shell)) < field.Bounds.Height, "the label is on its field's line");
        Assert.Empty(LabelledFields.Problems(shell.Window));

        // The value starts where an item's values do, 220 after the name's start (DESIGN, name-column), as the item pane's rows set it.
        Assert.Equal(220, Left(field.FindAncestorOfType<FieldCell>()!, shell) - Left(row, shell) + 9, 1);

        shell.Named<Border>("NewItemDialog").Width = FieldRow.NarrowBelow;
        RenderedShell.Drain();

        Assert.True(Top(label, shell) + label.Bounds.Height <= Top(field, shell), "a narrow row puts the label above its field");
        Assert.Empty(LabelledFields.Problems(shell.Window));
    });

    /// <summary>
    /// New item opens inside the item pane, with no backdrop and the list still beside it; the title takes the keyboard, Cancel and Save sit in its
    /// header, a switch of kind carries what was filled in over and says so under the title, and Esc discards the untouched form.
    /// </summary>
    [Fact]
    public Task New_item_opens_inside_the_item_pane_with_its_title_focused_and_Esc_discards() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-in-pane-");
        shell.Window.Width = 1280;
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        var pane = shell.Named<NewItemSheet>("NewItemPane");
        var detail = shell.Named<ContentControl>("EntryPane").GetVisualParent()!;
        Assert.True(pane.IsEffectivelyVisible);
        Assert.True(detail.IsVisualAncestorOf(pane), "New item is not in the item pane's area");
        Assert.NotNull(pane.FindAncestorOfType<EntriesView>());
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Border>(), border => border.IsEffectivelyVisible && border.Classes.Contains("backdrop"));
        Assert.True(shell.Named<ListBox>("Rows").IsEffectivelyVisible, "the list did not stay beside New item");

        var title = shell.Named<TextBox>("NewItemTitle");
        Assert.Same(title, shell.Window.FocusManager?.GetFocusedElement());
        var header = shell.Named<Border>("NewItemHeader");
        Assert.True(header.IsVisualAncestorOf(shell.Named<Button>("CancelNewItem")), "Cancel is not in the header");
        Assert.True(header.IsVisualAncestorOf(shell.Named<Button>("CreateItem")), "Save is not in the header");

        var carried = shell.Named<TextBlock>("NewItemCarriedOver");
        Assert.False(carried.IsEffectivelyVisible);
        items.NewItem!.Url = "https://example.com";
        var (menu, _) = shell.OpenMenu("NewItemTile");
        Menus.Choose(menu, Menus.Rows(menu).Single(row => Equals(row.CommandParameter, ItemTemplate.Note)));
        RenderedShell.Drain();

        Assert.Equal(ItemTemplate.Note, items.NewItem!.Template);
        Assert.Equal("https://example.com", items.NewItem.Url);
        Assert.True(carried.IsEffectivelyVisible, "a kind switch did not say what it carried over");
        Assert.Contains(Strings.Website, carried.Text, StringComparison.Ordinal);

        items.NewItem.Url = string.Empty;
        RenderedShell.Drain();
        title.Focus();
        shell.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.False(shell.Shell.HasDiscardPrompt, "Esc asked about a form holding nothing");
        Assert.False(items.IsAdding, "Esc did not discard New item");
        Assert.False(pane.IsEffectivelyVisible);
    });

    private static double Left(Visual control, RenderedShell shell) => control.TranslatePoint(default, shell.Window)!.Value.X;

    private static double Top(Visual control, RenderedShell shell) => control.TranslatePoint(default, shell.Window)!.Value.Y;

    /// <summary>With another vault open the form has no vault to choose: Details names the one in view, and the item is saved there.</summary>
    [Fact]
    public Task With_another_vault_open_Details_names_the_vault_the_item_goes_to() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-vaults-", secondVault: "acme");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        Assert.Equal($"{shell.Shell.VaultInView.Title} › {Strings.NoFolder}", shell.Named<TextBlock>("NewItemLocation").Text);
        Assert.DoesNotContain(shell.Named<Border>("NewItemDialog").GetVisualDescendants().OfType<ComboBox>(), choice => choice.IsEffectivelyVisible);
    });
}
