namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>The list's row for the item being made in place, chosen while its form is open (final 1105, A18): "New login" with its kind's icon.</summary>
/// <param name="Title">What the row says, the kind it makes.</param>
/// <param name="Icon">Its kind's icon.</param>
internal sealed record NewItemRow(string Title, string Icon)
{
    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    /// <returns>What the row says.</returns>
    public override string ToString() => Title;
}
