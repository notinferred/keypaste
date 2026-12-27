namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One key changed by hand: keypaste's value beside the file's.</summary>
/// <param name="Name">The key, fit to show.</param>
/// <param name="Icon">Its icon.</param>
/// <param name="Ours">What keypaste has.</param>
/// <param name="Theirs">What the file has.</param>
/// <param name="Refusal">Why it can't be taken into keypaste, or null.</param>
/// <param name="Note">What else taking it does, or null.</param>
internal sealed record HandEditRow(string Name, string Icon, TableValue Ours, TableValue Theirs, string? Refusal, string? Note)
{
    internal bool IsRefused => Refusal is not null;

    internal bool HasNote => Note is not null;
}
