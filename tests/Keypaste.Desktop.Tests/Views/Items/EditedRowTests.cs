using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>What opens and moves around a field's row in Edit: its type menu only when asked, and nothing between a press and its release.</summary>
[Trait("Level", "UI")]
public sealed class EditedRowTests
{
    [Theory]
    [InlineData("add")]
    [InlineData("move")]
    [InlineData("remove another")]
    [InlineData("leave and return")]
    public Task The_types_open_only_when_asked(string next) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edited-types-");
        var detail = Edit(shell);
        var token = detail.EditorOf("API_TOKEN");
        token.ChangeTypeCommand.Press();
        shell.Settle();
        var chip = (Button)In(shell, token, "EditedFieldType");
        Assert.True(chip.Flyout!.IsOpen, "Change type did not open the types");
        chip.Flyout.Hide();
        shell.Settle();
        Assert.False(chip.Flyout.IsOpen);

        switch (next)
        {
            case "add":
                detail.AddEditedFieldCommand.Press();
                break;
            case "move":
                token.MoveDownCommand.Press();
                break;
            case "remove another":
                detail.EditorOf("Region").RemoveCommand.Press();
                break;
            default:
                shell.Shell.Current = Destinations.Of(DestinationKind.AgentActivity);
                shell.Settle();
                shell.Shell.Current = Destinations.Of(DestinationKind.Entries);
                shell.Settle();
                Assert.True(detail.IsEditing, "leaving closed the edit");
                break;
        }

        shell.Settle();
        var after = shell.Window.GetVisualDescendants().OfType<Button>().Where(button => button.Name == "EditedFieldType" && button.IsEffectivelyVisible && button.Flyout!.IsOpen).ToList();
        Assert.True(after.Count == 0, $"after {next} the type menu opened by itself");
    });

    [Theory]
    [InlineData("unnamed", "AddEditedField")]
    [InlineData("unnamed", "AddItemNote")]
    [InlineData("empty secret", "AddEditedField")]
    [InlineData("empty secret", "AddItemNote")]
    [InlineData("unnamed", "CancelEdit")]
    public Task A_click_beside_a_new_row_lands(string row, string button) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edited-click-");
        var detail = Edit(shell);
        detail.AddEditedFieldCommand.Press();
        shell.Settle();
        var added = detail.EditedFields[^1];
        if (row == "unnamed")
        {
            In(shell, added, "EditedFieldValue").Focus(NavigationMethod.Tab);
            WindowInput.Type(shell.Window, "value");
        }
        else
        {
            In(shell, added, "EditedFieldName").Focus(NavigationMethod.Tab);
            WindowInput.Type(shell.Window, "Live key");
            Assert.True(added.SaysStartsHidden);
        }

        var target = shell.Named<Button>(button);
        WindowInput.Reveal(shell.Window, target);
        shell.Settle();
        var fields = detail.EditedFields.Count;
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseMove(at);
        shell.Window.MouseDown(at, MouseButton.Left);
        shell.Settle();
        var moved = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), shell.Window)!.Value;
        Assert.Equal(at.Y, moved.Y, 1);
        shell.Window.MouseUp(at, MouseButton.Left);
        shell.Settle();

        var landed = button switch { "AddEditedField" => detail.EditedFields.Count > fields, "AddItemNote" => detail.ShowsNotesRow, _ => !detail.IsEditing };
        Assert.True(landed, $"the click on {button} was lost");

        if (detail.IsEditing)
        {
            Assert.False(added.SaysStartsHidden, "the line stayed once the row was left");
            Assert.Equal(row == "unnamed", added.HasNameProblem);
        }
    });

    /// <summary>A press the system takes over never comes up: the rows' lines then follow the keyboard again, with no other click.</summary>
    [Fact]
    public Task A_press_that_loses_the_pointer_stops_holding_the_lines() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edited-lost-");
        var detail = Edit(shell);
        detail.AddEditedFieldCommand.Press();
        shell.Settle();
        var unnamed = detail.EditedFields[^1];
        In(shell, unnamed, "EditedFieldValue").Focus(NavigationMethod.Tab);
        WindowInput.Type(shell.Window, "value");

        var add = shell.Named<Button>("AddEditedField");
        WindowInput.Reveal(shell.Window, add);
        shell.Settle();
        IPointer? pointer = null;
        shell.Window.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Tunnel);
        var at = add.TranslatePoint(new Point(add.Bounds.Width / 2, add.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseMove(at);
        shell.Window.MouseDown(at, MouseButton.Left);
        shell.Settle();
        Assert.True(add.IsKeyboardFocusWithin, "the press left the keyboard in the row");
        Assert.False(unnamed.HasNameProblem, "the line came while the button was down");

        pointer!.Capture(null);
        shell.Settle();
        Assert.True(unnamed.HasNameProblem, "the missing name stayed unsaid once the pointer was lost");

        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        var secret = detail.EditedFields[^1];
        Assert.NotSame(unnamed, secret);
        Assert.True(In(shell, secret, "EditedFieldName").IsKeyboardFocusWithin);
        WindowInput.Type(shell.Window, "Live key");
        shell.Settle();
        Assert.True(In(shell, secret, "EditedFieldStartsHidden").IsEffectivelyVisible, "the row doesn't say it starts hidden");
    });

    private static EntryDetailViewModel Edit(RenderedShell shell)
    {
        var detail = shell.OpenPane();
        detail.EditCommand.Press();
        shell.Settle();
        return detail;
    }

    private static Control In(RenderedShell shell, EditedFieldRow row, string name) =>
        shell.Window.GetVisualDescendants().OfType<Control>().Single(control => control.Name == name && ReferenceEquals(control.DataContext, row));
}
