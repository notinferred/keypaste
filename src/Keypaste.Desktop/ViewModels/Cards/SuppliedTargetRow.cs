
namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One place an agent's value may go, as the card's picker shows it.</summary>
/// <param name="Index">Its place in the prompt's list, which the answer names.</param>
/// <param name="Text">What the picker says: Save in new item Stripe, or Save in an existing item.</param>
/// <param name="Title">The item's title, which the rotation line and the consequence name.</param>
/// <param name="Replaces">Whether saving there replaces a value it holds.</param>
/// <param name="Changed">When the value it replaces last changed and by whom where known, in keypaste's words; empty otherwise.</param>
internal sealed record SuppliedTargetRow(int Index, string Text, string Title, bool Replaces, string Changed)
{
    /// <inheritdoc/>
    public override string ToString() => Text;
}
