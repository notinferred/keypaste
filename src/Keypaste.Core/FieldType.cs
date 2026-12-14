using System.Globalization;
using Keypaste.Core.Agents;
using Keypaste.Core.Upgrades;

namespace Keypaste.Core;

/// <summary>What a field holds, which decides how it shows and edits and how it meets an agent; the value itself stays an ordinary KeePass string or attachment.</summary>
public enum FieldType
{
    /// <summary>A value a person can be shown, on one line.</summary>
    Text = 0,

    /// <summary>A secret such as a password, token or API key, masked until shown.</summary>
    Secret = 1,

    /// <summary>A web address, which opens.</summary>
    Url = 2,

    /// <summary>An email address.</summary>
    Email = 3,

    /// <summary>A calendar date, stored as <c>yyyy-MM-dd</c>.</summary>
    Date = 4,

    /// <summary>Text of several lines, masked until shown.</summary>
    Note = 5,

    /// <summary>An <c>otpauth://totp/</c> URI or a base32 setup key, from which a current code is computed.</summary>
    OneTimeCode = 6,

    /// <summary>A yes or no, stored as <c>true</c> or <c>false</c>.</summary>
    Checkbox = 7,

    /// <summary>A file, kept as the item's KeePass attachment.</summary>
    File = 8,

    /// <summary>A passkey, as KeePassXC keeps one; it has no value to show.</summary>
    Passkey = 9,

    /// <summary>A private key, such as an SSH key.</summary>
    PrivateKey = 10,

    /// <summary>A certificate, such as a TLS certificate; its private key is a separate <see cref="PrivateKey"/> field.</summary>
    Certificate = 11,

    /// <summary>A pointer to another item's field, which gives that field's value under that field's type and rule.</summary>
    Reference = 12,
}

/// <summary>Where a type sits in the type menu.</summary>
public enum FieldMenuGroup
{
    /// <summary>A value the person can be shown, released to agents by default and logged.</summary>
    CanBeShown = 0,

    /// <summary>A value an agent is asked about by default.</summary>
    Asked = 1,

    /// <summary>A value that never leaves as stored by default, or leaves as another field's.</summary>
    Special = 2,
}

/// <summary>What a field's type lets leave keypaste, whatever a rule says; a rule decides whether a release happens.</summary>
public enum ReleaseForm
{
    /// <summary>The value as stored.</summary>
    Value = 0,

    /// <summary>Only the current code computed from the stored setup key.</summary>
    CurrentCode = 1,

    /// <summary>The value is used for the person, such as by signing, and never shown to the party using it.</summary>
    UseUnseen = 2,

    /// <summary>Nothing.</summary>
    Never = 3,
}

/// <summary>Everything a field's type decides, held once for the app, the CLI and the bridge.</summary>
/// <param name="Type">The type.</param>
/// <param name="Token">How the type is stored in an item's field layout.</param>
/// <param name="Group">Where it sits in the type menu.</param>
/// <param name="StartsHidden">Whether its value is masked until the person shows it.</param>
/// <param name="DefaultRule">How an agent's request for it is answered until the person sets a rule.</param>
/// <param name="Release">What a release of it carries.</param>
public sealed record FieldTypeDescriptor(FieldType Type, string Token, FieldMenuGroup Group, bool StartsHidden, CategoryRule DefaultRule, ReleaseForm Release)
{
    /// <summary>
    /// Whether the type holds only while the field keeps the value keypaste typed: true for a type shown in the clear, since
    /// another program may since have put a secret there; a restrictive type holds whatever the value becomes.
    /// </summary>
    public bool IsFingerprinted => Group == FieldMenuGroup.CanBeShown;
}

/// <summary>The field types, how each is stored and shown, and the fixed types of standard fields.</summary>
public static class FieldTypes
{
    private static readonly FieldTypeDescriptor[] _all =
    [
        new(FieldType.Text, "text", FieldMenuGroup.CanBeShown, StartsHidden: false, CategoryRule.Allow, ReleaseForm.Value),
        new(FieldType.Url, "url", FieldMenuGroup.CanBeShown, StartsHidden: false, CategoryRule.Allow, ReleaseForm.Value),
        new(FieldType.Email, "email", FieldMenuGroup.CanBeShown, StartsHidden: false, CategoryRule.Allow, ReleaseForm.Value),
        new(FieldType.Date, "date", FieldMenuGroup.CanBeShown, StartsHidden: false, CategoryRule.Allow, ReleaseForm.Value),
        new(FieldType.Checkbox, "checkbox", FieldMenuGroup.CanBeShown, StartsHidden: false, CategoryRule.Allow, ReleaseForm.Value),
        new(FieldType.Secret, "secret", FieldMenuGroup.Asked, StartsHidden: true, CategoryRule.Ask, ReleaseForm.Value),
        new(FieldType.Note, "note", FieldMenuGroup.Asked, StartsHidden: true, CategoryRule.Ask, ReleaseForm.Value),
        new(FieldType.File, "file", FieldMenuGroup.Asked, StartsHidden: false, CategoryRule.Ask, ReleaseForm.Value),
        new(FieldType.Certificate, "certificate", FieldMenuGroup.Asked, StartsHidden: true, CategoryRule.Ask, ReleaseForm.Value),

        // The current code is asked; the setup key itself leaves only under a rule the person loosens in the app.
        new(FieldType.OneTimeCode, "otp", FieldMenuGroup.Special, StartsHidden: false, CategoryRule.Ask, ReleaseForm.CurrentCode),
        new(FieldType.PrivateKey, "private-key", FieldMenuGroup.Special, StartsHidden: true, CategoryRule.Block, ReleaseForm.Never),
        new(FieldType.Passkey, "passkey", FieldMenuGroup.Special, StartsHidden: false, CategoryRule.Block, ReleaseForm.Never),

        // Its source's type and rule decide what leaves; asked until a request resolves the source.
        new(FieldType.Reference, "reference", FieldMenuGroup.Special, StartsHidden: false, CategoryRule.Ask, ReleaseForm.Value),
    ];

    /// <summary>How a <see cref="FieldType.Date"/> field's value is written.</summary>
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>Every type, in menu order: those that can be shown, then those asked, then the special ones.</summary>
    public static IReadOnlyList<FieldTypeDescriptor> All => _all;

    /// <summary>What a type decides.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Its descriptor.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not a defined type.</exception>
    public static FieldTypeDescriptor Of(FieldType type) =>
        Array.Find(_all, descriptor => descriptor.Type == type)
            ?? throw new ArgumentOutOfRangeException(nameof(type), type, "Not a field type.");

    /// <summary>The token a type is stored as.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Such as <c>text</c> or <c>otp</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not a defined type.</exception>
    public static string Token(FieldType type) => Of(type).Token;

    /// <summary>Reads a stored token, spelled exactly as <see cref="Token"/> writes it.</summary>
    /// <param name="token">The token.</param>
    /// <param name="type">The type it names, when it names one.</param>
    /// <returns>Whether it names a type.</returns>
    public static bool TryParse(string? token, out FieldType type)
    {
        if (Array.Find(_all, descriptor => string.Equals(descriptor.Token, token, StringComparison.Ordinal)) is { } known)
        {
            type = known.Type;
            return true;
        }

        type = default;
        return false;
    }

    /// <summary>The type a stored token gives a field, and whether it still waits for the person's confirmation.</summary>
    /// <param name="token">The token as stored.</param>
    /// <returns>
    /// The type it names; a token keypaste does not know counts as <see cref="FieldType.Secret"/>, guessed, until the person
    /// confirms a type.
    /// </returns>
    internal static (FieldType Type, bool Guessed) Read(string token) =>
        TryParse(token, out FieldType type) || FieldTokenUpgrade.TryRead(token, out type) ? (type, false) : (FieldType.Secret, true);

    /// <summary>How a field shows.</summary>
    /// <param name="field">The field, with the type stored for it.</param>
    /// <param name="kind">The item's kind, whose set may name the field plain.</param>
    /// <returns>
    /// For a protected field, <see cref="FieldType.Secret"/> unless its stored type is a special one, which never shows its
    /// stored value as is, since protection in the file wins over any other type. Otherwise its stored type; with none,
    /// <see cref="FieldType.Text"/> for a <see cref="KnownPlainFields"/> name and <see cref="FieldType.Secret"/> for any
    /// other, because an imported item often keeps a secret in an unprotected field.
    /// </returns>
    public static FieldType ShownAs(EntryField field, ItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(field);

        if (field.IsProtected)
        {
            return field.Type is { } stored && Of(stored).Group == FieldMenuGroup.Special ? stored : FieldType.Secret;
        }

        return field.Type ?? (KnownPlainFields.IsPlain(field.Name, false, kind) ? FieldType.Text : FieldType.Secret);
    }

    /// <summary>The fixed type of one of KeePass's standard fields.</summary>
    /// <param name="field">The standard field's name as KeePass stores it, such as <c>Password</c>.</param>
    /// <returns>Password Secret, UserName Text, URL URL and Notes Note; null for Title and any other name.</returns>
    public static FieldType? OfStandard(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return field switch
        {
            "Password" => FieldType.Secret,
            "UserName" => FieldType.Text,
            "URL" => FieldType.Url,
            "Notes" => FieldType.Note,
            _ => null,
        };
    }

    /// <summary>The fixed type of a card's or an identity's own field.</summary>
    /// <param name="kind">The item's kind.</param>
    /// <param name="field">The field's name, spelled exactly as <see cref="KindFieldNames"/> writes it.</param>
    /// <returns>
    /// A card's number, security code and PIN Secret, its holder and brand Text and its expiry Date; an identity's names,
    /// address and phone Text and its email Email. Null for any other field, whose type is guessed, which makes an
    /// identity's numbers Secret.
    /// </returns>
    public static FieldType? OfKindField(ItemKind kind, string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return kind switch
        {
            ItemKind.Card => field switch
            {
                KindFieldNames.Number or KindFieldNames.SecurityCode or KindFieldNames.Pin => FieldType.Secret,
                KindFieldNames.CardholderName or KindFieldNames.Brand => FieldType.Text,
                KindFieldNames.ExpirationDate => FieldType.Date,
                _ => null,
            },
            ItemKind.Identity => field switch
            {
                KindFieldNames.Email => FieldType.Email,
                KindFieldNames.NameTitle or KindFieldNames.FirstName or KindFieldNames.MiddleName or KindFieldNames.LastName
                    or KindFieldNames.Company or KindFieldNames.Phone or KindFieldNames.Address or KindFieldNames.City
                    or KindFieldNames.State or KindFieldNames.PostalCode or KindFieldNames.Country => FieldType.Text,
                _ => null,
            },
            _ => null,
        };
    }

    /// <summary>Whether a <see cref="FieldType.Checkbox"/> field's value is checked.</summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> for <c>true</c> in any case, around any spaces; anything else is unchecked.</returns>
    public static bool IsChecked(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return value.AsSpan().Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The value a <see cref="FieldType.Checkbox"/> field keeps.</summary>
    /// <param name="isChecked">Whether it is checked.</param>
    /// <returns><c>true</c> or <c>false</c>.</returns>
    public static string Checkbox(bool isChecked) => isChecked ? "true" : "false";

    /// <summary>Reads a <see cref="FieldType.Date"/> field's value, written exactly as <see cref="DateFormat"/>.</summary>
    /// <param name="value">The value.</param>
    /// <param name="date">The date, when it reads as one.</param>
    /// <returns>Whether it reads as a date.</returns>
    public static bool TryReadDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
