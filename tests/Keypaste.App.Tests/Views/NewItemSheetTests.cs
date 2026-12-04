using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.App.Controls;
using Keypaste.App.Navigation;
using Keypaste.App.Resources;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Xunit;

namespace Keypaste.App.Tests.Views;

/// <summary>New item is Edit's sheet over the whole window: the grid of templates in it when none was named, whose tile opens its form there, and the form's rows, custom fields and Save.</summary>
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
            Assert.Equal(TemplateChoice.All.Select(choice => choice.Label), tiles.Select(Avalonia.Automation.AutomationProperties.GetName));
            Assert.Same(tiles[0], shell.Window.FocusManager?.GetFocusedElement());
            Assert.Equal(26, tiles[0].GetVisualDescendants().OfType<KpIcon>().Single().Size);

            var backdrop = grid.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("backdrop"));
            Assert.Equal(shell.Window.GetVisualDescendants().OfType<ShellView>().Single().Bounds.Size, backdrop.Bounds.Size);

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

        shell.Shell.NewItemCommand.Execute(null);
        RenderedShell.Drain();
        shell.Tap(shell.Named<Button>("CancelNewItem"));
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
        Assert.NotEqual(Token(shell, "KpAccentTint"), ground.Background);
        Assert.Equal(Token(shell, "KpTextPrimary"), tile.GetVisualDescendants().OfType<KpIcon>().Single().Foreground);
    });

    /// <summary>
    /// New item reads as Edit does (founder, 2026-11-29): the same sheet, its tile and an empty title centred with Title in grey, then borderless rows,
    /// each input at its row's end with a grey example, Generate a quiet icon at the password's end, Add field the custom fields' last row, and Cancel
    /// and Save at the bottom right.
    /// </summary>
    [Fact]
    public Task New_item_is_a_sheet_with_its_tile_and_title_centred_and_inputs_with_the_control_edge() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-as-edit-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        var sheet = shell.Named<Border>("NewItemDialog");
        Assert.Contains("item-sheet", sheet.Classes);
        Assert.Equal(520, sheet.Width);

        var title = shell.Named<TextBox>("NewItemTitle");
        Assert.Equal(string.Empty, title.Text ?? string.Empty);
        Assert.Equal(Strings.Title, title.PlaceholderText);
        Assert.Contains("in-row", title.Classes);
        AssertEdged(title);
        Assert.Contains("title-field", title.Classes);
        Assert.Equal(Avalonia.Media.TextAlignment.Center, title.TextAlignment);
        var tile = shell.Named<Panel>("NewItemTile");
        Assert.True(Math.Abs(Centre(tile, shell) - Centre(sheet, shell)) < 1, "the tile is not centred");

        var rows = shell.Named<ScrollViewer>("NewItemRows").GetVisualDescendants().OfType<FieldRow>().Where(row => row.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Contains("item-field", row.Classes));

        var url = shell.Named<TextBox>("NewEntryUrl");
        Assert.Contains("in-row", url.Classes);
        AssertEdged(url);
        Assert.Equal(Strings.ExampleWebAddress, url.PlaceholderText);
        var username = shell.Named<UsernameBox>("NewEntryUsername");
        Assert.Contains("in-row", username.Classes);
        Assert.Equal(Strings.ExampleUsername, username.PlaceholderText);
        Assert.Contains("in-row", shell.Named<MaskedInput>("NewEntryPassword").Classes);
        AssertEdged(shell.Named<MaskedInput>("NewEntryPassword"));

        var generate = shell.Named<Button>("NewEntryGenerate");
        Assert.Contains("ghost", generate.Classes);
        Assert.Contains("sm", generate.Classes);
        Assert.True(Left(generate, shell) > Left(shell.Named<MaskedInput>("NewEntryPassword"), shell), "Generate is not at the password's end");

        Assert.Contains("add-field", shell.Named<Button>("AddFieldMenu").Classes);
        Assert.NotNull(shell.Named<Button>("AddFieldMenu").FindAncestorOfType<FieldRow>());

        var save = shell.Named<Button>("CreateItem");
        var cancel = shell.Named<Button>("CancelNewItem");
        Assert.True(Left(cancel, shell) < Left(save, shell), "Cancel is not before Save");
        Assert.True(Left(sheet, shell) + sheet.Bounds.Width - (Left(save, shell) + save.Bounds.Width) < 40, "Save is not at the sheet's right");
        Assert.True(Top(save, shell) > Top(shell.Named<ScrollViewer>("NewItemRows"), shell), "Save is not under the rows");
        Assert.False(save.IsEffectivelyEnabled, "Save does not wait for a title");

        title.Text = "github";
        RenderedShell.Drain();
        Assert.True(save.IsEffectivelyEnabled);
    });

    /// <summary>A database's connection string is a masked row with the control edge like the rest, still filling the rows under it when one is pasted.</summary>
    [Fact]
    public Task A_databases_connection_string_is_an_edged_row_that_fills_the_rest() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-new-item-connection-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddOfKindCommand.Press(ItemTemplate.Database);
        RenderedShell.Drain();

        var connection = shell.Named<MaskedInput>("NewItemConnectionString");
        Assert.Contains("in-row", connection.Classes);
        AssertEdged(connection);
        Assert.Contains("item-field", connection.FindAncestorOfType<FieldRow>()!.Classes);

        shell.Clipboard.Plant("postgres://app:pw@db.example.com:5432/shop");
        await items.NewItem!.ConnectionString.Paste();
        RenderedShell.Drain();
        Assert.Equal("db.example.com", shell.Named<TextBox>("NewItemHost").Text);
        Assert.Contains("in-row", shell.Named<TextBox>("NewItemHost").Classes);
    });

    /// <summary>The DATABASE_URL a new database builds says in words what it is built from, never its KeePass placeholders.</summary>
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

        var preview = shell.Named<SelectableTextBlock>("BuiltValuePreview");
        Assert.True(preview.IsEffectivelyVisible, "the built value shows no preview");
        Assert.StartsWith("Built from Host", preview.Text, StringComparison.Ordinal);
        Assert.Contains("User", preview.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("{", preview.Text, StringComparison.Ordinal);
    });

    /// <summary>An input keeps a visible edge all round, so a person sees what can be typed in.</summary>
    private static void AssertEdged(Control input)
    {
        var edge = input.GetVisualDescendants().OfType<Border>().First(border => border.Name is "PART_BorderElement" or "Frame");
        Assert.True(edge.BorderThickness is { Left: > 0, Top: > 0, Right: > 0, Bottom: > 0 }, $"{input.Name}'s edge is {edge.BorderThickness}");
        Assert.True(edge.BorderBrush is Avalonia.Media.ISolidColorBrush { Color.A: > 0 }, $"{input.Name}'s edge has no colour");
    }

    private static object? Token(RenderedShell shell, string key) =>
        shell.Window.TryFindResource(key, shell.Window.ActualThemeVariant, out var value) ? value : null;

    private static double Centre(Visual control, RenderedShell shell) => Left(control, shell) + (control.Bounds.Width / 2);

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
    public Task Every_direct_way_to_a_form_opens_it_over_the_window_with_its_template() => HeadlessSession.On(() =>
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
                var (menu, _) = shell.OpenMenu("NewItemMenuButton");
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
    public Task A_login_form_has_its_rows_custom_fields_with_add_field_and_the_browser_footnote() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-rows-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        items.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        Assert.Same(shell.Named<TextBox>("NewItemTitle"), shell.Window.FocusManager?.GetFocusedElement());
        Assert.Equal(Strings.Save, shell.Named<Button>("CreateItem").Content);
        Assert.True(shell.Named<StackPanel>("FillsInBrowserNote").IsEffectivelyVisible);
        Assert.False(shell.Named<ComboBox>("NewItemSaveIn").IsEffectivelyVisible, "Save in shows with one vault open");

        var addField = shell.Named<Button>("AddFieldMenu");
        Assert.Equal(Strings.AddAField, Avalonia.Automation.AutomationProperties.GetName(addField));
        var (menu, _) = shell.OpenMenu("AddFieldMenu");
        Menus.Choose(menu, Menus.Rows(menu).Single(item => Equals(item.CommandParameter, NewItemField.CustomField)));

        Assert.False(menu.IsOpen);
        Assert.Single(items.NewItem!.CustomFields);
        Assert.True(shell.Named<ItemsControl>("NewItemCustomFields").IsEffectivelyVisible);

        items.NewItem.RemoveFieldCommand.Execute(NewItemField.Url);
        RenderedShell.Drain();
        Assert.False(shell.Named<StackPanel>("FillsInBrowserNote").IsEffectivelyVisible);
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

        shell.Named<Border>("NewItemDialog").Width = FieldRow.NarrowBelow;
        RenderedShell.Drain();

        Assert.True(Top(label, shell) + label.Bounds.Height <= Top(field, shell), "a narrow row puts the label above its field");
        Assert.Empty(LabelledFields.Problems(shell.Window));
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
