using System.Buffers.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Keypaste.Core.Recommendations;
using Keypaste.Core.Totp;

namespace Keypaste.Core;

/// <summary>
/// Guesses a field's type from its name, the shape of its value and its protected flag, safe-first: a type shown in the
/// clear only when the value proves it and nothing marks it secret, and <see cref="FieldType.Secret"/> otherwise.
/// </summary>
/// <remarks>
/// The first rule that matches decides: the names KeePass apps give one-time-code and passkey fields, a whole
/// <c>{REF:}</c> or <c>kp://</c> reference, an <c>otpauth://</c> URI, a PEM block, a known token prefix, a JWT, an address with user info or a connection string with a password,
/// a base32 setup key; then, for an unprotected field whose name holds no secret word, a web address that carries no credential, an email address, a
/// date, a checkbox, several lines, or a <see cref="KnownPlainFields"/> name. A protected field is never guessed a type shown
/// in the clear. A guess is a starting point the person confirms.
/// </remarks>
public static partial class FieldTypeGuesser
{
    // Matched anywhere in a name, so a false alarm only masks a value a person can still show.
    private static readonly string[] _secretWords =
        ["key", "token", "secret", "pass", "pwd", "pin", "cvv", "seed", "mnemonic", "auth", "credential", "private", "cert", "otp"];

    // A base32 value is a setup key only under a name that says so; under any other it is a secret all the same.
    private static readonly string[] _setupKeyWords = ["otp", "2fa", "mfa", "authenticator", "seed"];

    private static readonly string[] _totpSettingFields = ["TimeOtp-Length", "TimeOtp-Period", "TimeOtp-Algorithm"];

    private const int _generatedLength = 12;

    private const string _keePass2TotpSeedPrefix = "TimeOtp-Secret";
    private const string _keePassXcLegacySeed = "TOTP Seed";
    private const string _keePassXcPasskeyPrefix = "KPEX_PASSKEY_";
    private const string _puttyKey = "PuTTY-User-Key-File-";

    /// <summary>The type a field is guessed to have.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="value">Its value, empty when it has none yet.</param>
    /// <param name="isProtected">Whether the file protects it.</param>
    /// <returns>The guess, never a type shown in the clear for a protected field.</returns>
    public static FieldType Guess(string name, string value, bool isProtected)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);

        string trimmed = value.Trim();

        if ((ByName(name) ?? ByShape(name, trimmed)) is { } specific)
        {
            return isProtected && FieldTypes.Of(specific).Group == FieldMenuGroup.CanBeShown ? FieldType.Secret : specific;
        }

        return isProtected ? FieldType.Secret : Plain(name, trimmed);
    }

    /// <summary>Whether a name or value shows it is a secret, where <see cref="Guess"/> also takes one for a secret that nothing shows to be plain.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="value">Its value.</param>
    /// <returns>Whether something does: a word in the name, the value's shape, or a value as mixed and long as a generated one.</returns>
    internal static bool ShowsSecret(string name, string value) =>
        HoldsAny(name, _secretWords)
        || ByShape(name, value.Trim()) is FieldType.Secret or FieldType.OneTimeCode or FieldType.PrivateKey
        || (value.Length >= _generatedLength && !value.Any(char.IsWhiteSpace) && value.Any(char.IsAsciiLetter) && value.Any(char.IsAsciiDigit));

    /// <summary>The type the name alone decides: the fields KeePassXC and KeePass 2 keep one-time codes and passkeys in.</summary>
    private static FieldType? ByName(string name)
    {
        if (string.Equals(name, TotpSpec.OtpField, StringComparison.Ordinal)
            || string.Equals(name, _keePassXcLegacySeed, StringComparison.Ordinal)
            || name.StartsWith(_keePass2TotpSeedPrefix, StringComparison.Ordinal))
        {
            return FieldType.OneTimeCode;
        }

        if (_totpSettingFields.Contains(name, StringComparer.Ordinal))
        {
            return FieldType.Text;
        }

        // KeePass 2's HOTP fields and KeePassXC's TOTP Settings: keypaste computes no code from them.
        if (TotpSpec.IsSeedField(name))
        {
            return FieldType.Secret;
        }

        // Before the PEM rule, since KeePassXC keeps a passkey's own key as a PEM private key.
        return name.StartsWith(_keePassXcPasskeyPrefix, StringComparison.Ordinal) ? FieldType.Passkey : null;
    }

    /// <summary>The type the value's shape decides, whatever the protected flag.</summary>
    private static FieldType? ByShape(string name, string value)
    {
        if (value.Length == 0)
        {
            return null;
        }

        if (FieldReferences.IsReference(value))
        {
            return FieldType.Reference;
        }

        if (value.StartsWith("otpauth://totp/", StringComparison.OrdinalIgnoreCase) && OtpauthSecretPattern().IsMatch(value))
        {
            return FieldType.OneTimeCode;
        }

        if (value.StartsWith("otpauth:", StringComparison.OrdinalIgnoreCase) || value.StartsWith("otpauth-migration:", StringComparison.OrdinalIgnoreCase))
        {
            return FieldType.Secret;
        }

        if (OfPem(value) is { } pem)
        {
            return pem;
        }

        return TokenPrefixes.Match(value) is not null || IsJwt(value) || HoldsPassword(value) ? FieldType.Secret
            : IsBase32SetupKey(value) ? (HoldsAny(name, _setupKeyWords) ? FieldType.OneTimeCode : FieldType.Secret)
            : null;
    }

    /// <summary>An unprotected field's type when its value has no telling shape: shown in the clear only on proof.</summary>
    private static FieldType Plain(string name, string value)
    {
        bool plainName = KnownPlainFields.IsPlain(name, false, ItemKind.None);

        if (!plainName && (string.IsNullOrWhiteSpace(name) || HoldsAny(name, _secretWords)))
        {
            return FieldType.Secret;
        }

        if (value.Length > 0)
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out Uri? address) && address.Scheme is "http" or "https" && !value.Any(char.IsWhiteSpace))
            {
                return CarriesCredential(address) ? FieldType.Secret : FieldType.Url;
            }

            if (EmailPattern().IsMatch(value))
            {
                return FieldType.Email;
            }

            if (FieldTypes.TryReadDate(value, out _))
            {
                return FieldType.Date;
            }

            // Only the two values a Checkbox keeps, so a value guessed one leaves a run exactly as it was written.
            if (value is "true" or "false")
            {
                return FieldType.Checkbox;
            }

            if (value.Contains('\n', StringComparison.Ordinal))
            {
                return FieldType.Note;
            }
        }

        return plainName ? FieldType.Text : FieldType.Secret;
    }

    /// <summary>
    /// Whether a web address may carry a credential, as a webhook, a signed link or a link with a key in it does: it has a
    /// query, user info, or a path segment of at least 20 letters, digits, dashes and underscores mixing letters and digits.
    /// </summary>
    private static bool CarriesCredential(Uri address) =>
        address.Query.Length > 0
        || address.UserInfo.Length > 0
        || address.Segments.Select(segment => segment.TrimEnd('/')).Any(segment =>
            segment.Length >= 20
            && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            && segment.Any(char.IsAsciiLetter)
            && segment.Any(char.IsAsciiDigit));

    /// <summary>A PEM block's type (RFC 7468), text before its boundary allowed: a key with a certificate is a private key.</summary>
    private static FieldType? OfPem(string value)
    {
        if (value.StartsWith(_puttyKey, StringComparison.Ordinal))
        {
            return FieldType.PrivateKey;
        }

        List<string> labels = [.. PemLabelPattern().Matches(value).Select(match => match.Groups[1].Value)];

        if (labels.Exists(label => label.Contains("PRIVATE KEY", StringComparison.Ordinal)))
        {
            return FieldType.PrivateKey;
        }

        if (labels.Exists(label => label is "CERTIFICATE" or "X509 CERTIFICATE" or "CERTIFICATE REQUEST"))
        {
            return FieldType.Certificate;
        }

        return labels.Exists(label => label.Contains("PUBLIC KEY", StringComparison.Ordinal)) ? FieldType.Text : null;
    }

    /// <summary>A JWS of three parts or a JWE of five, whose header decodes to a JSON object naming its <c>alg</c> (RFC 7519).</summary>
    private static bool IsJwt(string value)
    {
        string[] parts = value.Split('.');

        if (parts.Length is not (3 or 5) || parts[0].Length == 0 || !parts.All(part => Base64Url.IsValid(part)))
        {
            return false;
        }

        try
        {
            using var header = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[0]));
            return header.RootElement.ValueKind == JsonValueKind.Object && header.RootElement.TryGetProperty("alg", out _);
        }
        catch (Exception failure) when (failure is JsonException or FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// A value that carries a credential in its address or a connection string's password: <c>scheme://user@host</c> or
    /// <c>scheme://user:password@host</c>, since a token is often the user part, or a <c>Password=</c> or <c>Pwd=</c> pair.
    /// </summary>
    private static bool HoldsPassword(string value) =>
        UserInfoPattern().IsMatch(value) || BareUserInfoPattern().IsMatch(value) || DatabaseConnection.TryParse(value) is { Password.Length: > 0 };

    /// <summary>
    /// A bare base32 setup key: with spaces and dashes taken out, at least 16 base32 characters in either case before any padding, a length a
    /// whole number of bytes encodes to, holding a letter and a digit, and not a code of digits.
    /// </summary>
    private static bool IsBase32SetupKey(string value)
    {
        if (TotpSetup.LooksLikeACode(value))
        {
            return false;
        }

        string body = string.Concat(value.Where(c => c is not (' ' or '-'))).TrimEnd('=');

        return body.Length >= 16
            && (body.Length % 8) is 0 or 2 or 4 or 5 or 7
            && body.All(c => char.IsAsciiLetter(c) || c is >= '2' and <= '7')
            && body.Any(char.IsAsciiLetter)
            && body.Any(char.IsAsciiDigit);
    }

    private static bool HoldsAny(string name, string[] words) =>
        words.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"[?&]secret=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtpauthSecretPattern();

    [GeneratedRegex(@"-----BEGIN ([A-Z0-9 ]+)-----", RegexOptions.CultureInvariant)]
    private static partial Regex PemLabelPattern();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*://[^/?#@\s]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UserInfoPattern();

    // user:password@host with no scheme, as some tools take a database's address.
    [GeneratedRegex(@"^[^@\s/:]+:[^@\s]*@[^@\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex BareUserInfoPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();
}
