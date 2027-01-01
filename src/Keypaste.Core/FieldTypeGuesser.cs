using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Keypaste.Core.Recommendations;

namespace Keypaste.Core;

/// <summary>
/// The one place that decides a value's type from its name and its whole value, safe-first: a type shown in the clear only when all of the
/// value fits it, and <see cref="FieldType.Secret"/> otherwise.
/// </summary>
/// <remarks>
/// The first rule that matches decides: the names KeePass apps give one-time-code and passkey fields; a one-time code's <c>otpauth://totp/</c> URI or setup
/// key, or a private key; an http or https address; a whole <c>{REF:}</c> or <c>kp://</c> reference, another PEM block, a known token prefix, a JWT, an
/// address with user info or a connection string with a password, any other base32 key; a name that says secret; then an email address, a date, a checkbox,
/// several lines, or a <see cref="KnownPlainFields"/> name. A protected field is never given a type shown in the clear.
/// </remarks>
public static partial class FieldTypeGuesser
{
    // Matched anywhere in a name, so a false alarm only masks a value a person can still show.
    private static readonly string[] _secretWords =
        ["key", "token", "secret", "pass", "pwd", "pin", "cvv", "seed", "mnemonic", "auth", "credential", "private", "cert", "otp", "webhook"];

    // A base32 value is a setup key only under a name that says so; under any other it is a secret all the same.
    private static readonly string[] _setupKeyWords = ["otp", "2fa", "mfa", "authenticator", "seed"];

    private static readonly string[] _totpSettingFields = ["TimeOtp-Length", "TimeOtp-Period", "TimeOtp-Algorithm"];

    private const int _generatedLength = 12;

    private const string _keePass2TotpSeedPrefix = "TimeOtp-Secret";
    private const string _keePassXcLegacySeed = "TOTP Seed";
    private const string _keePassXcPasskeyPrefix = "KPEX_PASSKEY_";
    private const string _puttyKey = "PuTTY-User-Key-File-";

    // Longer than any address a browser or a service takes, so a longer value is no web address.
    private const int _longestAddress = 8192;
    private const int _longestEmail = 254;

    // HMAC-SHA-256 and HMAC-SHA-512 are the longest KeePass 2 writes.
    private const int _longestTotpSetting = 12;

    // A run this long mixing letters and digits reads as generated, as a token's does.
    private const int _generatedRun = 20;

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
        FieldType type = ByName(name, trimmed) ?? OfCodeOrKey(name, trimmed) ?? OfWebAddress(name, trimmed) ?? ByShape(trimmed) ?? Plain(name, trimmed);

        return isProtected && (type == FieldType.Note || FieldTypes.Of(type).Group == FieldMenuGroup.CanBeShown) ? FieldType.Secret : type;
    }

    /// <summary>The type <see cref="Guess"/> gives a value never released as stored, a one-time code's setup or a private key, told without making it text.</summary>
    /// <param name="name">The field's name, which alone decides for the fields KeePass apps keep codes and passkeys in.</param>
    /// <param name="value">Its value.</param>
    /// <returns>The type, or null for any other.</returns>
    internal static FieldType? NeverGivenAsStored(string name, HeldValue value) =>
        ByName(name, string.Empty) is { } named
            ? named == FieldType.OneTimeCode ? named : null
            : value.Look(held => OfCodeOrKey(name, held.Trim()));

    /// <summary>Whether a name or value shows it is a secret, where <see cref="Guess"/> also takes one for a secret that nothing shows to be plain.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="value">Its value.</param>
    /// <returns>Whether something does: a word in the name, the value's shape, or a value as mixed and long as a generated one.</returns>
    internal static bool ShowsSecret(string name, string value) =>
        HoldsAny(name, _secretWords)
        || (OfCodeOrKey(name, value.AsSpan().Trim()) ?? ByShape(value.Trim())) is FieldType.Secret or FieldType.OneTimeCode or FieldType.PrivateKey
        || (value.Length >= _generatedLength && !value.Any(char.IsWhiteSpace) && value.Any(char.IsAsciiLetter) && value.Any(char.IsAsciiDigit));

    /// <summary>Whether a name says its value is secret, or could be written to look as if it did not.</summary>
    private static bool SaysSecret(string name) => string.IsNullOrWhiteSpace(name) || HoldsAny(name, _secretWords) || IsDisguised(name);

    /// <summary>The type the name alone decides: the fields KeePassXC and KeePass 2 keep one-time codes and passkeys in.</summary>
    private static FieldType? ByName(string name, string value)
    {
        if (string.Equals(name, CredentialFields.OtpField, StringComparison.Ordinal)
            || string.Equals(name, _keePassXcLegacySeed, StringComparison.Ordinal)
            || name.StartsWith(_keePass2TotpSeedPrefix, StringComparison.Ordinal))
        {
            return FieldType.OneTimeCode;
        }

        if (_totpSettingFields.Contains(name, StringComparer.Ordinal))
        {
            return value.Length <= _longestTotpSetting ? FieldType.Text : FieldType.Secret;
        }

        // KeePass 2's HOTP fields and KeePassXC's TOTP Settings: keypaste computes no code from them.
        if (CredentialFields.IsSeedField(name))
        {
            return FieldType.Secret;
        }

        // Before the PEM rule, since KeePassXC keeps a passkey's own key as a PEM private key.
        return name.StartsWith(_keePassXcPasskeyPrefix, StringComparison.Ordinal) ? FieldType.Passkey : null;
    }

    /// <summary>A one-time code's address or setup key, or a private key, from the characters alone.</summary>
    private static FieldType? OfCodeOrKey(string name, ReadOnlySpan<char> value) =>
        value.StartsWith("otpauth://totp/", StringComparison.OrdinalIgnoreCase) && OtpauthSecretPattern().IsMatch(value) ? FieldType.OneTimeCode
        : HoldsPrivateKey(value) ? FieldType.PrivateKey
        : HoldsAny(name, _setupKeyWords) && IsBase32SetupKey(value) && TokenPrefixes.Match(value) is null ? FieldType.OneTimeCode
        : null;

    /// <summary>The type the shape of a value <see cref="OfCodeOrKey"/> gives none decides, whatever the protected flag.</summary>
    private static FieldType? ByShape(string value)
    {
        if (value.Length == 0)
        {
            return null;
        }

        if (FieldReferences.IsReference(value))
        {
            return FieldType.Reference;
        }

        if (value.StartsWith("otpauth:", StringComparison.OrdinalIgnoreCase) || value.StartsWith("otpauth-migration:", StringComparison.OrdinalIgnoreCase))
        {
            return FieldType.Secret;
        }

        if (OfPem(value) is { } pem)
        {
            return pem;
        }

        return TokenPrefixes.Match(value) is not null || IsJwt(value) || HoldsPassword(value) || IsBase32SetupKey(value) ? FieldType.Secret : null;
    }

    /// <summary>
    /// An http or https address: a URL, or a Secret when its field's name says so or a password or a placeholder is inside it. Null for a value
    /// that is none, such as one still being typed, which only a name kept for plain values shows.
    /// </summary>
    private static FieldType? OfWebAddress(string name, string value)
    {
        if (!WebSchemePattern().IsMatch(value) || value.AsSpan().ContainsAny('\r', '\n'))
        {
            return null;
        }

        if (KeePassPlaceholders.HoldsPlaceholder(value) || HoldsPasswordInAddress(value))
        {
            return FieldType.Secret;
        }

        if (value.Length > _longestAddress
            || !value.All(c => c is > ' ' and <= '~' and not '\\')
            || !value.Contains("://", StringComparison.Ordinal)
            || !Uri.TryCreate(value, UriKind.Absolute, out Uri? address) || address.Host.Length == 0)
        {
            return null;
        }

        return SaysSecret(name) || CarriesCredential(address) || HoldsPassword(value) ? FieldType.Secret : FieldType.Url;
    }

    /// <summary>User info before a host, in the address or in one it holds, or a query or fragment part named as a password, however often it was escaped.</summary>
    private static bool HoldsPasswordInAddress(string value)
    {
        string read = value;

        while (!AnyUserInfoPattern().IsMatch(read) && !SplitUserInfoPattern().IsMatch(read) && !PasswordPartPattern().IsMatch(read))
        {
            string unescaped = Uri.UnescapeDataString(read);

            if (unescaped.Length == read.Length)
            {
                return false;
            }

            read = unescaped;
        }

        return true;
    }

    /// <summary>A field's type when its value has no telling shape: shown in the clear only when the whole value fits, spaces around it aside.</summary>
    private static FieldType Plain(string name, string value)
    {
        bool plainName = KnownPlainFields.IsPlain(name, false, ItemKind.None);

        if (!plainName && SaysSecret(name))
        {
            return FieldType.Secret;
        }

        if (IsEmail(value))
        {
            return FieldType.Email;
        }

        if (value.Length == FieldTypes.DateFormat.Length && FieldTypes.TryReadDate(value, out _))
        {
            return FieldType.Date;
        }

        // Only the two values a Checkbox keeps, never another spelling a run would be given changed.
        if (value is "true" or "false")
        {
            return FieldType.Checkbox;
        }

        if (value.AsSpan().ContainsAny('\r', '\n'))
        {
            return FieldType.Note;
        }

        return plainName && (name == KindFieldNames.PublicKey || !HoldsGeneratedRun(value)) ? FieldType.Text : FieldType.Secret;
    }

    /// <summary>An email address, unless the part before its <c>@</c> reads as generated, as the key of an address missing its scheme does.</summary>
    private static bool IsEmail(string value) =>
        value.Length <= _longestEmail && EmailPattern().IsMatch(value) && !HoldsGeneratedRun(value[..value.IndexOf('@', StringComparison.Ordinal)]);

    private static bool HoldsGeneratedRun(string value)
    {
        foreach (var run in GeneratedRunPattern().EnumerateMatches(value))
        {
            var span = value.AsSpan(run.Index, run.Length);

            if (span.ContainsAnyInRange('0', '9') && (span.ContainsAnyInRange('a', 'z') || span.ContainsAnyInRange('A', 'Z')))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A name holding a character that does not show, or letters of another alphabet beside Latin ones, which can spell a secret word unseen.</summary>
    private static bool IsDisguised(string name)
    {
        bool latin = false;
        bool other = false;

        foreach (Rune rune in name.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format || rune.Value is (>= 0xFF00 and <= 0xFFEF) or (>= 0x1D400 and <= 0x1D7FF))
            {
                return true;
            }

            latin |= Rune.IsLetter(rune) && rune.IsAscii;
            other |= Rune.IsLetter(rune) && rune.Value >= 0x0370;
        }

        return latin && other;
    }

    /// <summary>
    /// Whether a web address may carry a credential, as a webhook, a signed link or a link with a key in it does: it has a
    /// query, user info, or a path segment of at least 20 letters, digits, dashes and underscores mixing letters and digits.
    /// </summary>
    private static bool CarriesCredential(Uri address) =>
        address.Query.Length > 0
        || address.UserInfo.Length > 0
        || address.Segments.Select(segment => segment.TrimEnd('/')).Any(segment =>
            segment.Length >= _generatedRun
            && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            && segment.Any(char.IsAsciiLetter)
            && segment.Any(char.IsAsciiDigit));

    /// <summary>A PuTTY key, or a PEM block that is a private key (RFC 7468), text before its boundary and a certificate beside it allowed.</summary>
    private static bool HoldsPrivateKey(ReadOnlySpan<char> value)
    {
        if (value.StartsWith(_puttyKey, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var boundary in PemLabelPattern().EnumerateMatches(value))
        {
            if (value.Slice(boundary.Index, boundary.Length).Contains("PRIVATE KEY", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The type of a PEM block that is no private key, text before its boundary allowed.</summary>
    private static FieldType? OfPem(string value)
    {
        List<string> labels = [.. PemLabelPattern().Matches(value).Select(match => match.Groups[1].Value)];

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
        UserInfoPattern().IsMatch(value) || BareUserInfoPattern().IsMatch(value) || DatabaseConnection.TryParse(value) is { Password.Length: > 0 } or { Gap: DatabaseAddressGap.Unread };

    /// <summary>
    /// A bare base32 setup key: with spaces and dashes taken out, at least 16 base32 characters in either case before any padding, a length a
    /// whole number of bytes encodes to, holding a letter and a digit.
    /// </summary>
    private static bool IsBase32SetupKey(ReadOnlySpan<char> value)
    {
        int letters = 0;
        int digits = 0;
        bool isPadded = false;

        foreach (char c in value)
        {
            if (c is ' ' or '-')
            {
                continue;
            }

            if (c == '=')
            {
                isPadded = true;
            }
            else if (isPadded || !(char.IsAsciiLetter(c) || c is >= '2' and <= '7'))
            {
                return false;
            }
            else if (char.IsAsciiLetter(c))
            {
                letters++;
            }
            else
            {
                digits++;
            }
        }

        return letters > 0 && digits > 0 && letters + digits >= 16 && ((letters + digits) % 8) is 0 or 2 or 4 or 5 or 7;
    }

    private static bool HoldsAny(string name, string[] words) =>
        words.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"[?&]secret=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtpauthSecretPattern();

    [GeneratedRegex(@"-----BEGIN ([A-Z0-9 ]+)-----", RegexOptions.CultureInvariant)]
    private static partial Regex PemLabelPattern();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*://[^/?#@\s]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UserInfoPattern();

    [GeneratedRegex(@"^https?:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebSchemePattern();

    [GeneratedRegex(@"//[^/?#\s]*@", RegexOptions.CultureInvariant)]
    private static partial Regex AnyUserInfoPattern();

    // A port with an @ later in the path is a password holding a slash, or reads as one.
    [GeneratedRegex(@"//[^/?#\s@]*:[^/?#\s@]*/[^?#\s]*@", RegexOptions.CultureInvariant)]
    private static partial Regex SplitUserInfoPattern();

    // pw is matched only at a name's end, since it is part of ordinary words elsewhere.
    [GeneratedRegex(@"[?&;#]([^=&;#]*(pass|pwd|psw)[^=&;#]*|[^=&;#]*pw\]?)=[^&;#]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordPartPattern();

    [GeneratedRegex(@"[A-Za-z0-9+/=]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex GeneratedRunPattern();

    // user:password@host with no scheme, as some tools take a database's address.
    [GeneratedRegex(@"^[^@\s/:]+:[^@\s]*@[^@\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex BareUserInfoPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();
}
