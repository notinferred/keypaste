namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One key of a .env in the import check.</summary>
/// <param name="Name">The key, fit to show.</param>
/// <param name="Icon">Its icon.</param>
/// <param name="Value">What the file has.</param>
/// <param name="Before">What it replaces, or null when it replaces nothing.</param>
/// <param name="Replaces">"Replaces dev", or null.</param>
internal sealed record ImportLine(string Name, string Icon, TableValue Value, TableValue? Before, string? Replaces)
{
    internal bool IsReplacing => Replaces is not null;
}
