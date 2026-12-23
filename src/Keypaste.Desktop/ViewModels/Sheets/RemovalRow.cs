namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>One line of what an uninstall removes, keeps or left: its icon, its words and, where it has one, its path at the line's end or why it is still there.</summary>
/// <param name="Icon">The icon.</param>
/// <param name="Text">What it is, in the person's words.</param>
/// <param name="Place">Its path, or null.</param>
/// <param name="Reason">Why it is still there, or null.</param>
/// <param name="Rest">What a line that counts several things stands for, or null.</param>
/// <param name="Typed">The part of the words a person types, set in the machine font, or null.</param>
internal sealed record RemovalRow(string Icon, string Text, string? Place = null, string? Reason = null, string? Rest = null, string? Typed = null)
{
    internal bool HasPlace => Place is not null;

    internal bool HasReason => Reason is not null;

    internal bool IsRest => Icon == "ellipsis";
}
