namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One value a cell can take, as its list shows it.</summary>
/// <param name="Value">The value, or dots.</param>
/// <param name="From">When it was replaced, or the item that holds it.</param>
/// <param name="Use">Puts it in the cell, unsaved.</param>
internal sealed record ValueChoiceRow(TableValue Value, string From, RelayCommand Use)
{
    internal string UseLabel => Resources.UseText.UseValueFrom(From);
}
