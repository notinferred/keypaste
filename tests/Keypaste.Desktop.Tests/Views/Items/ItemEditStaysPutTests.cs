using Avalonia;
using Avalonia.Controls;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// Opening Edit moves nothing above the notes: each row's editor takes the height of what it replaces, so the header and the rows down to
/// the notes stay where they were, and a person's eye stays on what they were reading.
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemEditStaysPutTests
{
    public static TheoryData<string> Rows => ["UsernameRow", "PasswordRow", "UrlRow", "NotesRow"];

    [Theory]
    [MemberData(nameof(Rows))]
    public Task Opening_Edit_leaves_the_row_where_it_was(string row) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-stays-put-", vault =>
            vault.UpdateEntry(vault.Find(new EntryName(string.Empty, "github"))! with { Notes = "A note" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(found => found.Title == "github");
        RenderedShell.Drain();
        var shown = shell.Named<Control>(row);
        var before = Top(shown, shell);

        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        Assert.True(entries.Detail.IsEditing);

        Assert.Equal(before, Top(shown, shell));
    });

    private static double Top(Visual control, RenderedShell shell) => control.TranslatePoint(default, shell.Window)!.Value.Y;
}
