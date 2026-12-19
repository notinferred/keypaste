using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// New item opens in place in the item pane, beside the list and with no backdrop: the grid of templates in it when none was named, whose tile opens
/// its form there, and the form's header, rows, custom fields and Save.
/// </summary>
[Trait("Level", "UI")]
public sealed class NewItemSheetTests
{
    [Fact]
    public Task The_sidebars_New_and_the_shifted_chord_open_the_grid_and_a_tile_opens_its_form_in_the_same_sheet() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-grid-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var file = shell.Commands.Menus.Single(group => group.Header == Strings.FileMenu).Entries;
        var fromTemplate = file.OfType<AppCommand>().Single(command => command.Header == Strings.NewItemFromTemplateLabel);

        Assert.Equal(new KeyGesture(Key.N, (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift), fromTemplate.Keys[0]);

        foreach (var open in new Action[] { () => shell.Shell.NewItemCommand.Execute(null), () => shell.Commands.ForChord(fromTemplate.Keys[0].Key, fromTemplate.Keys[0].KeyModifiers)!.Run() })
        {
            open();
            RenderedShell.Drain();

            var grid = shell.Named<Panel>("TemplateSheet");
            var sheet = shell.Named<Border>("NewItemDialog");
            Assert.True(grid.IsEffectivelyVisible);
            Assert.True(sheet.IsEffectivelyVisible, "the grid is not in the form's sheet");
            Assert.False(shell.Named<ScrollViewer>("NewItemRows").IsEffectivelyVisible);
            var tiles = Tiles(shell);
            // Every template but a blank item, which File › New item by kind still makes: two even rows of five.
            Assert.Equal(TemplateChoice.All.Where(choice => choice.Template != ItemTemplate.Blank).Select(choice => choice.Label), tiles.Select(Avalonia.Automation.AutomationProperties.GetName));
            Assert.Same(tiles[0], shell.Window.FocusManager?.GetFocusedElement());
            Assert.Equal(26, tiles[0].GetVisualDescendants().OfType<KpIcon>().Single().Size);

            Assert.NotNull(grid.FindAncestorOfType<EntriesView>());
            Assert.DoesNotContain(grid.GetVisualAncestors().OfType<Border>(), border => border.Classes.Contains("backdrop"));

            shell.Tap(tiles.Single(tile => Equals(tile.CommandParameter, ItemTemplate.ApiKey)));
            RenderedShell.Drain();

            Assert.False(grid.IsEffectivelyVisible);
            Assert.True(sheet.IsEffectivelyVisible);
            Assert.Equal(ItemTemplate.ApiKey, items.NewItem!.Template);
            Assert.True(shell.Named<TextBox>("NewItemKeyName").IsEffectivelyVisible);

            shell.Tap(shell.Named<Button>("CancelNewItem"));
            RenderedShell.Drain();
            Assert.Null(items.NewItem);
        }

        // The grid has no header of its own, so Esc is its Cancel.
        shell.Shell.NewItemCommand.Execute(null);
        RenderedShell.Drain();
        Assert.False(shell.Named<Button>("CancelNewItem").IsEffectivelyVisible);
        shell.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.False(items.IsAdding);
    });

    /// <summary>A template's tile is calm: its icon in the primary text on a grey ground, pointed or not, never the accent, so the sheet's one accent stays Save's.</summary>
    [Fact]
    public Task A_tile_keeps_its_icon_grey_and_never_takes_the_accent() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-calm-tiles-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries).ChooseTemplateCommand.Press();
        RenderedShell.Drain();
        var tile = Tiles(shell)[0];
        var ground = tile.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("template-icon"));
        var resting = ground.Background;

        shell.Hover(tile);
        tile.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        Assert.Equal(resting, ground.Background);
        Assert.NotEqual(Token(shell, "KpSel"), ground.Background);
        Assert.Equal(Token(shell, "KpInk"), tile.GetVisualDescendants().OfType<KpIcon>().Single().Foreground);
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

        var generate = shell.Named<Button>("NewEntryGenerate");
        Assert.Contains("ghost", generate.Classes);
        Assert.Contains("row-action", generate.Classes);
        Assert.True(Left(generate, shell) > Left(shell.Named<MaskedInput>("NewEntryPassword"), shell), "Generate is not at the password's end");

        Assert.Contains("field-add", shell.Named<Button>("AddFieldMenu").Classes);
        Assert.NotNull(shell.Named<Button>("AddFieldMenu").FindAncestorOfType<FieldRow>());

        var save = shell.Named<Button>("CreateItem");
        var cancel = shell.Named<Button>("CancelNewItem");
        Assert.True(Left(cancel, shell) < Left(save, shell), "Cancel is not before Save");
        Assert.True(Left(sheet, shell) + sheet.Bounds.Width - (Left(save, shell) + save.Bounds.Width) < 40, "Save is not at the sheet's right");
        Assert.True(shell.Named<Border>("NewItemHeader").IsVisualAncestorOf(save), "Save is not in the header");
        Assert.True(Top(save, shell) < Top(shell.Named<ScrollViewer>("NewItemRows"), shell), "Save is not above the rows");
        Assert.False(save.IsEffectivelyEnabled, "Save does not wait for a title");

        title.Text = "github";
        RenderedShell.Drain();
        Assert.True(save.IsEffectivelyEnabled);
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

    private static object? Token(RenderedShell shell, string key) =>
        shell.Window.TryFindResource(key, shell.Window.ActualThemeVariant, out var value) ? value : null;

    [Fact]
    public Task A_focused_tiles_ring_shows_whole_with_a_gap_and_the_tiles_corners() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-tile-ring-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries).ChooseTemplateCommand.Press();
        RenderedShell.Drain();
        shell.Frame();
        var tiles = Tiles(shell);
        var viewport = shell.Named<Panel>("TemplateTiles").GetVisualAncestors().OfType<ScrollViewer>().First();
        var clip = new Rect(viewport.TranslatePoint(default, shell.Window)!.Value, viewport.Bounds.Size);

        foreach (var tile in tiles)
        {
            // The ring is the tile's own, drawn inside its bounds, so no clip of the grid or of the adorner layer can cut it.
            Assert.Null(tile.FocusAdorner);
            var ring = tile.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("tile-ring"));
            var face = tile.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("tile-face"));
            Assert.Equal(tile.IsFocused, ring.IsVisible);
            Assert.Equal(new Thickness(4), face.Margin);
            Assert.Equal(new Thickness(2), ring.BorderThickness);
            Assert.Equal(face.CornerRadius.TopLeft + 4, ring.CornerRadius.TopLeft);

            var drawn = new Rect(tile.TranslatePoint(default, shell.Window)!.Value, tile.Bounds.Size);
            Assert.True(clip.Contains(drawn), $"{AutomationName(tile)}'s focus ring at {drawn} is clipped by the grid at {clip}");
        }

        tiles[1].Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        var shown = tiles[1].GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("tile-ring"));
        Assert.True(shown.IsVisible);
        Assert.Equal(tiles[1].Bounds.Size, shown.Bounds.Size);
        Assert.False(tiles[0].GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("tile-ring")).IsVisible);
    });

    /// <summary>The grid puts the common kinds first and fills every row, its last as wide as the rest, under no placeholder.</summary>
    [Fact]
    public Task The_grid_puts_the_common_kinds_first_and_every_row_even() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-grid-rows-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries).ChooseTemplateCommand.Press();
        RenderedShell.Drain();
        var tiles = Tiles(shell);

        Assert.Equal(TemplateChoice.Common.Select(choice => choice.Label), tiles.Take(TemplateChoice.Common.Count).Select(AutomationName));

        var rows = tiles.GroupBy(tile => Math.Round(tile.TranslatePoint(default, shell.Window)!.Value.Y)).ToList();
        var left = rows.Min(row => row.Min(tile => Left(tile, shell)));
        var right = rows.Max(row => row.Max(tile => Left(tile, shell) + tile.Bounds.Width));
        Assert.All(rows, row =>
        {
            Assert.Equal(left, row.Min(tile => Left(tile, shell)), 1);
            Assert.Equal(right, row.Max(tile => Left(tile, shell) + tile.Bounds.Width), 1);
        });

        Assert.DoesNotContain(shell.Named<Panel>("TemplateSheet").GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Shape>(), shape => shape.StrokeDashArray is { Count: > 0 });
    });

    /// <summary>Every kind's name shows on one line, whole in English and trimmed rather than broken mid-word in a long language.</summary>
    [Theory]
    [InlineData("en-US")]
    [InlineData("long")]
    public Task Every_tiles_name_stays_on_one_line(string locale) => HeadlessSession.On(() =>
    {
        using var pseudo = PseudoLocale.Named(locale);
        using var shell = new RenderedShell("keypaste-new-item-grid-names-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries).ChooseTemplateCommand.Press();
        RenderedShell.Drain();
        shell.Frame();

        foreach (var tile in Tiles(shell))
        {
            var name = tile.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.Single(name.TextLayout.TextLines);

            if (locale == "en-US")
            {
                Assert.False(name.TextLayout.TextLines[0].HasCollapsed, $"{name.Text} is trimmed");
            }
        }
    });

    [Fact]
    public Task Arrow_keys_move_between_the_tiles() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-grid-arrows-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries).ChooseTemplateCommand.Press();
        RenderedShell.Drain();
        var tiles = Tiles(shell);
        Assert.Same(tiles[0], shell.Window.FocusManager?.GetFocusedElement());

        shell.Window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Same(tiles[1], shell.Window.FocusManager?.GetFocusedElement());

        shell.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        RenderedShell.Drain();
        var below = Assert.IsType<Button>(shell.Window.FocusManager?.GetFocusedElement());
        Assert.True(tiles.IndexOf(below) >= TemplateChoice.Common.Count, "Down did not reach the row below");

        shell.Window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.True(tiles.IndexOf(Assert.IsType<Button>(shell.Window.FocusManager?.GetFocusedElement())) < TemplateChoice.Common.Count, "Up did not come back to the common kinds");
    });

    // Every template's tile in the grid, in order.
    private static List<Button> Tiles(RenderedShell shell) =>
        [.. shell.Named<Panel>("TemplateTiles").GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("template-tile"))];

    private static string? AutomationName(Control control) => Avalonia.Automation.AutomationProperties.GetName(control);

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
            (newItem.Run, ItemTemplate.Login),
            (() => shell.Commands.ForChord(newItem.Keys[0].Key, newItem.Keys[0].KeyModifiers)!.Run(), ItemTemplate.Login),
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
        Assert.False(shell.Named<ComboBox>("NewItemSaveIn").IsEffectivelyVisible, "Save in shows with one vault open");

        var addField = shell.Named<Button>("AddFieldMenu");
        Assert.Equal(Strings.AddAField, Avalonia.Automation.AutomationProperties.GetName(addField));
        var (menu, _) = shell.OpenMenu("AddFieldMenu");
        Menus.Choose(menu, Menus.Rows(menu).Single(item => Equals(item.CommandParameter, NewItemField.CustomField)));

        Assert.False(menu.IsOpen);
        Assert.Single(items.NewItem!.CustomFields);
        Assert.True(shell.Named<ItemsControl>("NewItemCustomFields").IsEffectivelyVisible);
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

    [Fact]
    public Task Save_in_shows_at_the_foot_only_while_another_vault_is_open() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-save-in-", secondVault: "acme");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        var saveIn = shell.Named<ComboBox>("NewItemSaveIn");
        Assert.True(saveIn.IsEffectivelyVisible);
        Assert.True(
            saveIn.TranslatePoint(default, shell.Window)!.Value.Y > shell.Named<ScrollViewer>("NewItemRows").TranslatePoint(default, shell.Window)!.Value.Y,
            "Save in is not under the rows");
    });
}
