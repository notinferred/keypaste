namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>One folder on the migration summary: the folder, what its row ends with, and a line under it, or none.</summary>
/// <param name="Folder">The folder, the home folder as <c>~</c>.</param>
/// <param name="End">The project or the reason, at the row's end.</param>
/// <param name="Helper">What to do next, under the folder, or null.</param>
/// <param name="Machine">The command in <paramref name="Helper"/>, set in the monospace, or null.</param>
internal sealed record MigrationSummaryRow(string Folder, string End, string? Helper, string? Machine = null)
{
    internal bool HasHelper => Helper is not null;
}
