using System.Globalization;

namespace Keypaste.Core;

/// <summary>
/// The English field names each kind's items keep, which every template and importer writes, so an item reads the same
/// in any KeePass app whichever manager it came from. A server's and database's own names are <see cref="IndexedEntry.HostField"/>
/// and <see cref="DatabaseEngines"/>'s.
/// </summary>
/// <remarks>
/// An item written before these names keeps its own: the file is never restructured unasked, so its fields show under
/// the names they have.
/// </remarks>
public static class KindFieldNames
{
    /// <summary>A card's name as printed on it.</summary>
    public const string CardholderName = "Cardholder name";

    /// <summary>A card's network, such as Visa.</summary>
    public const string Brand = "Brand";

    /// <summary>A card's number, protected.</summary>
    public const string Number = "Number";

    /// <summary>A card's expiry as <c>MM/YY</c>, which <see cref="CardExpiry"/> writes.</summary>
    public const string ExpirationDate = "Expiration date";

    /// <summary>A card's security code, protected.</summary>
    public const string SecurityCode = "Security code";

    /// <summary>A card's PIN, protected.</summary>
    public const string Pin = "PIN";

    /// <summary>An identity's title, such as Dr; not <c>Title</c>, which is KeePass's standard field for the item's name.</summary>
    public const string NameTitle = "Name title";

    /// <summary>An identity's given name.</summary>
    public const string FirstName = "First name";

    /// <summary>An identity's middle name or initial.</summary>
    public const string MiddleName = "Middle name";

    /// <summary>An identity's family name.</summary>
    public const string LastName = "Last name";

    /// <summary>An identity's company.</summary>
    public const string Company = "Company";

    /// <summary>An identity's email address.</summary>
    public const string Email = "Email";

    /// <summary>An identity's phone number.</summary>
    public const string Phone = "Phone";

    /// <summary>An identity's street address, one line each.</summary>
    public const string Address = "Address";

    /// <summary>An identity's city or town.</summary>
    public const string City = "City";

    /// <summary>An identity's state, province or county.</summary>
    public const string State = "State";

    /// <summary>An identity's postal or ZIP code.</summary>
    public const string PostalCode = "Postal code";

    /// <summary>An identity's country.</summary>
    public const string Country = "Country";

    /// <summary>An SSH key's private key, protected.</summary>
    public const string PrivateKey = "Private key";

    /// <summary>An SSH key's public key.</summary>
    public const string PublicKey = "Public key";

    /// <summary>An SSH key's fingerprint.</summary>
    public const string Fingerprint = "Fingerprint";

    /// <summary>An SSH key's algorithm, such as ed25519.</summary>
    public const string KeyType = "Key type";

    /// <summary>A Wi-Fi network's name, its SSID.</summary>
    public const string NetworkName = "Network name";

    /// <summary>The rest of a database's connection string, which can carry a password, so it is kept protected.</summary>
    public const string Options = "Options";

    /// <summary>What a database user may do there, in the person's words.</summary>
    public const string Access = "Access";

    /// <summary>Whether a kind's own field holds text of several lines, which its row draws as a note.</summary>
    /// <param name="kind">The item's kind.</param>
    /// <param name="field">The field's name, spelled exactly as here.</param>
    /// <returns><see langword="true"/> for an identity's address and a database's access.</returns>
    public static bool HoldsLines(ItemKind kind, string field) =>
        (kind, field) is (ItemKind.Identity, Address) or (ItemKind.Database, Access);

    /// <summary>A card's expiry as <see cref="ExpirationDate"/> holds it, <c>MM/YY</c>, from a month and a year of two digits or of this century.</summary>
    /// <param name="month">The month, 1 to 12, with or without a leading zero.</param>
    /// <param name="year">The year, as two digits or four from 2000 to 2099.</param>
    /// <returns>The expiry, or null when either part is not one, so the caller keeps them as they were and loses nothing.</returns>
    public static string? CardExpiry(string month, string year)
    {
        ArgumentNullException.ThrowIfNull(month);
        ArgumentNullException.ThrowIfNull(year);

        month = month.Trim();
        year = year.Trim();

        if (month.Length is < 1 or > 2 || !int.TryParse(month, NumberStyles.None, CultureInfo.InvariantCulture, out var monthNumber) || monthNumber is < 1 or > 12)
        {
            return null;
        }

        if (!int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out var yearNumber)
            || !(year.Length == 2 || (year.Length == 4 && yearNumber is >= 2000 and <= 2099)))
        {
            return null;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{monthNumber:D2}/{yearNumber % 100:D2}");
    }

    /// <summary>Whether a field of the set is written protected: every name but its plain ones, which <see cref="KnownPlainFields"/> lists.</summary>
    /// <param name="name">A name of the set.</param>
    /// <returns><see langword="true"/> unless the set keeps it plain.</returns>
    public static bool IsProtected(string name) => !KnownPlainFields.IsPlainOnSomeKind(name);
}
