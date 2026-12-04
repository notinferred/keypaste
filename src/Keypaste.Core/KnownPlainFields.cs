namespace Keypaste.Core;

/// <summary>
/// The custom fields keypaste's templates write for values that are not secret, such as a database's Host or a card's
/// Expiration date: the app shows one in the clear and a placeholder fills in from one, while it is unprotected.
/// </summary>
/// <remarks>
/// Only these names, spelled exactly: KeePass items often keep a secret in an unprotected field, so any other unprotected
/// field is masked and released as a protected one is. Protecting one of these fields makes it secret again.
/// </remarks>
public static class KnownPlainFields
{
    private static readonly HashSet<string> _names = new(StringComparer.Ordinal)
    {
        IndexedEntry.HostField,
        DatabaseEngines.PortField,
        DatabaseEngines.DatabaseField,
        DatabaseEngines.EngineField,
        DatabaseEngines.SslModeField,
        "Access",
        "Network name",
        "Cardholder name",
        "Expiration date",
        "Public key",
        "First name",
        "Last name",
        "Email",
        "Phone",
        "Address",
    };

    /// <summary>Whether a field of this name, unprotected, holds a value that is not secret.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="isProtected">Whether the item protects it.</param>
    /// <returns><see langword="true"/> for one of the names, spelled exactly, on an unprotected field.</returns>
    public static bool IsPlain(string name, bool isProtected)
    {
        ArgumentNullException.ThrowIfNull(name);

        return !isProtected && _names.Contains(name);
    }
}
