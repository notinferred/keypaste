using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// An item's field reads label, value, icons (DESIGN Information 4): its label in a fixed column, its value starting at one place after it, and its icons
/// in a slot at the row's end that never lies over the value; Tab meets the rows in reading order; a right-to-left window mirrors all of it, and a row
/// edited in place puts its input in the value's cell with its quiet controls in the same slot.
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemFieldLayoutTests
{
    private const string _notes = "The recovery codes are in the safe.\nRotate the token every ninety days, and tell the team in the channel once it has changed, so nobody's deploy breaks.";

    private static (RenderedShell Shell, EntriesViewModel Entries) OnGithub()
    {
        var shell = new RenderedShell(
            "keypaste-field-layout-",
            seed: vault =>
            {
                vault.UpdateEntry(new VaultEntry { Title = "github", Username = "me", Password = RenderedShell.Current, Url = "https://github.com/login", Notes = _notes });
                vault.AddEntry(new VaultEntry { Title = "wifi", Notes = "Router in the hall." });
            });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        return (shell, entries);
    }

    // Both corners, since a mirrored control's own origin is its right edge.
    private static Rect At(RenderedShell shell, Visual control)
    {
        var origin = control.TranslatePoint(default, shell.Window)!.Value;
        var corner = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), shell.Window)!.Value;
        return new Rect(new Point(Math.Min(origin.X, corner.X), Math.Min(origin.Y, corner.Y)), new Point(Math.Max(origin.X, corner.X), Math.Max(origin.Y, corner.Y)));
    }

    private static FieldRow RowOf(RenderedShell shell, string label) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Label == label && row.IsEffectivelyVisible);

    private static TextBlock LabelOf(FieldRow row) => row.GetVisualDescendants().OfType<TextBlock>().First(block => block.Name == "Label");

    private static List<Control> ActionsOf(FieldRow row) =>
        [.. row.GetVisualDescendants().OfType<ContentPresenter>().Single(presenter => presenter.Name == "Actions")
            .GetVisualDescendants().OfType<Control>()
            .Where(control => control is Button or KpIcon { Name: "FieldProtected" } && control.IsEffectivelyVisible && control.FindAncestorOfType<Button>() is null)];

    private static CopyableValue ValueOf(FieldRow row) => row.GetVisualDescendants().OfType<CopyableValue>().Single();

    /// <summary>The cell a value is drawn in, whose first line stops short of its icons' slot.</summary>
    private static Rect RoomOf(RenderedShell shell, FieldRow row) =>
        At(shell, ValueOf(row).GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Cell"));

    private static Rect SlotOf(RenderedShell shell, FieldRow row) =>
        At(shell, ValueOf(row).GetVisualDescendants().OfType<HoverActions>().Single(actions => actions.Name == "Slot"));

    /// <summary>
    /// Where the value is drawn: a plain value's text, or the ink of a masked one, whose cell keeps the room's whole width so a reveal moves nothing.
    /// </summary>
    private static Rect DrawnOf(RenderedShell shell, FieldRow row)
    {
        if (row.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault(text => text.IsEffectivelyVisible) is { } text)
        {
            return At(shell, text);
        }

        var cell = At(shell, row.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.IsEffectivelyVisible));
        var frame = shell.Frame();
        var pixels = PixelRect.FromRect(cell, frame.Scaling);
        var shape = frame.Shape(pixels);
        var inked = Enumerable.Range(0, pixels.Width).Where(x => Enumerable.Range(0, pixels.Height).Any(y => shape[(y * pixels.Width) + x])).ToList();
        Assert.NotEmpty(inked);
        return new Rect(cell.Left + (inked.Min() / frame.Scaling), cell.Top, (inked.Max() - inked.Min() + 1) / frame.Scaling, cell.Height);
    }

    private static Grid ColumnsOf(FieldRow row) => row.GetVisualDescendants().OfType<Grid>().First(grid => grid.Name == "Columns");

    /// <summary>Whether Tab, pressed from the row <paramref name="from"/> until it leaves that row and its own buttons, lands on <paramref name="next"/> or inside it.</summary>
    private static bool TabsOutTo(RenderedShell shell, Control from, Control next)
    {
        from.Focus(NavigationMethod.Tab);

        for (var press = 0; press < 8 && shell.Window.FocusManager?.GetFocusedElement() is Visual inside && (inside == from || from.IsVisualAncestorOf(inside)); press++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        return shell.Window.FocusManager?.GetFocusedElement() is Visual focused && (focused == next || next.IsVisualAncestorOf(focused));
    }

    /// <summary>Whether Tab from <paramref name="from"/> lands on <paramref name="next"/> or inside it.</summary>
    private static bool TabsFrom(RenderedShell shell, Control from, Control next)
    {
        from.Focus(NavigationMethod.Tab);
        shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        RenderedShell.Drain();
        return shell.Window.FocusManager?.GetFocusedElement() is Visual focused && (focused == next || next.IsVisualAncestorOf(focused));
    }

    public static TheoryData<string> Fields => new() { "Username", "Password", "Website", "API_TOKEN", "Region" };

    [Theory]
    [MemberData(nameof(Fields))]
    public Task A_fields_label_comes_first_then_its_value_from_one_place_and_its_icons_at_the_rows_end(string field) => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub();
        using var _ = shell;
        var row = RowOf(shell, field);
        Assert.Empty(ActionsOf(row));
        var label = At(shell, LabelOf(row));
        var cell = RoomOf(shell, row);
        var slot = SlotOf(shell, row);

        Assert.True(label.Right <= cell.Left + 0.5, $"{field}'s value at {cell} starts before its label ends at {label.Right}");
        var beside = FieldCell.GetBesideFirstLine(ValueOf(row));
        Assert.True(beside > 0);
        Assert.True(cell.Right - beside <= slot.Left + 0.5, $"{field}'s icons at {slot} lie over its first line in {cell}");
        Assert.Equal(At(shell, ColumnsOf(row)).Right, slot.Right, 0.5);
        Assert.Equal(RoomOf(shell, RowOf(shell, "Username")).Left, cell.Left, 0.5);
        var drawn = DrawnOf(shell, row);
        Assert.True(drawn.Left - cell.Left is >= 0 and <= 12, $"{field}'s value is drawn at {drawn}, not at its cell's start {cell}");
    });

    [Theory]
    [InlineData("Password")]
    [InlineData("Website")]
    [InlineData("API_TOKEN")]
    public Task A_right_to_left_window_mirrors_a_fields_row(string field) => HeadlessSession.On(() =>
    {
        using var mirrored = PseudoLocale.RightToLeft();
        var (shell, _) = OnGithub();
        using var _ = shell;
        var row = RowOf(shell, field);

        var label = At(shell, LabelOf(row));
        var cell = RoomOf(shell, row);
        var slot = SlotOf(shell, row);

        Assert.True(cell.Right <= label.Left + 0.5, $"{field}'s value at {cell} runs into its label at {label}");
        var beside = FieldCell.GetBesideFirstLine(ValueOf(row));
        Assert.True(beside > 0);
        Assert.True(slot.Right <= cell.Left + beside + 0.5, $"{field}'s icons at {slot} lie over its first line in {cell}");
        Assert.Equal(At(shell, ColumnsOf(row)).Left, slot.Left, 0.5);
    });

    /// <summary>Tab meets the rows in reading order, each row taking the keyboard itself, and each copy icon's name says which field it copies.</summary>
    [Fact]
    public Task Tab_meets_the_values_in_reading_order_and_each_copy_icon_names_its_field() => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub();
        using var _ = shell;

        Assert.Equal("Copy Username", AutomationProperties.GetName(ValueOf(RowOf(shell, "Username")).CopyButton!));
        Assert.Equal("Copy Password", AutomationProperties.GetName(ValueOf(RowOf(shell, "Password")).CopyButton!));
        Assert.Equal("Copy Website", AutomationProperties.GetName(ValueOf(RowOf(shell, "Website")).CopyButton!));
        Assert.Equal("Copy API_TOKEN", AutomationProperties.GetName(ValueOf(RowOf(shell, "API_TOKEN")).CopyButton!));
        Assert.True(TabsOutTo(shell, RowOf(shell, "Username"), RowOf(shell, "Password")), "Tab out of the username does not reach the password");
        Assert.True(TabsOutTo(shell, RowOf(shell, "Password"), RowOf(shell, "Website")), "Tab out of the password does not reach the website");
    });

    /// <summary>A row edited in place puts its input in the value's cell and its quiet controls after it, in the row's slot, in Tab order.</summary>
    [Fact]
    public Task Edit_puts_each_inputs_quiet_controls_after_it_in_the_rows_slot() => HeadlessSession.On(() =>
    {
        var (shell, entries) = OnGithub();
        using var _ = shell;
        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();

        void After(Control input, Control action)
        {
            Assert.True(At(shell, input).Right <= At(shell, action).Left, $"{action.Name} at {At(shell, action)} is not after {input.Name} at {At(shell, input)}");
            Assert.True(TabsFrom(shell, input, action), $"Tab from {AutomationProperties.GetName(input)} does not reach {AutomationProperties.GetName(action)}");
        }

        // The password being edited shows its value, so its slot holds Generate alone.
        After(shell.Named<SecretEditor>("ReplacementPassword"), shell.Named<Button>("ReplacementPasswordGenerate"));
        entries.Detail.CancelCommand.Press();
        RenderedShell.Drain();

        entries.Detail.EditCommand.Press();
        RenderedShell.Drain();
        var token = shell.Window.GetVisualDescendants().OfType<Control>()
            .First(row => row.Name == "EditedField" && row.IsEffectivelyVisible && row.DataContext is EditedFieldRow { OpenedName: "API_TOKEN" });
        Control In(string name) => token.GetVisualDescendants().OfType<Control>().Single(control => control.Name == name);

        // A custom field's name is typed where its label reads and its value in the value's cell beside it.
        Assert.True(At(shell, In("EditedFieldName")).Right <= At(shell, In("EditedFieldValue")).Left, "the value is not after the field's name");
        Assert.True(TabsFrom(shell, In("EditedFieldName"), In("EditedFieldValue")), "Tab from the name does not reach the value");
        // Its menu follows the value in the slot, then its type chip ends the row once it shows.
        After(In("EditedFieldValue"), In("EditedFieldMenu"));
        Assert.DoesNotContain(token.GetVisualDescendants().OfType<Button>(), button => button.Name == "EditedFieldType" && button.IsEffectivelyVisible);
        ((EditedFieldRow)token.DataContext!).ChangeTypeCommand.Press();
        shell.Settle();
        Assert.True(At(shell, In("EditedFieldMenu")).Right <= At(shell, In("EditedFieldType")).Left, "the type chip is not after the field's menu");
    });

    /// <summary>
    /// Edit keeps every one-line row at one height with its value on its label's middle, a one-line note and tags with room for their add box included;
    /// a tag's chip ends with its words and its ×, and the title draws no line until it holds the keyboard.
    /// </summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task Edit_keeps_its_one_line_rows_alike_and_its_title_plain(double width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(
            "keypaste-edit-rows-",
            seed: vault => vault.UpdateEntry(new VaultEntry { Title = "github", Username = "me", Password = RenderedShell.Current, Url = "https://github.com", Notes = "One line" }));
        shell.Window.Width = width;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        shell.Settle();
        var item = entries.Detail!;
        item.EditCommand.Press();
        item.AddFirstTagCommand.Press();
        foreach (var tag in new[] { "env:keypaste-services:prod", "work" })
        {
            item.DraftTag = tag;
            item.AddTagCommand.Execute(null);
        }

        shell.Settle();

        var website = RowOf(shell, Strings.Website);
        Assert.All([RowOf(shell, Strings.Notes), RowOf(shell, Strings.Tags)], row =>
        {
            Assert.Equal(website.Bounds.Height, row.Bounds.Height);
            Assert.Equal(At(shell, LabelOf(website)).Center.Y - At(shell, website).Y, At(shell, LabelOf(row)).Center.Y - At(shell, row).Y, 1.0);
        });
        Assert.Equal(At(shell, LabelOf(RowOf(shell, Strings.Notes))).Center.Y, At(shell, shell.Named<SecretEditor>("DraftNotes")).Center.Y, 1.0);

        var chips = shell.Named<TagEditor>("TagsEditor").GetVisualDescendants().OfType<TagChip>().ToList();
        Assert.Equal(2, chips.Count);
        Assert.All(chips, chip =>
        {
            var words = At(shell, chip.GetVisualDescendants().OfType<TextBlock>().First(text => text.IsEffectivelyVisible));
            Assert.Equal(23, At(shell, chip).Right - words.Right, 1.0);
        });

        var title = shell.Named<TextBox>("DraftTitle");
        var cell = title.FindAncestorOfType<FieldCell>()!.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Cell");
        Assert.False(title.IsFocused);
        Assert.Equal(0, cell.BoxShadow.Count);
        Assert.True(title.Focus());
        shell.Settle();
        Assert.Equal(1, cell.BoxShadow.Count);
        Assert.Equal(At(shell, shell.Named<TextBlock>("ItemSubtitle")).Left, At(shell, cell).Left, 0.5);
    });

    public static TheoryData<bool, int, double> EditSizes => new()
    {
        { false, 100, 1000 },
        { true, 100, 1000 },
        { false, 200, 1440 },
        { false, 100, 720 },
        { true, 200, 1440 },
    };

    /// <summary>
    /// Each of the item's own rows edited in place starts its input after the same label column and keeps Generate's room, so the inputs line up at
    /// both ends whichever one is edited.
    /// </summary>
    [Theory]
    [MemberData(nameof(EditSizes))]
    public Task Every_Edit_input_lines_up_at_both_ends(bool rightToLeft, int percent, double width) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);
        using var mirrored = rightToLeft ? PseudoLocale.RightToLeft() : null;
        var (shell, entries) = OnGithub();
        using var _ = shell;
        shell.Window.Width = width;

        double Start(Control input) => rightToLeft ? At(shell, input).Right : At(shell, input).Left;
        double End(Control input) => rightToLeft ? At(shell, input).Left : At(shell, input).Right;
        var edges = new List<(string Name, double Start, double End)>();

        foreach (var name in new[] { "DraftUsername", "ReplacementPassword", "DraftUrl", "DraftNotes" })
        {
            entries.Detail!.EditCommand.Press();
            RenderedShell.Drain();
            var input = shell.Named<Control>(name);
            edges.Add((name, Start(input), End(input)));
            entries.Detail.CancelCommand.Press();
            RenderedShell.Drain();
        }

        Assert.All(edges, edge => Assert.True(Math.Abs(edge.Start - edges[0].Start) <= 0.5, $"{edge.Name} starts at {edge.Start}, not at {edges[0].Start} as the username does"));
        Assert.All(edges, edge => Assert.True(Math.Abs(edge.End - edges[0].End) <= 0.5, $"{edge.Name} ends at {edge.End}, not at {edges[0].End} as the username does"));
    });
}
