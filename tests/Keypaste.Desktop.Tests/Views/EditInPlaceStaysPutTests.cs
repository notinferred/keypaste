using Avalonia;
using Avalonia.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// Editing a field in place moves nothing around it: the editor takes the height of what it replaces, so the rows under the title or a field
/// stay where they were, and a person's eye and pointer stay on what they were reading.
/// </summary>
[Trait("Level", "UI")]
public sealed class EditInPlaceStaysPutTests
{
    public static TheoryData<string> Parts => [ItemParts.Title, ItemParts.Username, ItemParts.Password, ItemParts.Url, ItemParts.Field("API_TOKEN")];

    [Theory]
    [MemberData(nameof(Parts))]
    public Task Editing_a_part_leaves_the_rows_under_it_where_they_were(string part) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-stays-put-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        var under = shell.Named<StackPanel>("CustomFieldList");
        var notes = shell.Named<Control>("NotesRow");
        var before = (Top(under, shell), Top(notes, shell));

        entries.Detail!.EditPartCommand.Press(part);
        RenderedShell.Drain();
        Assert.Equal(part, entries.Detail.EditingPart);

        Assert.Equal(before, (Top(under, shell), Top(notes, shell)));
    });

    private static double Top(Visual control, RenderedShell shell) => control.TranslatePoint(default, shell.Window)!.Value.Y;
}
