using Keypaste.Core.Projects;

namespace Keypaste.Core.Upgrades;

/// <summary>One variable the vault upgrade moved from a home item to an item of its own.</summary>
/// <param name="Home">The home item, with its UUID.</param>
/// <param name="Field">The variable's field, which is its name, on both items.</param>
/// <param name="Own">Its own item, with its UUID.</param>
internal sealed record SplitVariable(EntryName Home, string Field, EntryName Own)
{
    /// <summary>Whether a whole-value reference named this variable on its home item, by the item's UUID or its name.</summary>
    internal bool Moves(ReferenceTarget target) =>
        string.Equals(target.Field, Field, StringComparison.Ordinal)
        && (target.Item is { } item ? string.Equals(item, Home.Uuid, StringComparison.OrdinalIgnoreCase) : target.Name == new EntryName(Home.GroupPath, Home.Title));

    /// <summary>Whether a project record's variable named this variable on its home item.</summary>
    internal bool Moves(ProjectVariableId variable) =>
        string.Equals(variable.Item, Home.Uuid, StringComparison.OrdinalIgnoreCase) && string.Equals(variable.Field, Field, StringComparison.Ordinal);
}
