namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One key changed by hand: keypaste's value beside the file's.</summary>
/// <param name="Name">The key, fit to show.</param>
/// <param name="Icon">Its icon.</param>
/// <param name="Ours">What keypaste has.</param>
/// <param name="Theirs">What the file has.</param>
internal sealed record HandEditRow(string Name, string Icon, TableValue Ours, TableValue Theirs);
