using System.Globalization;

namespace Keypaste.Core;

/// <summary>What a custom field holds and how it shows; the value itself stays an ordinary KeePass string.</summary>
public enum FieldType
{
    /// <summary>Plain text on one line, shown in the clear.</summary>
    Text = 0,

    /// <summary>A secret, masked until revealed and protected in the file.</summary>
    Hidden = 1,

    /// <summary>A web address, which opens.</summary>
    Url = 2,

    /// <summary>An email address.</summary>
    Email = 3,

    /// <summary>A calendar date, stored as <c>yyyy-MM-dd</c>.</summary>
    Date = 4,

    /// <summary>Plain text on several lines, shown in the clear.</summary>
    Multiline = 5,

    /// <summary>An <c>otpauth://</c> URI or a base32 setup key: a secret, protected in the file.</summary>
    OneTimeCode = 6,

    /// <summary>A yes or no, stored as <c>true</c> or <c>false</c>.</summary>
    Checkbox = 7,
}

/// <summary>How a custom field's type is chosen, shown and stored.</summary>
public static class FieldTypes
{
    // Matched anywhere in a name, so a false alarm only masks a value a person can still reveal.
    private static readonly string[] _secretWords =
        ["key", "token", "secret", "pass", "pwd", "pin", "cvv", "seed", "mnemonic", "auth", "credential", "private", "cert", "otp"];

    private static readonly (FieldType Type, string Token)[] _tokens =
    [
        (FieldType.Text, "text"),
        (FieldType.Hidden, "hidden"),
        (FieldType.Url, "url"),
        (FieldType.Email, "email"),
        (FieldType.Date, "date"),
        (FieldType.Multiline, "multiline"),
        (FieldType.OneTimeCode, "otp"),
        (FieldType.Checkbox, "checkbox"),
    ];

    /// <summary>How a <see cref="FieldType.Date"/> field's value is written.</summary>
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>The type a new field takes from its name.</summary>
    /// <param name="name">The field's name.</param>
    /// <returns>
    /// <see cref="FieldType.Text"/> for a <see cref="KnownPlainFields"/> name; otherwise <see cref="FieldType.Hidden"/> when the
    /// name is blank or holds, anywhere and in any case, key, token, secret, pass, pwd, pin, cvv, seed, mnemonic, auth,
    /// credential, private, cert or otp; otherwise <see cref="FieldType.Text"/>.
    /// </returns>
    public static FieldType ForNewField(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (KnownPlainFields.IsPlain(name, false, ItemKind.None))
        {
            return FieldType.Text;
        }

        return string.IsNullOrWhiteSpace(name) || _secretWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))
            ? FieldType.Hidden
            : FieldType.Text;
    }

    /// <summary>How a field shows.</summary>
    /// <param name="field">The field, with the type stored for it.</param>
    /// <returns>
    /// For a protected field, <see cref="FieldType.Hidden"/>, or <see cref="FieldType.OneTimeCode"/> when that is its stored
    /// type, since protection in the file wins over any type. Otherwise its stored type; with none, <see cref="FieldType.Text"/>
    /// for a <see cref="KnownPlainFields"/> name and <see cref="FieldType.Hidden"/> for any other, because an imported item often
    /// keeps a secret in an unprotected field.
    /// </returns>
    /// <param name="kind">The item's kind, whose set may name the field plain.</param>
    public static FieldType ShownAs(EntryField field, ItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(field);

        if (field.IsProtected)
        {
            return field.Type == FieldType.OneTimeCode ? FieldType.OneTimeCode : FieldType.Hidden;
        }

        return field.Type ?? (KnownPlainFields.IsPlain(field.Name, false, kind) ? FieldType.Text : FieldType.Hidden);
    }

    /// <summary>Whether a field of this type holds a secret.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> for <see cref="FieldType.Hidden"/> and <see cref="FieldType.OneTimeCode"/>.</returns>
    public static bool IsSecret(FieldType type) => type is FieldType.Hidden or FieldType.OneTimeCode;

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

    /// <summary>The token a type is stored as.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Such as <c>text</c> or <c>otp</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not a defined type.</exception>
    public static string Name(FieldType type)
    {
        foreach (var (known, token) in _tokens)
        {
            if (known == type)
            {
                return token;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(type), type, "Not a field type.");
    }

    /// <summary>Reads a stored token, spelled exactly as <see cref="Name"/> writes it.</summary>
    /// <param name="token">The token.</param>
    /// <param name="type">The type it names, when it names one.</param>
    /// <returns>Whether it names a type.</returns>
    public static bool TryParse(string? token, out FieldType type)
    {
        foreach (var (known, name) in _tokens)
        {
            if (string.Equals(name, token, StringComparison.Ordinal))
            {
                type = known;
                return true;
            }
        }

        type = default;
        return false;
    }
}
