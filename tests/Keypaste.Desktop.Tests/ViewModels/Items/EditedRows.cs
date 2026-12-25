using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>Finds a field's editor in an item's open Edit, by the name the field had when Edit opened.</summary>
internal static class EditedRows
{
    internal static EditedFieldRow EditorOf(this EntryDetailViewModel detail, string field)
    {
        Assert.True(detail.IsEditing, "the item is not in Edit");
        return detail.AllEditedFields.Single(row => row.OpenedName == field || (row.IsTemplate && row.Preset?.Name == field));
    }
}
