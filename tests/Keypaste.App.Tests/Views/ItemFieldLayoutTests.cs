using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.App.Controls;
using Keypaste.App.Navigation;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Keypaste.Core;
using Xunit;

namespace Keypaste.App.Tests.Views;

/// <summary>
/// An item's field reads as Passwords' does: its label, then its value flush with the row's end and nothing between, and
/// Tab meets the values in reading order; a right-to-left window mirrors all of it, and Edit's rows put each input after
/// the same label column with its quiet controls after it.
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

    /// <summary>The room a value is drawn in: its content, short of its icons.</summary>
    private static Rect RoomOf(RenderedShell shell, FieldRow row) =>
        At(shell, ValueOf(row).GetVisualDescendants().OfType<ContentPresenter>().Single(presenter => presenter.Name == "Value"));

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
    public Task A_fields_label_comes_first_then_its_value_at_the_rows_end_and_nothing_between(string field) => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub();
        using var _ = shell;
        var row = RowOf(shell, field);
        Assert.Empty(ActionsOf(row));
        var label = At(shell, LabelOf(row));
        var value = At(shell, ValueOf(row));
        var end = At(shell, ColumnsOf(row)).Right;

        var after = label.Right;

        foreach (var action in ActionsOf(row).Select(action => At(shell, action)).OrderBy(action => action.Left))
        {
            Assert.True(after <= action.Left + 0.5, $"{field}'s action at {action} starts before what comes ahead of it, which ends at {after}");
            after = action.Right;
        }

        Assert.True(after <= value.Left + 0.5, $"{field}'s value at {value} starts before its label and actions end at {after}");
        Assert.Equal(end, value.Right, 0.5);
        var drawn = DrawnOf(shell, row);
        Assert.True(Math.Abs(RoomOf(shell, row).Right - drawn.Right) <= 4, $"{field}'s value is drawn at {drawn}, not at the end of its room {RoomOf(shell, row)}");
    });

    [Fact]
    public Task A_short_value_is_drawn_at_the_rows_end_not_by_its_label() => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub();
        using var _ = shell;
        var row = RowOf(shell, "Username");
        var value = DrawnOf(shell, row);

        Assert.True(value.Left > At(shell, LabelOf(row)).Right + 100, $"the username at {value} sits by its label, not at the row's end");
        Assert.Equal(RoomOf(shell, row).Right, value.Right, 0.5);
    });

    /// <summary>Notes keep to the row's end, where the values' icons end, but their wrapped lines start level, since prose aligned to the right reads badly.</summary>
    [Fact]
    public Task Notes_keep_to_the_rows_end_with_their_wrapped_lines_starting_level() => HeadlessSession.On(() =>
    {
        var (shell, entries) = OnGithub();
        using var _ = shell;
        var notes = shell.Named<SelectableTextBlock>("NotesText");
        var row = notes.FindAncestorOfType<FieldRow>()!;
        var valuesEnd = At(shell, ValueOf(RowOf(shell, "Username"))).Right;
        Assert.Equal(valuesEnd, At(shell, notes).Right, 0.5);
        Assert.True(At(shell, LabelOf(row)).Right <= At(shell, notes).Left, "the notes run into their label");

        var lines = notes.TextLayout.TextLines;
        Assert.True(lines.Count > 2, $"the notes take {lines.Count} lines, too few to show how a wrapped line aligns");
        Assert.All(lines, line => Assert.Equal(0, line.Start, 0.5));

        // A note of one line sits at the row's end, as a short value does.
        entries.Selected = entries.Rows.Single(entry => entry.Title == "wifi");
        RenderedShell.Drain();
        notes = shell.Named<SelectableTextBlock>("NotesText");
        row = notes.FindAncestorOfType<FieldRow>()!;
        var note = At(shell, notes);
        Assert.Equal(valuesEnd, note.Right, 0.5);
        Assert.True(note.Left > At(shell, LabelOf(row)).Right + 50, $"the one-line note at {note} sits by its label, not at the row's end");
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
        var value = At(shell, ValueOf(row));
        var before = label.Left;

        foreach (var action in ActionsOf(row).Select(action => At(shell, action)).OrderByDescending(action => action.Right))
        {
            Assert.True(action.Right <= before + 0.5, $"{field}'s action at {action} runs past what comes ahead of it, which starts at {before}");
            before = action.Left;
        }

        Assert.True(value.Right <= before + 0.5, $"{field}'s value at {value} runs into its label and actions, which start at {before}");
        Assert.Equal(At(shell, ColumnsOf(row)).Left, value.Left, 0.5);
        var drawn = DrawnOf(shell, row);
        Assert.True(Math.Abs(RoomOf(shell, row).Left - drawn.Left) <= 4, $"{field}'s value is drawn at {drawn}, not at the end of its room {RoomOf(shell, row)}");
    });

    /// <summary>Tab meets the values in reading order, and each copy icon's name says which field it copies.</summary>
    [Fact]
    public Task Tab_meets_the_values_in_reading_order_and_each_copy_icon_names_its_field() => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub();
        using var _ = shell;

        var password = ValueOf(RowOf(shell, "Password")).CopyButton!;
        var url = ValueOf(RowOf(shell, "Website"));
        Assert.Equal("Copy Username", AutomationProperties.GetName(ValueOf(RowOf(shell, "Username")).CopyButton!));
        Assert.Equal("Copy Password", AutomationProperties.GetName(password));
        Assert.Equal("Copy Website", AutomationProperties.GetName(url.CopyButton!));
        Assert.Equal("Copy API_TOKEN", AutomationProperties.GetName(ValueOf(RowOf(shell, "API_TOKEN")).CopyButton!));
        Assert.True(TabsFrom(shell, password, url), "Tab from the password does not reach the website");
    });

    [Fact]
    public Task Edit_puts_each_inputs_quiet_controls_after_it_at_the_rows_end() => HeadlessSession.On(() =>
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

        After(shell.Named<MaskedInput>("ReplacementPassword"), shell.Named<Button>("ReplacementPasswordGenerate"));

        var token = shell.Window.GetVisualDescendants().OfType<Control>()
            .First(row => row.Name == "EditedField" && row.DataContext is EditedFieldRow { OpenedName: "API_TOKEN" });
        Control In(string name) => token.GetVisualDescendants().OfType<Control>().Single(control => control.Name == name);
        After(In("EditedFieldName"), In("EditedFieldType"));

        // A custom field's value has the row's width under its name and type, and Tab reaches it after the type.
        Assert.True(At(shell, In("EditedFieldName")).Bottom <= At(shell, In("EditedFieldValue")).Top, "the value is not under the field's name");
        Assert.True(TabsFrom(shell, In("EditedFieldType"), In("EditedFieldValue")), "Tab from the type does not reach the value");
        After(In("EditedFieldValue"), In("EditedFieldGenerate"));
        Assert.True(At(shell, In("EditedFieldGenerate")).Right <= At(shell, In("EditedFieldUp")).Left);
        Assert.True(At(shell, In("EditedFieldUp")).Right <= At(shell, In("EditedFieldDown")).Left);
        Assert.True(At(shell, In("EditedFieldDown")).Right <= At(shell, In("EditedFieldRemove")).Left);
    });

    public static TheoryData<bool, int, double> EditSizes => new()
    {
        { false, 100, 1000 },
        { true, 100, 1000 },
        { false, 200, 1440 },
        { false, 100, 720 },
        { true, 200, 1440 },
    };

    /// <summary>Every Edit row of the item's own fields starts its input after the same label column and keeps Generate's room, so the inputs line up at both ends.</summary>
    [Theory]
    [MemberData(nameof(EditSizes))]
    public Task Every_Edit_input_lines_up_at_both_ends(bool rightToLeft, int percent, double width) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);
        using var mirrored = rightToLeft ? PseudoLocale.RightToLeft() : null;
        var (shell, entries) = OnGithub();
        using var _ = shell;
        shell.Window.Width = width;
        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();

        Control[] inputs = [shell.Named<UsernameBox>("DraftUsername"), shell.Named<MaskedInput>("ReplacementPassword"), shell.Named<TextBox>("DraftUrl"), shell.Named<TextBox>("DraftNotes")];

        double Start(Control input) => rightToLeft ? At(shell, input).Right : At(shell, input).Left;
        double End(Control input) => rightToLeft ? At(shell, input).Left : At(shell, input).Right;
        Assert.All(inputs, input => Assert.True(
            Math.Abs(Start(input) - Start(inputs[0])) <= 0.5,
            $"{AutomationProperties.GetName(input) ?? input.Name} starts at {Start(input)}, not at {Start(inputs[0])} as the username does"));
        Assert.All(inputs, input => Assert.True(
            Math.Abs(End(input) - End(inputs[0])) <= 0.5,
            $"{AutomationProperties.GetName(input) ?? input.Name} ends at {End(input)}, not at {End(inputs[0])} as the username does"));
    });
}
