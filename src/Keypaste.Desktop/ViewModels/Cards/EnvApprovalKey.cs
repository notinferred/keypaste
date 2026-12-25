
namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One variable of the set: its name, and the item its value lives in.</summary>
internal sealed record EnvApprovalKey(string Key, string Entry)
{
    /// <summary>What pointing at its chip says: the whole name and where its value comes from.</summary>
    internal string Tip => Entry.Length > 0 ? $"{Key} from {Entry}" : Key;
}
