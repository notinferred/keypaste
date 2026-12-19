
namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One field of a linked set as the card lists it: the field, and the item it is in by its title.</summary>
/// <param name="Field">The field's name.</param>
/// <param name="Item">The item's title.</param>
internal sealed record LinkedFieldRow(string Field, string Item);
