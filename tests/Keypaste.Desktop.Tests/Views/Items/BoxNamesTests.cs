using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>What a screen reader says each box is, with no more to go by than the box Tab reached: its field's name, and never its value.</summary>
[Trait("Level", "UI")]
public sealed class BoxNamesTests
{
    private const string _value = "SENTINEL-VALUE-3b7e";

    public static TheoryData<string> Types => [.. FieldTypeChoice.All.Select(choice => choice.Type.ToString()), nameof(FieldType.PrivateKey)];

    public static TheoryData<string> Kinds => [.. Enum.GetNames<ItemTemplate>()];

    /// <summary>The value's boxes in one row that take the keyboard, its name's box left out.</summary>
    private static List<Control> Boxes(Visual row) =>
        [.. row.GetVisualDescendants().OfType<Control>().Where(part => part is (TextBox or SecretEditor or CheckBox or ComboBox) and { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } && !part.Classes.Contains("field-name"))];

    private static string? Said(Control box) => ControlAutomationPeer.CreatePeerForElement(box).GetName();

    private static FieldRow RowOf(RenderedShell shell, object field) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, field));

    [Theory]
    [MemberData(nameof(Types))]
    public Task In_Edit_a_value_s_box_is_called_by_its_field_s_name_as_it_is_typed(string type) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-names-edit-", vault => vault.AddEntry(new VaultEntry { Title = "box" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();
        entries.Detail!.EditCommand.Press();
        entries.Detail.BeginAddFieldCommand.Press();
        shell.Settle();
        var field = entries.Detail.EditedFields.Single();
        field.TypeChoice = FieldTypeChoice.Of(Enum.Parse<FieldType>(type));

        Follows(shell, field, name => field.Name = name, "new field");
    });

    [Theory]
    [MemberData(nameof(Types))]
    public Task In_New_item_a_value_s_box_is_called_by_its_field_s_name_as_it_is_typed(string type) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-names-new-");
        var form = NewItem(shell, ItemTemplate.Login);
        form.AddFieldCommand.Press();
        shell.Settle();
        var field = form.AddedCustomFields.Single();
        field.TypeChoice = FieldTypeChoice.Of(Enum.Parse<FieldType>(type));

        Follows(shell, field, name => field.Name = name, field.Kind);
    });

    private static void Follows(RenderedShell shell, object field, Action<string> rename, string unnamed)
    {
        shell.Settle();
        Assert.Equal(unnamed, Assert.Single(Boxes(RowOf(shell, field)).Select(Said).Distinct()));

        foreach (var name in new[] { "Region", "Region 2" })
        {
            rename(name);
            shell.Settle();
            var box = Assert.Single(Boxes(RowOf(shell, field)));
            Assert.Equal(name, Said(box));

            if (box is not CheckBox && box.FindAncestorOfType<CalendarDatePicker>() is null)
            {
                box.Focus();
                WindowInput.Type(shell.Window, _value);
                Assert.DoesNotContain(_value, Said(Boxes(RowOf(shell, field)).Single()), StringComparison.Ordinal);
            }
        }

        rename(string.Empty);
        shell.Settle();
        Assert.All(Boxes(RowOf(shell, field)), box => Assert.False(string.IsNullOrWhiteSpace(Said(box))));
    }

    /// <summary>In each kind of new item no two boxes are called the same, and each says its row's name.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public Task Every_kind_of_new_item_tells_its_boxes_apart(string kind) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-names-kinds-");
        NewItem(shell, Enum.Parse<ItemTemplate>(kind));
        var rows = shell.Named<Control>("NewItemRows").GetVisualDescendants().OfType<FieldRow>().Where(row => row.IsEffectivelyVisible && Boxes(row).Count > 0).ToList();
        List<string?> said = [];

        foreach (var row in rows)
        {
            var name = Assert.Single(Boxes(row).Select(Said).Distinct());
            Assert.Equal(row.Label, name);
            said.Add(name);
        }

        Assert.Equal(said.Count, said.Distinct().Count());
    });

    /// <summary>In Edit an item's own boxes say their rows' names too, User for a server or a database.</summary>
    [Theory]
    [InlineData(ItemKind.Login, "Username")]
    [InlineData(ItemKind.Server, "User")]
    [InlineData(ItemKind.Database, "User")]
    public Task Edit_calls_an_item_s_own_boxes_by_their_rows_names(ItemKind kind, string user) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-names-own-", vault => vault.CreateEntry(new VaultEntry { Title = "box", Username = "ops", Password = _value, Url = "https://box.example", Notes = "Ask Sam.", Kind = kind }, [], []));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();
        entries.Detail!.EditCommand.Press();
        shell.Settle();
        var rows = shell.Named<Control>("ItemFields").GetVisualDescendants().OfType<FieldRow>().Where(row => row.IsEffectivelyVisible && Boxes(row).Count > 0).ToList();
        Assert.Contains(user, rows.Select(row => row.Label));
        Assert.All(rows, row => Assert.All(Boxes(row), box => Assert.Equal(row.Label, Said(box))));
        Assert.Equal(rows.Count, rows.Select(row => row.Label).Distinct().Count());
    });

    [Fact]
    public Task A_project_variable_s_new_value_says_whose_it_is() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-names-variable-");
        var said = Said(((MaskedInput)shell.OpenField("ReplacementEnvValue")).Editor!);
        Assert.Matches("^New value of [A-Z_]+$", said);
    });

    private static NewItemViewModel NewItem(RenderedShell shell, ItemTemplate kind)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddOfKindCommand.Press(kind);
        shell.Settle();
        return entries.NewItem!;
    }
}
