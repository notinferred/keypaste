namespace Keypaste.Model;

/// <summary>The one rule for which fields leave by name: to an agent, a run's reference or a share.</summary>
/// <remarks>
/// A custom field leaves only when it is named like an environment variable
/// (<see cref="EnvConvention.IsEnvNamedField"/>), is no standard name in any case and is none a TOTP is read
/// from, so a field such as <c>Recovery codes</c>, <c>otp</c>, <c>TimeOtp-Secret</c> or <c>KP2A_URL_1</c> never
/// does. A credential request may also name <see cref="Totp"/>, which is no field.
/// </remarks>
public static class CredentialFields
{
    /// <summary>KeePassXC's field, holding an <c>otpauth://totp/</c> URI.</summary>
    public const string OtpField = "otp";

    private const string _keePass2Prefix = "TimeOtp-";

    // KeePass 2's HOTP: HmacOtp-Secret, its -Hex, -Base32 and -Base64 forms, and HmacOtp-Counter. keypaste computes no HOTP code.
    private const string _keePass2HotpPrefix = "HmacOtp-";

    internal const string LegacySeed = "TOTP Seed";
    internal const string LegacySettings = "TOTP Settings";

    /// <summary>
    /// Whether a custom field is one a TOTP is read from: <c>otp</c>, <c>TOTP Seed</c>, <c>TOTP Settings</c>, or one
    /// starting <c>TimeOtp-</c>, matched exactly as KeePassXC and KeePass 2 do.
    /// </summary>
    /// <param name="name">The field's name.</param>
    /// <returns><see langword="true"/> when the one-time code reader reads it.</returns>
    public static bool IsSourceField(string name) =>
        string.Equals(name, OtpField, StringComparison.Ordinal)
        || string.Equals(name, LegacySeed, StringComparison.Ordinal)
        || string.Equals(name, LegacySettings, StringComparison.Ordinal)
        || name.StartsWith(_keePass2Prefix, StringComparison.Ordinal);

    /// <summary>
    /// Whether a custom field holds a one-time-password seed or its settings, which no agent, share or reference is ever given as stored:
    /// a field a TOTP is read from (<see cref="IsSourceField"/>), or KeePass 2's HOTP fields, starting <c>HmacOtp-</c>, which keypaste
    /// computes no code from. 1.0.0 released the HOTP fields as ordinary custom fields.
    /// </summary>
    /// <param name="name">The field's name.</param>
    /// <returns><see langword="true"/> for a seed field.</returns>
    public static bool IsSeedField(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return IsSourceField(name) || name.StartsWith(_keePass2HotpPrefix, StringComparison.Ordinal);
    }

    /// <summary>What a credential request names to be given the item's current TOTP code, never its seed.</summary>
    /// <remarks>Lower-case, so no custom field that leaves by name can be called this.</remarks>
    public const string Totp = "totp";

    /// <summary>What a credential request names to be given one of the item's attachments, by the attachment's own name.</summary>
    /// <remarks>Lower-case, so no custom field that leaves by name can be called this.</remarks>
    public const string Attachment = "attachment";

    /// <summary>Whether a request's word means something other than a custom field called the same: a standard field, the current code or an attachment.</summary>
    /// <param name="field">What a request names.</param>
    /// <returns><see langword="true"/> for one of <see cref="All"/>, <see cref="Totp"/> and <see cref="Attachment"/>.</returns>
    internal static bool IsRequestWord(string field) => IsStandard(field) || field is Totp or Attachment;

    /// <summary>The standard releasable field names, lower-case, in the order the schema lists them.</summary>
    public static IReadOnlyList<string> All { get; } = ["password", "username", "url", "notes"];

    /// <summary>What a releasable field is, completing a sentence such as "the field must be …".</summary>
    public const string Rule = "password, username, url, notes or a custom field named like an environment variable";

    /// <summary>What a credential request may name, completing a sentence such as "the field must be …".</summary>
    public const string RequestRule = "password, username, url, notes, totp or the name of one of the item's custom fields";

    /// <summary>The one-time code seed fields no agent may name, by whole name: <c>otp</c>, <c>TOTP Seed</c> and <c>TOTP Settings</c>.</summary>
    public static IReadOnlyList<string> SeedFieldNames { get; } = [OtpField, LegacySeed, LegacySettings];

    /// <summary>The prefixes of the one-time code seed fields no agent may name: KeePass 2's <c>TimeOtp-</c> and <c>HmacOtp-</c>.</summary>
    public static IReadOnlyList<string> SeedFieldPrefixes { get; } = [_keePass2Prefix, _keePass2HotpPrefix];

    /// <summary>The longest custom field name an agent may ask for.</summary>
    public const int MaximumFieldLength = 128;

    /// <summary>The prefix of KeePassXC's passkey fields.</summary>
    public const string PasskeyPrefix = "KPEX_PASSKEY_";

    /// <summary>Whether a field name is one keypaste releases.</summary>
    /// <param name="field">The field name exactly as it arrived.</param>
    /// <returns><see langword="true"/> for one of <see cref="All"/> or a custom field <see cref="IsCustom"/> accepts.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is null.</exception>
    /// <remarks>Ordinal: <c>Password</c> and <c>URL</c> are neither a standard name as spelled here nor a custom one.</remarks>
    public static bool IsReleasable(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return IsStandard(field) || IsCustom(field);
    }

    /// <summary>Whether a credential request may name this: a field <see cref="IsReleasable"/> accepts, or <see cref="Totp"/>.</summary>
    /// <param name="field">The field name exactly as it arrived.</param>
    /// <returns><see langword="true"/> when the request may go on to be decided.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is null.</exception>
    public static bool IsRequestable(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return IsStandard(field) || IsAgentCustom(field) || string.Equals(field, Totp, StringComparison.Ordinal) || string.Equals(field, Attachment, StringComparison.Ordinal);
    }

    /// <summary>Whether an agent may name this as a custom field: any name an item can hold, whatever its shape, decided then by its category.</summary>
    /// <param name="field">The field name exactly as it arrived.</param>
    /// <returns>
    /// <see langword="false"/> for a standard field's name in any case, a one-time-password seed field (<see cref="IsSeedField"/>), the request words
    /// <see cref="Totp"/> and <see cref="Attachment"/>, and a name empty, over <see cref="MaximumFieldLength"/> or holding a control character.
    /// </returns>
    public static bool IsAgentCustom(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return IsHeldCustom(field)
            && !string.Equals(field, Totp, StringComparison.Ordinal)
            && !string.Equals(field, Attachment, StringComparison.Ordinal);
    }

    /// <summary>Whether a person may pick this custom field out of an item: any name <see cref="IsAgentCustom"/> accepts, and one that is a request word, which here names the field itself.</summary>
    /// <param name="field">The custom field's name.</param>
    /// <returns><see langword="false"/> for a standard field's name in any case, a one-time-password seed field, and a name empty, over <see cref="MaximumFieldLength"/> or holding a control character.</returns>
    internal static bool IsHeldCustom(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return field.Length is > 0 and <= MaximumFieldLength
            && !field.Any(char.IsControl)
            && !FieldNameRules.IsStandard(field)
            && !IsSeedField(field);
    }

    /// <summary>Whether a field name is one of <see cref="All"/>, spelled exactly.</summary>
    /// <param name="field">The field name.</param>
    /// <returns><see langword="true"/> for <c>password</c>, <c>username</c>, <c>url</c> or <c>notes</c>.</returns>
    public static bool IsStandard(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return All.Contains(field, StringComparer.Ordinal);
    }

    /// <summary>Whether a field name is a custom field keypaste releases.</summary>
    /// <param name="field">The field name.</param>
    /// <returns><see langword="true"/> when it is env-named, no standard name in any case and no one-time-password seed field.</returns>
    public static bool IsCustom(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return EnvConvention.IsEnvNamedField(field) && !FieldNameRules.IsStandard(field) && !IsSeedField(field);
    }

    /// <summary>Whether a field is one of a passkey's.</summary>
    /// <param name="field">The field's name.</param>
    /// <returns>Whether it starts with <see cref="PasskeyPrefix"/>, in any case.</returns>
    public static bool IsPasskey(string field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return field.StartsWith(PasskeyPrefix, StringComparison.OrdinalIgnoreCase);
    }
}
