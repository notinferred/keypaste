namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// One item an agent may use until the vault locks, as its page's Access right now lists it (A50): the item, and the value it last used
/// from it and when, or that it hasn't used one yet. Never a value.
/// </summary>
/// <param name="Item">The item, as the vault names it.</param>
/// <param name="Used">The field it last used, or empty when it hasn't used the item yet.</param>
/// <param name="When">How long ago it used it, or empty.</param>
internal sealed record AccessNowRow(string Item, string Used, string When)
{
    /// <summary>Whether the agent has used the item since it was allowed.</summary>
    internal bool IsUsed => Used.Length > 0;
}
