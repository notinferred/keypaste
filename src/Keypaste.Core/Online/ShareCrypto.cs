using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace Keypaste.Core.Online;

/// <summary>One field of a shared item, as the recipient's keypaste shows it.</summary>
/// <param name="Name">
/// The field's name: <c>username</c>, <c>password</c>, <c>url</c> or <c>notes</c> for a standard field, which
/// <see cref="FieldNameRules.IsStandard"/> keeps any custom field from being called, else the custom field's own name.
/// </param>
/// <param name="Value">The field's value.</param>
/// <param name="Type">
/// The field's type, which decides whether the recipient's keypaste masks it until shown and keeps it protected; a standard field's is
/// fixed (<see cref="StandardType"/>).
/// </param>
public sealed record ShareField(string Name, string Value, FieldType Type)
{
    /// <summary>The standard fields, by the name a share gives them.</summary>
    public static readonly IReadOnlyList<string> Standard = ["username", "password", "url", "notes"];

    /// <summary>Whether this is a standard field rather than a custom one.</summary>
    public bool IsStandard => Standard.Contains(Name, StringComparer.Ordinal);

    /// <summary>Whether a field written from it is protected, as a new field of its type is.</summary>
    public bool Protected => FieldWrite.ProtectsNew(Type);

    /// <summary>Whether its value is masked until the person shows it: every type but those a person can be shown.</summary>
    public bool Masked => FieldWrite.ProtectsNew(Type);

    /// <summary>The fixed type of a field shared under a standard name: the username Text, the password Secret, the URL URL and the notes Note.</summary>
    /// <param name="name">One of <see cref="Standard"/>.</param>
    /// <returns>Its type.</returns>
    public static FieldType StandardType(string name) => FieldTypes.OfRequest(name, ItemKind.None, stored: null, isProtected: false);

    /// <summary>
    /// A field from a link that declares its type: the stricter of the sender's type and the type this computer gives it, a standard field's
    /// fixed type or the guesser's, so a type chosen elsewhere never loosens what keypaste would keep here.
    /// </summary>
    /// <param name="name">The field's name.</param>
    /// <param name="value">Its value.</param>
    /// <param name="declared">The type the link declares.</param>
    /// <returns>The field, typed.</returns>
    /// <remarks>A declared Reference holds only while the value is a whole reference, as a stored one does; otherwise the guess decides.</remarks>
    public static ShareField Declared(string name, string value, FieldType declared)
    {
        var guessed = Untyped(name, value, FieldWrite.ProtectsNew(declared)).Type;

        return declared == FieldType.Reference && !FieldReferences.IsReference(value)
            ? new(name, value, guessed)
            : new(name, value, FieldTypes.Stricter(declared, guessed));
    }

    /// <summary>
    /// A field from a link sealed before fields carried their type: a standard field's fixed type, else the type guessed from its name, value
    /// and whether it was protected, safe-first.
    /// </summary>
    /// <param name="name">The field's name.</param>
    /// <param name="value">Its value.</param>
    /// <param name="isProtected">Whether the link said it was protected.</param>
    /// <returns>The field, typed.</returns>
    public static ShareField Untyped(string name, string value, bool isProtected) =>
        new(name, value, Standard.Contains(name, StringComparer.Ordinal) ? StandardType(name) : FieldTypeGuesser.Guess(name, value, isProtected));

    /// <inheritdoc/>
    public override string ToString() => $"ShareField {{ Name = {Name}, Value = (redacted), Type = {Type} }}";
}

/// <summary>What a share link opens to: a title and the fields chosen, encrypted before it leaves.</summary>
/// <remarks>
/// Sealed as payload version 2, whose fields each say whether they are protected, which keypaste 1.0.1 and 1.0.2 read, and carry
/// their type, which those leave unread. A field without a type, as versions 1 and 2 were sealed before fields had one, is typed by
/// <see cref="ShareField.Untyped"/> until its link expires; version 1 protected only the password.
/// </remarks>
/// <param name="Title">The entry's title.</param>
/// <param name="Fields">The shared fields, in order.</param>
/// <param name="Created">When the share was made.</param>
public sealed record SharePayload(string Title, IReadOnlyList<ShareField> Fields, DateTimeOffset Created)
{
    /// <inheritdoc/>
    public override string ToString() => $"SharePayload {{ Title = {Title}, Fields = {Fields.Count} (redacted) }}";
}

/// <summary>A sealed share: the envelope the server keeps and the key only the link carries.</summary>
/// <param name="Envelope">The JSON envelope, holding ciphertext and no key.</param>
/// <param name="Key">The link key, base64url.</param>
/// <param name="HasPassphrase">Whether opening it also needs a passphrase.</param>
public sealed record SealedShare(string Envelope, string Key, bool HasPassphrase)
{
    /// <inheritdoc/>
    public override string ToString() => $"SealedShare {{ HasPassphrase = {HasPassphrase}, Key = (redacted) }}";
}

/// <summary>
/// Seals a share for keypaste to open: AES-256-GCM under a key derived from the link's key and,
/// when one is given, a passphrase. The recipient's keypaste is the other half; the page at
/// share.keypaste.com only hands the link to it.
/// </summary>
/// <remarks>
/// PBKDF2 rather than Argon2 because 1.0.0's recipient derived the key with WebCrypto, which has no
/// Argon2, and the envelope keeps its format. The key-derivation parameters are bound into the additional data, so a server that
/// lowers the iterations or swaps the salt breaks decryption instead of weakening it.
/// </remarks>
public static class ShareCrypto
{
    /// <summary>PBKDF2-SHA256 iterations for a passphrase.</summary>
    public const int Pbkdf2Iterations = 600_000;

    /// <summary>The largest plaintext a share carries, in UTF-8 bytes.</summary>
    public const int MaximumPlaintextBytes = 16 * 1024;

    internal const int KeyBytes = 32;
    internal const int IvBytes = 12;
    internal const int SaltBytes = 16;
    internal const int TagBytes = 16;
    internal const int MinimumIterations = 1;
    internal const int MaximumIterations = 10_000_000;

    /// <summary>The first code point Unicode's NFC quick check does not answer "yes" for.</summary>
    /// <remarks>
    /// keypaste runs with invariant globalization, where .NET does not normalize, and the viewer
    /// normalizes to NFC. Every string below this point is already NFC, so both sides derive the
    /// same key from it; anything else is refused rather than sealed under a key the page cannot
    /// reproduce.
    /// </remarks>
    private const char _firstNonNfcStable = '̀';

    private const string _kdfName = "PBKDF2-SHA256";

    /// <summary>Why a share that was decrypted, or its envelope, can't be read when a later keypaste made it.</summary>
    internal const string NewerPayload = "a newer keypaste made this share";

    /// <summary>The payload version sealed: 2, whose fields each say whether they are protected and carry their type.</summary>
    /// <remarks>The envelope stays version 1, so the share service, which reads only the envelope, keeps every link it holds.</remarks>
    internal const int PayloadVersion = 2;

    /// <summary>Whether a payload fits in <see cref="MaximumPlaintextBytes"/>.</summary>
    public static bool Fits(SharePayload payload) => Size(payload) <= MaximumPlaintextBytes;

    /// <summary>How many bytes a payload seals to before encryption, which <see cref="MaximumPlaintextBytes"/> bounds.</summary>
    public static int Size(SharePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var buffer = Plaintext(payload);
        var length = buffer.WrittenCount;
        buffer.Clear();

        return length;
    }

    /// <summary>Whether a new link can be sealed with a passphrase: the viewer derives the same key from it, and every character shows.</summary>
    /// <remarks>Refused otherwise, with <see cref="PassphraseRule"/> as the reason. Opening asks nothing of it, so a link sealed before still opens.</remarks>
    public static bool AcceptsPassphrase(ReadOnlySpan<char> passphrase)
    {
        foreach (var c in passphrase)
        {
            // One typed or pasted unseen, such as a no-break space, is a passphrase the recipient can't type again.
            if (c >= _firstNonNfcStable || (c != ' ' && char.GetUnicodeCategory(c) is (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.SpaceSeparator)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>What <see cref="AcceptsPassphrase"/> requires, as a person reads it.</summary>
    public const string PassphraseRule = "a passphrase can use Latin letters, digits, spaces and punctuation only, with no hidden characters";

    /// <summary>Seals a payload under a fresh link key, IVs and salt.</summary>
    /// <param name="payload">What to share.</param>
    /// <param name="passphrase">The passphrase, or an empty span for none.</param>
    /// <returns>The envelope and the key.</returns>
    /// <exception cref="ArgumentException">The payload does not <see cref="Fits"/>, or the passphrase is not accepted.</exception>
    public static SealedShare Seal(SharePayload payload, ReadOnlySpan<char> passphrase)
    {
        Span<byte> key = stackalloc byte[KeyBytes];
        Span<byte> iv = stackalloc byte[IvBytes];
        Span<byte> checkIv = stackalloc byte[IvBytes];
        Span<byte> salt = stackalloc byte[SaltBytes];
        RandomNumberGenerator.Fill(key);
        RandomNumberGenerator.Fill(iv);
        RandomNumberGenerator.Fill(checkIv);
        RandomNumberGenerator.Fill(salt);

        try
        {
            return Seal(payload, passphrase, key, iv, checkIv, salt, Pbkdf2Iterations);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Seals with every random input supplied, for the cross-language vector.</summary>
    internal static SealedShare Seal(
        SharePayload payload,
        ReadOnlySpan<char> passphrase,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> iv,
        ReadOnlySpan<byte> checkIv,
        ReadOnlySpan<byte> salt,
        int iterations)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (!Fits(payload))
        {
            throw new ArgumentException($"a share holds at most {MaximumPlaintextBytes} bytes", nameof(payload));
        }

        if (!AcceptsPassphrase(passphrase))
        {
            throw new ArgumentException(PassphraseRule, nameof(passphrase));
        }

        var kdf = passphrase.IsEmpty ? null : new Kdf(iterations, Base64Url.EncodeToString(salt));
        var plaintext = Plaintext(payload);
        var ciphertext = new byte[plaintext.WrittenCount + TagBytes];
        var check = new byte[TagBytes];
        Span<byte> cek = stackalloc byte[KeyBytes];

        try
        {
            DeriveContentKey(key, passphrase, kdf, cek);

            using var aes = new AesGcm(cek, TagBytes);
            aes.Encrypt(
                iv,
                plaintext.WrittenSpan,
                ciphertext.AsSpan(0, plaintext.WrittenCount),
                ciphertext.AsSpan(plaintext.WrittenCount),
                Aad(kdf));
            aes.Encrypt(checkIv, ReadOnlySpan<byte>.Empty, Span<byte>.Empty, check, "keypaste-share-check:v1"u8);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cek);
            plaintext.Clear();
        }

        var envelope = WriteEnvelope(kdf, iv, ciphertext, checkIv, check);
        return new SealedShare(envelope, Base64Url.EncodeToString(key), kdf is not null);
    }

    /// <summary>Opens an envelope with its link key and passphrase.</summary>
    /// <param name="envelope">The envelope as the server stores it.</param>
    /// <param name="key">The link key, base64url.</param>
    /// <param name="passphrase">The passphrase, or empty.</param>
    /// <param name="payload">What was shared, on success.</param>
    /// <param name="error">Why it did not open, or empty.</param>
    /// <remarks>keypaste's own job: the share page offers to open the link in keypaste and never decrypts it.</remarks>
    public static bool TryOpen(
        string envelope,
        string key,
        ReadOnlySpan<char> passphrase,
        [NotNullWhen(true)] out SharePayload? payload,
        out string error) => TryOpen(envelope, key, passphrase, out payload, out error, out _);

    /// <summary>Opens an envelope as <see cref="TryOpen(string, string, ReadOnlySpan{char}, out SharePayload?, out string)"/> does, deriving its key once.</summary>
    /// <param name="envelope">The envelope as the server stores it.</param>
    /// <param name="key">The link key, base64url.</param>
    /// <param name="passphrase">The passphrase, or empty.</param>
    /// <param name="payload">What was shared, on success.</param>
    /// <param name="error">Why it did not open, or empty.</param>
    /// <param name="checkRefused">
    /// Whether the envelope's check refused the key and passphrase, so the passphrase is mistyped or the link incomplete,
    /// rather than the envelope altered; told from the same derived key, since a passphrase's derivation is the slow part.
    /// </param>
    public static bool TryOpen(
        string envelope,
        string key,
        ReadOnlySpan<char> passphrase,
        [NotNullWhen(true)] out SharePayload? payload,
        out string error,
        out bool checkRefused)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(key);

        payload = null;
        checkRefused = false;

        if (!TryParse(envelope, requireCiphertext: true, out var parsed, out error)
            || !TryKey(key, parsed, passphrase, out var keyBytes, out error))
        {
            return false;
        }

        var ciphertext = parsed.Ciphertext!;
        var plaintext = new byte[ciphertext.Length - TagBytes];
        Span<byte> cek = stackalloc byte[KeyBytes];

        try
        {
            DeriveContentKey(keyBytes, passphrase, parsed.Kdf, cek);

            using var aes = new AesGcm(cek, TagBytes);
            aes.Decrypt(
                parsed.Iv!,
                ciphertext.AsSpan(0, plaintext.Length),
                ciphertext.AsSpan(plaintext.Length),
                plaintext,
                Aad(parsed.Kdf));

            if (!TryReadPayload(plaintext, out payload, out var newer))
            {
                error = newer ? NewerPayload : "the share opened but does not hold a payload keypaste made";
                return false;
            }

            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            error = "the share could not be decrypted: the key or passphrase is wrong, or it was altered";
            checkRefused = !CheckOpens(parsed, cek);
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cek);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    private static bool CheckOpens(Envelope parsed, ReadOnlySpan<byte> cek)
    {
        try
        {
            using var aes = new AesGcm(cek, TagBytes);
            aes.Decrypt(parsed.CheckIv, ReadOnlySpan<byte>.Empty, parsed.Check, Span<byte>.Empty, "keypaste-share-check:v1"u8);
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            return false;
        }
    }

    /// <summary>Whether opening an envelope needs a passphrase, as its key derivation says; false for one that does not parse.</summary>
    public static bool NeedsPassphrase(string envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        return TryParse(envelope, requireCiphertext: false, out var parsed, out _) && parsed.Kdf is not null;
    }

    /// <summary>Whether a key and passphrase open an envelope, judged from its check alone.</summary>
    /// <remarks>
    /// The service sends the check only with an open, which spends a view (THREATS T-33), so this tells a mistyped
    /// passphrase from an altered envelope once the envelope is in hand, and a passphrase is tried again without another view.
    /// </remarks>
    public static bool TryCheck(string envelope, string key, ReadOnlySpan<char> passphrase, out string error)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(key);

        if (!TryParse(envelope, requireCiphertext: false, out var parsed, out error)
            || !TryKey(key, parsed, passphrase, out var keyBytes, out error))
        {
            return false;
        }

        Span<byte> cek = stackalloc byte[KeyBytes];

        try
        {
            DeriveContentKey(keyBytes, passphrase, parsed.Kdf, cek);
            if (CheckOpens(parsed, cek))
            {
                return true;
            }

            error = "the key or passphrase does not open this share";
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cek);
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    private static void DeriveContentKey(ReadOnlySpan<byte> key, ReadOnlySpan<char> passphrase, Kdf? kdf, Span<byte> cek)
    {
        if (kdf is null)
        {
            HKDF.DeriveKey(HashAlgorithmName.SHA256, key, cek, ReadOnlySpan<byte>.Empty, "keypaste share v1"u8);
            return;
        }

        Span<byte> material = stackalloc byte[KeyBytes * 2];
        Span<byte> salt = stackalloc byte[SaltBytes];

        try
        {
            key.CopyTo(material);
            Base64Url.DecodeFromChars(kdf.Salt, salt);
            Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, material[KeyBytes..], kdf.Iterations, HashAlgorithmName.SHA256);
            HKDF.DeriveKey(HashAlgorithmName.SHA256, material, cek, ReadOnlySpan<byte>.Empty, "keypaste share v1 passphrase"u8);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(material);
        }
    }

    private static byte[] Aad(Kdf? kdf) => Encoding.UTF8.GetBytes(kdf is null
        ? "keypaste-share:v1:none"
        : string.Create(CultureInfo.InvariantCulture, $"keypaste-share:v1:pbkdf2-sha256:{kdf.Iterations}:{kdf.Salt}"));

    private static ArrayBufferWriter<byte> Plaintext(SharePayload payload)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using var json = new Utf8JsonWriter(buffer);

        json.WriteStartObject();
        json.WriteNumber("v", PayloadVersion);
        json.WriteString("title", payload.Title);
        json.WriteStartArray("fields");
        foreach (var field in payload.Fields)
        {
            json.WriteStartObject();
            json.WriteString("name", field.Name);
            json.WriteString("value", field.Value);
            json.WriteBoolean("protected", field.Protected);
            json.WriteString("type", FieldTypes.Token(field.Type));
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteString("created", payload.Created.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        json.WriteEndObject();
        json.Flush();

        return buffer;
    }

    private static bool TryReadPayload(byte[] plaintext, [NotNullWhen(true)] out SharePayload? payload, out bool newer)
    {
        payload = null;
        newer = false;

        try
        {
            using var document = JsonDocument.Parse(plaintext);
            var root = document.RootElement;

            newer = IsLaterThan(root, PayloadVersion);

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v is not (1 or PayloadVersion)
                || !root.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("created", out var created) || created.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(created.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
            {
                return false;
            }

            List<ShareField> read = [];
            foreach (var field in fields.EnumerateArray())
            {
                if (field.ValueKind != JsonValueKind.Object
                    || !field.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                    || !field.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                if (v == PayloadVersion && field.TryGetProperty("type", out var token))
                {
                    if (token.ValueKind != JsonValueKind.String)
                    {
                        return false;
                    }

                    // A type this build does not know counts as a Secret.
                    read.Add(ShareField.Declared(name.GetString()!, value.GetString()!, FieldTypes.TryParse(token.GetString(), out var type) ? type : FieldType.Secret));
                    continue;
                }

                bool isProtected;
                if (v == 1)
                {
                    isProtected = name.GetString() == "password";
                }
                else if (field.TryGetProperty("protected", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    isProtected = flag.GetBoolean();
                }
                else
                {
                    return false;
                }

                read.Add(ShareField.Untyped(name.GetString()!, value.GetString()!, isProtected));
            }

            payload = new SharePayload(title.GetString()!, read, when);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            // A text that is none, such as half a character, is the InvalidOperationException.
            return false;
        }
    }

    private static string WriteEnvelope(Kdf? kdf, ReadOnlySpan<byte> iv, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> checkIv, ReadOnlySpan<byte> check)
    {
        var buffer = new ArrayBufferWriter<byte>(ciphertext.Length * 2);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("v", 1);
            json.WriteString("alg", "A256GCM");
            if (kdf is null)
            {
                json.WriteNull("kdf");
            }
            else
            {
                json.WriteStartObject("kdf");
                json.WriteString("name", _kdfName);
                json.WriteNumber("iterations", kdf.Iterations);
                json.WriteString("salt", kdf.Salt);
                json.WriteEndObject();
            }

            json.WriteString("iv", Base64Url.EncodeToString(iv));
            json.WriteString("ct", Base64Url.EncodeToString(ciphertext));
            json.WriteString("check_iv", Base64Url.EncodeToString(checkIv));
            json.WriteString("check", Base64Url.EncodeToString(check));
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static bool TryParse(string envelope, bool requireCiphertext, [NotNullWhen(true)] out Envelope? parsed, out string error)
    {
        parsed = null;
        error = "the share's envelope is not one keypaste made";

        try
        {
            using var document = JsonDocument.Parse(envelope);
            var root = document.RootElement;

            if (IsLaterThan(root, 1))
            {
                error = NewerPayload;
                return false;
            }

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1
                || !root.TryGetProperty("alg", out var alg) || alg.ValueKind != JsonValueKind.String || alg.GetString() != "A256GCM"
                || !TryBytes(root, "check_iv", IvBytes, out var checkIv)
                || !TryBytes(root, "check", TagBytes, out var check)
                || !TryKdf(root, out var kdf))
            {
                return false;
            }

            byte[]? iv = null;
            byte[]? ciphertext = null;
            if (requireCiphertext
                && (!TryBytes(root, "iv", IvBytes, out iv) || !TryBytes(root, "ct", null, out ciphertext) || ciphertext.Length < TagBytes))
            {
                return false;
            }

            parsed = new Envelope(iv, ciphertext, checkIv, check, kdf);
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsLaterThan(JsonElement root, int known) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("v", out var version) && version.ValueKind == JsonValueKind.Number && version.GetDouble() > known;

    private static bool TryKdf(JsonElement root, out Kdf? kdf)
    {
        kdf = null;

        if (!root.TryGetProperty("kdf", out var element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String || name.GetString() != _kdfName
            || !element.TryGetProperty("iterations", out var iterations) || !iterations.TryGetInt32(out var count)
            || count is < MinimumIterations or > MaximumIterations
            || !TryBytes(element, "salt", SaltBytes, out _))
        {
            return false;
        }

        kdf = new Kdf(count, element.GetProperty("salt").GetString()!);
        return true;
    }

    private static bool TryBytes(JsonElement parent, string name, int? length, [NotNullWhen(true)] out byte[]? bytes)
    {
        bytes = null;

        if (!parent.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = element.GetString()!;
        if (!IsBase64Url(text, length))
        {
            return false;
        }

        bytes = Base64Url.DecodeFromChars(text);
        return true;
    }

    private static bool TryKey(string key, Envelope envelope, ReadOnlySpan<char> passphrase, out byte[] keyBytes, out string error)
    {
        keyBytes = [];

        if (!IsBase64Url(key, KeyBytes))
        {
            error = "the link's key is incomplete";
            return false;
        }

        if (envelope.Kdf is not null && passphrase.IsEmpty)
        {
            error = "this share needs its passphrase";
            return false;
        }

        keyBytes = Base64Url.DecodeFromChars(key);
        error = string.Empty;
        return true;
    }

    /// <summary>Whether text is unpadded base64url, decoding to <paramref name="bytes"/> bytes when that is given.</summary>
    internal static bool IsBase64Url(ReadOnlySpan<char> text, int? bytes)
    {
        foreach (var c in text)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                return false;
            }
        }

        return Base64Url.IsValid(text, out var decoded)
            && (bytes is not { } exact || (decoded == exact && text.Length == Base64Url.GetEncodedLength(exact)));
    }

    private sealed record Kdf(int Iterations, string Salt);

    private sealed record Envelope(byte[]? Iv, byte[]? Ciphertext, byte[] CheckIv, byte[] Check, Kdf? Kdf);
}
