using System.Globalization;

namespace Keypaste.Model;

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

    /// <summary>Text of several lines, shown unless the person hid it.</summary>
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
public sealed record FieldTypeDescriptor(FieldType Type, string Token, FieldMenuGroup Group, bool StartsHidden, AccessRule DefaultRule, ReleaseForm Release)
{
    /// <summary>
    /// Whether the type holds only while the field keeps the value keypaste typed: true for a type shown in the clear, since
    /// another program may since have put a secret there; a restrictive type holds whatever the value becomes. A Note shows in the
    /// clear and is still not one of them: its lines are edited in other apps, and one edited there stays a note, as the item's own notes do.
    /// </summary>
    public bool IsFingerprinted => Group == FieldMenuGroup.CanBeShown;
}

/// <summary>The field types, how each is stored and shown, and the fixed types of standard fields.</summary>
public static class FieldTypes
{
    private static readonly FieldTypeDescriptor[] _all =
    [
        new(FieldType.Text, "text", FieldMenuGroup.CanBeShown, StartsHidden: false, AccessRule.Allow, ReleaseForm.Value),
        new(FieldType.Url, "url", FieldMenuGroup.CanBeShown, StartsHidden: false, AccessRule.Allow, ReleaseForm.Value),
        new(FieldType.Email, "email", FieldMenuGroup.CanBeShown, StartsHidden: false, AccessRule.Allow, ReleaseForm.Value),
        new(FieldType.Date, "date", FieldMenuGroup.CanBeShown, StartsHidden: false, AccessRule.Allow, ReleaseForm.Value),
        new(FieldType.Checkbox, "checkbox", FieldMenuGroup.CanBeShown, StartsHidden: false, AccessRule.Allow, ReleaseForm.Value),
        new(FieldType.Secret, "secret", FieldMenuGroup.Asked, StartsHidden: true, AccessRule.Ask, ReleaseForm.Value),
        new(FieldType.Note, "note", FieldMenuGroup.Asked, StartsHidden: false, AccessRule.Ask, ReleaseForm.Value),
        new(FieldType.File, "file", FieldMenuGroup.Asked, StartsHidden: false, AccessRule.Ask, ReleaseForm.Value),
        new(FieldType.Certificate, "certificate", FieldMenuGroup.Asked, StartsHidden: true, AccessRule.Ask, ReleaseForm.Value),

        // The current code is asked; the setup key itself leaves only under a rule the person loosens in the app.
        new(FieldType.OneTimeCode, "otp", FieldMenuGroup.Special, StartsHidden: false, AccessRule.Ask, ReleaseForm.CurrentCode),
        new(FieldType.PrivateKey, "private-key", FieldMenuGroup.Special, StartsHidden: true, AccessRule.Block, ReleaseForm.Never),
        new(FieldType.Passkey, "passkey", FieldMenuGroup.Special, StartsHidden: false, AccessRule.Block, ReleaseForm.Never),

        // Its source's type and rule decide what leaves; asked until a request resolves the source.
        new(FieldType.Reference, "reference", FieldMenuGroup.Special, StartsHidden: false, AccessRule.Ask, ReleaseForm.Value),
    ];

    /// <summary>How a <see cref="FieldType.Date"/> field's value is written.</summary>
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>How the app draws a <see cref="FieldType.Date"/> field's value, in the person's own month names.</summary>
    public const string ShownDateFormat = "d MMM yyyy";

    /// <summary>What the app draws beside a checked <see cref="FieldType.Checkbox"/>, which its search reads for it.</summary>
    public const string CheckedWord = "Yes";

    /// <summary>What the app draws beside an unchecked <see cref="FieldType.Checkbox"/>.</summary>
    public const string UncheckedWord = "No";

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
        TryParse(token, out FieldType type) ? (OfText(type), false) : (FieldType.Secret, true);

    /// <summary>Whether a person may give a field of text this type: any but a File, which is an attachment, and a Passkey, which has no value to type.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether a type menu offers it and <c>--type</c> may name it.</returns>
    public static bool IsForText(FieldType type) => type is not (FieldType.File or FieldType.Passkey);

    /// <summary>The type a field of text counts as when its stored or recorded type is this one: a Secret for a File, which only an attachment is.</summary>
    /// <param name="type">The type kept for the field.</param>
    /// <returns>The type that decides the field.</returns>
    internal static FieldType OfText(FieldType type) => type == FieldType.File ? FieldType.Secret : type;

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

    /// <summary>A type's name in the singular, lower-case but for URL, as a prompt, a refusal or a log line names it.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Such as <c>secret</c> or <c>one-time code</c>.</returns>
    public static string Word(FieldType type) => type switch
    {
        FieldType.Text => "text",
        FieldType.Secret => "secret",
        FieldType.Url => "URL",
        FieldType.Email => "email",
        FieldType.Date => "date",
        FieldType.Note => "note",
        FieldType.OneTimeCode => "one-time code",
        FieldType.Checkbox => "checkbox",
        FieldType.File => "file",
        FieldType.Passkey => "passkey",
        FieldType.PrivateKey => "private key",
        FieldType.Certificate => "certificate",
        FieldType.Reference => "reference",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a field type."),
    };

    /// <summary>A type's name in the plural, as a rule's sentence names it.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Such as <c>secrets</c> or <c>text values</c>.</returns>
    public static string Words(FieldType type) => type switch
    {
        FieldType.Text => "text values",
        FieldType.Checkbox => "checkboxes",
        _ => Word(type) + "s",
    };

    /// <summary>What a release form gives, as a prompt and a log line say it after the type, such as <c>one-time code: current code only</c>.</summary>
    /// <param name="release">The release form.</param>
    /// <returns>The words.</returns>
    public static string Gives(ReleaseForm release) => release switch
    {
        ReleaseForm.Value => "the value",
        ReleaseForm.CurrentCode => "current code only",
        ReleaseForm.UseUnseen => "used without being seen",
        _ => "nothing",
    };

    /// <summary>A release form as the CLI's JSON, the bridge's listings, the approver wire and a share link name it.</summary>
    /// <param name="release">The release form.</param>
    /// <returns><c>value</c>, <c>current-code</c>, <c>use-unseen</c> or <c>never</c>.</returns>
    public static string ReleaseToken(ReleaseForm release) => release switch
    {
        ReleaseForm.Value => "value",
        ReleaseForm.CurrentCode => "current-code",
        ReleaseForm.UseUnseen => "use-unseen",
        _ => "never",
    };

    /// <summary>How much less a release form gives than another: the value least strict, nothing most.</summary>
    /// <param name="release">The release form.</param>
    /// <returns>0 for the value up to 3 for nothing.</returns>
    public static int Strictness(ReleaseForm release) => release switch
    {
        ReleaseForm.Value => 0,
        ReleaseForm.CurrentCode => 1,
        ReleaseForm.UseUnseen => 2,
        _ => 3,
    };

    /// <summary>
    /// How much less a type gives by its defaults, whatever a rule says: 0 for one released by default, 1 for one asked and released as its
    /// value, 2 for a one-time code, which gives only its current code, and 3 for one never released as stored.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>0 to 3.</returns>
    public static int Strictness(FieldType type) => Of(type) switch
    {
        { Release: ReleaseForm.Never or ReleaseForm.UseUnseen } => 3,
        { Release: ReleaseForm.CurrentCode } => 2,
        { DefaultRule: AccessRule.Allow } => 0,
        _ => 1,
    };

    /// <summary>The stricter of two types by <see cref="Strictness(FieldType)"/>, the first when they are as strict.</summary>
    /// <param name="type">One type, such as the one stored.</param>
    /// <param name="other">The other, such as the one recorded on this computer.</param>
    /// <returns>The stricter.</returns>
    public static FieldType Stricter(FieldType type, FieldType other) => Strictness(other) > Strictness(type) ? other : type;

    /// <summary>
    /// The type that decides what a request names: a standard field's fixed type, <see cref="FieldType.OneTimeCode"/> for <c>totp</c>,
    /// <see cref="FieldType.File"/> for <c>attachment</c>, otherwise the custom field's by <see cref="OfCustom"/>. A custom field an item
    /// holds is typed by <see cref="OfCustom"/> alone, since it may itself be called <c>totp</c> or <c>attachment</c>.
    /// </summary>
    /// <param name="field">The field as a request names it: <c>password</c>, <c>username</c>, <c>url</c>, <c>notes</c>, <c>totp</c>, <c>attachment</c> or a custom field.</param>
    /// <param name="kind">The item's kind.</param>
    /// <param name="stored">The type the custom field keeps, or null.</param>
    /// <param name="isProtected">Whether the custom field is protected.</param>
    /// <returns>The type.</returns>
    public static FieldType OfRequest(string field, ItemKind kind, FieldType? stored, bool isProtected)
    {
        ArgumentNullException.ThrowIfNull(field);

        switch (field)
        {
            case "password":
                return FieldType.Secret;
            case "username":
                return FieldType.Text;
            case "url":
                return FieldType.Url;
            case "notes":
                return FieldType.Note;
            case CredentialFields.Totp:
                return FieldType.OneTimeCode;
            case CredentialFields.Attachment:
                return FieldType.File;
            default:
                return OfCustom(field, kind, stored, isProtected);
        }
    }

    /// <summary>
    /// The type that decides a custom field an item holds, whatever its name, never looser than what its name or protection says: a
    /// card's or an identity's own field's fixed type, <see cref="FieldType.Passkey"/> for a passkey's field, otherwise the stored type,
    /// <see cref="FieldType.Secret"/> for a protected field stored as a type shown in the clear and for a field with no type, and
    /// <see cref="FieldType.OneTimeCode"/> for a field one-time codes are read from by name. Never a File, which only an attachment is.
    /// </summary>
    /// <param name="field">The custom field's name.</param>
    /// <param name="kind">The item's kind.</param>
    /// <param name="stored">The type the field keeps, or null.</param>
    /// <param name="isProtected">Whether the field is protected.</param>
    /// <returns>The type.</returns>
    public static FieldType OfCustom(string field, ItemKind kind, FieldType? stored, bool isProtected)
    {
        ArgumentNullException.ThrowIfNull(field);

        if (CredentialFields.IsPasskey(field))
        {
            return FieldType.Passkey;
        }

        if (OfKindField(kind, field) is { } fixedType)
        {
            return fixedType;
        }

        var held = stored is { } typed && !(isProtected && Of(typed).Group == FieldMenuGroup.CanBeShown) ? typed : FieldType.Secret;

        // A field one-time codes are read from by name keeps its setup key whatever type another program stored for it.
        return CredentialFields.IsSeedField(field) && Strictness(Of(held).Release) < Strictness(ReleaseForm.CurrentCode) ? FieldType.OneTimeCode : held;
    }

    /// <summary>Whether a value holds more than one line.</summary>
    /// <param name="value">The value.</param>
    /// <returns>Whether it holds a line break, in any spelling.</returns>
    public static bool HasLines(ReadOnlySpan<char> value) => value.IndexOfAny('\r', '\n') >= 0;

    /// <summary>Whether a field of this type takes a value of several lines: a Note, and one whose value starts hidden, such as a Secret or a Private key.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether it does; any other type keeps one line.</returns>
    public static bool TakesLines(FieldType type) => type == FieldType.Note || Of(type).StartsHidden;

    /// <summary>The type a value is guessed: <paramref name="type"/>, or a Note for a value of several lines that a type shown on one line would cut.</summary>
    /// <param name="type">The type guessed from the field's name and value.</param>
    /// <param name="value">The value.</param>
    /// <returns>The type to give it; a One-time code or a Passkey stays one, since a Note would release what it never does.</returns>
    public static FieldType KeepingLines(FieldType type, string value) =>
        TakesLines(type) || type is FieldType.OneTimeCode or FieldType.Passkey || !HasLines(value) ? type : FieldType.Note;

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
