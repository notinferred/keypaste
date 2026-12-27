namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One value's change: the environment, what it holds and what it will hold.</summary>
/// <param name="Environment">The environment.</param>
/// <param name="Before">What the vault holds.</param>
/// <param name="After">What it will hold.</param>
internal sealed record TableChangeLine(string Environment, TableValue Before, TableValue After);
