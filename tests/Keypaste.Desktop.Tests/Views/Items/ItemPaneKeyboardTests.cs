using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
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
        Detail(shell).EditPartCommand.Press(ItemParts.Field("API_TOKEN"));
        RenderedShell.Drain();

        var edited = shell.Window.GetVisualDescendants().OfType<Control>()
            .First(row => row.Name == "EditedField" && row.IsEffectivelyVisible && row.DataContext is EditedFieldRow { OpenedName: "API_TOKEN" });
        Control In(string name) => edited.GetVisualDescendants().OfType<Control>().Single(control => control.Name == name);

        Assert.Equal(Resources.Strings.FieldTypeOfValue.Replace("{0}", "API_TOKEN", StringComparison.Ordinal), Spoken(In("EditedFieldType")));
        Assert.Equal(Resources.Strings.MoreForValue.Replace("{0}", "API_TOKEN", StringComparison.Ordinal), Spoken(In("EditedFieldMenu")));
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
