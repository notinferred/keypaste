namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One key of a .env in the import check.</summary>
/// <param name="Name">The key, fit to show.</param>
/// <param name="Icon">Its icon.</param>
/// <param name="Value">What the file has.</param>
/// <param name="Before">What it replaces, or null when it replaces nothing.</param>
/// <param name="Replaces">"Replaces dev", or null.</param>
/// <param name="Cut">What is said where the value was cut at a #, or null.</param>
internal sealed record ImportLine(string Name, string Icon, TableValue Value, TableValue? Before, string? Replaces, ImportCut? Cut)
{
    internal bool IsReplacing => Replaces is not null;

    internal bool IsCut => Cut is not null;

    internal bool HasSecondLine => IsReplacing || IsCut;
}
