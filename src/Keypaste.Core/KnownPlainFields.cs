namespace Keypaste.Core;

/// <summary>
/// The plain fields of <see cref="KindFieldNames"/>' set, which templates and importers write for values that are not secret,
/// such as a database's Host or a card's Expiration date: the app shows one in the clear and a placeholder fills in from one,
/// while it is unprotected.
/// </summary>
/// <remarks>
/// Only these names, spelled exactly: KeePass items often keep a secret in an unprotected field, so any other unprotected
/// field is masked and released as a protected one is. Protecting one of these fields makes it secret again, but
/// for a project's value, which keypaste protects itself and an address built in the same item still reads (<see cref="FillsIn"/>). A name only one
/// kind's set holds, such as a card's Brand or an identity's Company, is plain only on an item of that kind, so a project's
/// variable of that name stays secret.
/// </remarks>
public static class KnownPlainFields
{
    private static readonly HashSet<string> _anyKind = new(StringComparer.Ordinal)
    {
        IndexedEntry.HostField,
        DatabaseEngines.PortField,
        DatabaseEngines.DatabaseField,
        DatabaseEngines.EngineField,
        DatabaseEngines.SslModeField,
        KindFieldNames.Access,
        KindFieldNames.NetworkName,
        KindFieldNames.CardholderName,
        KindFieldNames.ExpirationDate,
        KindFieldNames.PublicKey,
        KindFieldNames.FirstName,
        KindFieldNames.LastName,
        KindFieldNames.Email,
        KindFieldNames.Phone,
        KindFieldNames.Address,
    };

    private static readonly Dictionary<ItemKind, HashSet<string>> _ofKind = new()
    {
        [ItemKind.Card] = new(StringComparer.Ordinal) { KindFieldNames.Brand },
        [ItemKind.Identity] = new(StringComparer.Ordinal)
        {
            KindFieldNames.NameTitle,
            KindFieldNames.MiddleName,
            KindFieldNames.Company,
            KindFieldNames.City,
            KindFieldNames.State,
            KindFieldNames.PostalCode,
            KindFieldNames.Country,
        },
        [ItemKind.SshKey] = new(StringComparer.Ordinal) { KindFieldNames.Fingerprint, KindFieldNames.KeyType },
    };

    /// <summary>Whether a field of this name, unprotected on an item of this kind, holds a value that is not secret.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="isProtected">Whether the item protects it.</param>
    /// <param name="kind">The item's kind.</param>
    /// <returns><see langword="true"/> for one of the names, spelled exactly, on an unprotected field of an item its set belongs to.</returns>
    public static bool IsPlain(string name, bool isProtected, ItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(name);

        return !isProtected && (_anyKind.Contains(name) || (_ofKind.TryGetValue(kind, out var names) && names.Contains(name)));
    }

    /// <summary>Whether a placeholder in a value of the same item fills in from a field of this name.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="isProtected">Whether the item protects it, which refuses it: the person or another app made it secret.</param>
    /// <param name="isProjectValue">Whether it is a value of a project, which keypaste protects itself, so it stays part of the address built from it.</param>
    /// <param name="kind">The item's kind.</param>
    /// <returns><see langword="true"/> for one of the names, unprotected or a project's value.</returns>
    internal static bool FillsIn(string name, bool isProtected, bool isProjectValue, ItemKind kind) => IsPlain(name, isProtected && (!isProjectValue || name.Length > 0), kind);

    /// <summary>Whether some kind's set keeps a field of this name plain.</summary>
    internal static bool IsPlainOnSomeKind(string name) => _anyKind.Contains(name) || _ofKind.Values.Any(names => names.Contains(name));
}
