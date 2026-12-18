namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>The parts of an item that are edited in place, one at a time, as the key <see cref="EntryDetailViewModel.EditingPart"/> holds.</summary>
internal static class ItemParts
{
    internal const string Title = "title";
    internal const string Username = "username";
    internal const string Password = "password";
    internal const string Url = "url";
    internal const string Notes = "notes";
    internal const string Expires = "expires";
    internal const string Tags = "tags";

    /// <summary>A field the person adds with Add field.</summary>
    internal const string NewField = "field:";

    /// <summary>One of the item's own fields, by its name.</summary>
    internal static string Field(string name) => NewField + name;
}
