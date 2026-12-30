namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A row of what deleting a project or removing a stage takes: its icon, what it is and what happens to it.</summary>
/// <param name="Icon">The row's icon.</param>
/// <param name="Name">What it is.</param>
/// <param name="Amount">How much of it there is, or what happens to it.</param>
internal sealed record ProjectRemovalRow(string Icon, string Name, string Amount)
{
    /// <summary>Whether the name is one the vault or the disk holds, drawn in the monospace, rather than words.</summary>
    internal bool IsName { get; init; } = true;

    /// <summary>Whether the name is a folder's path, which keeps its end when it is too long.</summary>
    internal bool IsPath { get; init; }

    /// <summary>What it means for it, in a line under it, or null.</summary>
    internal string? Detail { get; init; }

    internal bool HasDetail => Detail is not null;

    /// <summary>The whole path, shown when it is pointed at.</summary>
    internal string? Tip => IsPath ? Name : null;
}
