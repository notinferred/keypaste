
namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One value the vault holds under another name that a value prompt suggests, by item and field, never by value.</summary>
/// <param name="Index">Its place in the prompt's suggestions, which the answer names.</param>
/// <param name="Title">The item's title and the field.</param>
/// <param name="Place">Where the item is.</param>
/// <param name="Note">For a login the request names by its site, which login it is; empty otherwise.</param>
internal sealed record ValueSuggestionRow(int Index, string Title, string Place, string Note)
{
    internal bool HasNote => Note.Length > 0;
}
