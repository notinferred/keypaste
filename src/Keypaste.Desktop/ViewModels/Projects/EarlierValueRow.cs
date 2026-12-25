namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One earlier value as its list shows it.</summary>
/// <param name="Value">The value, or dots.</param>
/// <param name="When">When it was replaced.</param>
/// <param name="Use">Puts it back, unsaved.</param>
internal sealed record EarlierValueRow(TableValue Value, string When, RelayCommand Use)
{
    internal string UseLabel => Resources.UseText.UseValueFrom(When);
}
