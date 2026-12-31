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
}

/// <summary>Variables the vault upgrade moved, found by the item and field that a reference or a project record names. For one listed twice the first counts.</summary>
internal sealed class SplitVariables
{
    private readonly Dictionary<string, Dictionary<string, SplitVariable>> _byItem = new(StringComparer.OrdinalIgnoreCase);

    internal SplitVariables(IEnumerable<SplitVariable> variables)
    {
        foreach (SplitVariable variable in variables)
        {
            if (!_byItem.TryGetValue(variable.Home.Uuid!, out var byField))
            {
                _byItem[variable.Home.Uuid!] = byField = new(StringComparer.Ordinal);
            }

            byField.TryAdd(variable.Field, variable);
        }
    }

    internal bool IsEmpty => _byItem.Count == 0;

    /// <summary>The variable that was on this field of a home item, or null.</summary>
    /// <param name="item">The item's UUID, as hex in either case.</param>
    /// <param name="field">The field.</param>
    internal SplitVariable? Find(string item, string field) => _byItem.GetValueOrDefault(item)?.GetValueOrDefault(field);
}

/// <summary>What splitting a vault's home items did.</summary>
/// <param name="Moved">Each variable that left a home item for its own.</param>
/// <param name="Settled">Each variable a home item already split still names, with the item it is on now.</param>
/// <param name="Retired">How many home items went to the Trash or out of their stages.</param>
/// <param name="Recorded">How many records of what a home item holds, or of a value of it that waits for the person, were written or removed.</param>
internal sealed record HomeItemSplit(IReadOnlyList<SplitVariable> Moved, IReadOnlyList<SplitVariable> Settled, int Retired, int Recorded);
