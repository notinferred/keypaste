namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One of the two values an item's mark takes in Details, Security's checks or Browser fill, as its choice lists it and its row shows it.</summary>
/// <param name="Marked">Whether choosing it sets the mark: the item left out of Security's checks, or hidden from browser fill.</param>
/// <param name="Words">What the choice says in its list.</param>
/// <param name="Value">What the row shows while it is in force.</param>
/// <param name="Icon">The icon before the row's value while it is in force, or null.</param>
internal sealed record ItemMarkChoice(bool Marked, string Words, string Value, string? Icon)
{
    internal bool HasIcon => Icon is not null;
}
