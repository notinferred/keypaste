using Keypaste.Core.Agents;

namespace Keypaste.Desktop.Session;

/// <summary>What the open vault holds, by name and never by value, for the person to pick from.</summary>
/// <param name="Name">The vault's name.</param>
/// <param name="Projects">Its projects.</param>
/// <param name="Folders">Its folders.</param>
/// <param name="Items">Its items.</param>
internal sealed record VaultHoldings(string Name, IReadOnlyList<HeldPlace> Projects, IReadOnlyList<HeldPlace> Folders, IReadOnlyList<HeldItem> Items)
{
    /// <summary>How many items a choice shows now.</summary>
    /// <param name="seen">What is ticked.</param>
    /// <returns>The count, each item once.</returns>
    internal int Shown(SeenChoice seen) => Items.Count(item =>
        seen.Kind == SeenKind.All
        || (seen.AllProjects && item.Projects.Count > 0)
        || item.Projects.Any(seen.Projects.Contains)
        || item.Folders.Any(seen.Folders.Contains)
        || seen.Items.Contains(item.Id));
}

/// <summary>A project or a folder.</summary>
/// <param name="Id">A project's ID, or a folder's UUID as hex.</param>
/// <param name="Name">Its name.</param>
internal sealed record HeldPlace(string Id, string Name)
{
    /// <summary>The folders a folder is in, by their UUIDs.</summary>
    internal IReadOnlyList<string> Around { get; init; } = [];
}

/// <summary>An item.</summary>
/// <param name="Id">Its UUID as hex.</param>
/// <param name="Title">Its title.</param>
/// <param name="Icon">The icon of what it holds.</param>
internal sealed record HeldItem(string Id, string Title, string Icon)
{
    /// <summary>Whether its title is a name in code, drawn in the monospace.</summary>
    internal bool IsName { get; init; }

    /// <summary>The UUID of the folder it is in, those around it included, the innermost first; empty for an item in none.</summary>
    internal IReadOnlyList<string> Folders { get; init; } = [];

    /// <summary>The IDs of the projects it is used in.</summary>
    internal IReadOnlyList<string> Projects { get; init; } = [];
}
