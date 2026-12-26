namespace Keypaste.Core.Agents;

/// <summary>Fields of one item that a change of its kind moves from one fixed type to another, since a card's and an identity's own fields have fixed types.</summary>
/// <param name="From">The type that decides them now.</param>
/// <param name="To">The type the new kind gives them.</param>
/// <param name="Fields">The fields' names, in the item's order.</param>
public sealed record TypeMove(FieldType From, FieldType To, IReadOnlyList<string> Fields)
{
    /// <summary>The fields a change to <paramref name="to"/> moves between types.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <param name="to">The kind it is changed to.</param>
    /// <returns>Each move once, its fields named, empty when no field changes type or no item answers to the name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public static IReadOnlyList<TypeMove> Of(Vault vault, EntryName name, ItemKind to)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(name);

        return vault.Find(name) is not { } entry
            ? []
            :
            [
                .. (vault.Fields(name) ?? [])
                    .Select(field => (field.Name, From: FieldTypes.OfCustom(field.Name, entry.Kind, field.Type, field.IsProtected), To: FieldTypes.OfCustom(field.Name, to, field.Type, field.IsProtected)))
                    .Where(moved => moved.From != moved.To)
                    .GroupBy(moved => (moved.From, moved.To))
                    .Select(moved => new TypeMove(moved.Key.From, moved.Key.To, [.. moved.Select(field => field.Name)])),
            ];
    }
}
