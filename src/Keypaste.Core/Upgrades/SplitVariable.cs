using Keypaste.Core.Projects;

namespace Keypaste.Core.Upgrades;

/// <summary>One variable the vault upgrade moved from a home item to an item of its own.</summary>
/// <param name="Home">The home item, with its UUID.</param>
/// <param name="Field">The variable's field on the home item, which is its name.</param>
/// <param name="Own">Its own item, with its UUID.</param>
internal sealed record SplitVariable(EntryName Home, string Field, EntryName Own)
{
    /// <summary>The split items' namespace: the version 5 UUID of <c>https://keypaste.com/kdbx/split-variable/1</c> in RFC 9562's URL namespace.</summary>
    private static readonly Guid _namespace = new("2c09bfda-3c83-5bbc-8714-2e01f00ddb6c");

    /// <summary>The variable's field on its own item, which differs from <see cref="Field"/> once the person renames it there.</summary>
    internal string OwnField { get; init; } = Field;

    /// <summary>
    /// The UUID of a variable's own item: the version 5 UUID, in the split items' own namespace, of the home item's UUID as 32 lower-case
    /// hex digits, a slash and the variable's name, so every copy of the vault makes the same item, wherever the home item is and whatever it is called.
    /// </summary>
    /// <param name="home">The home item's UUID.</param>
    /// <param name="variable">The variable's name.</param>
    /// <returns>The UUID, whose 16 bytes in RFC 9562's order are the item's KeePass UUID.</returns>
    /// <remarks>Vaults hold items made by it, so it never changes: another formula would make each item a second time.</remarks>
    internal static Guid IdOf(Guid home, string variable) => Agents.AcafIds.NameBased(_namespace, $"{home:N}/{variable}");

    /// <summary>Whether a whole-value reference named this variable on its home item, by the item's UUID or its name.</summary>
    internal bool Moves(ReferenceTarget target) =>
        string.Equals(target.Field, Field, StringComparison.Ordinal)
        && (target.Item is { } item ? string.Equals(item, Home.Uuid, StringComparison.OrdinalIgnoreCase) : target.Name == new EntryName(Home.GroupPath, Home.Title));

    /// <summary>Whether a project record's variable named this variable on its home item.</summary>
    internal bool Moves(ProjectVariableId variable) =>
        string.Equals(variable.Item, Home.Uuid, StringComparison.OrdinalIgnoreCase) && string.Equals(variable.Field, Field, StringComparison.Ordinal);
}

/// <summary>What splitting a vault's home items did.</summary>
/// <param name="Moved">Each variable that left a home item for its own, or whose own item took a later value from a home item already split.</param>
/// <param name="Settled">Each variable a home item already split still holds, whose own item needed nothing.</param>
/// <param name="Retired">How many home items went to the Trash or out of their stages.</param>
/// <param name="InTrash">Each item in the Trash that took a later value.</param>
internal sealed record HomeItemSplit(IReadOnlyList<SplitVariable> Moved, IReadOnlyList<SplitVariable> Settled, int Retired, IReadOnlyList<EntryName> InTrash)
{
    /// <summary>How many variables a person had removed before had their deletion recorded.</summary>
    internal int Removed { get; init; }

    /// <summary>How many variables are on two items now, since nothing tells which value is the later one.</summary>
    internal int Asked { get; init; }
}
