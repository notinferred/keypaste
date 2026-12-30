namespace Keypaste.Core.Projects;

/// <summary>A cell a change is about, with what it held when the change was made.</summary>
/// <param name="Key">The key.</param>
/// <param name="Environment">The environment.</param>
/// <param name="Version">What it held.</param>
public sealed record ProjectHeld(string Key, string Environment, ProjectCellVersion Version);
