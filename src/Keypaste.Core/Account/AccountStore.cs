using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using Keypaste.Core.Audit;

namespace Keypaste.Core.Account;

/// <summary>The keypaste account this computer is signed in to.</summary>
/// <param name="AccountId">The account's id, as the service made it.</param>
/// <param name="Email">The address it signs in with, which the screens show.</param>
/// <param name="Token">The bearer that makes share links as this account; it reads no vault and carries no key.</param>
/// <param name="IssuedAt">When this computer was signed in.</param>
public sealed record SignedInAccount(string AccountId, string Email, string Token, DateTimeOffset IssuedAt)
{
    /// <inheritdoc/>
    public override string ToString() => $"SignedInAccount {{ AccountId = {AccountId}, Email = {Email}, Token = (redacted), IssuedAt = {IssuedAt:O} }}";
}

/// <summary>
/// The sign-in in <c>account.json</c> under keypaste's home, which the app and the CLI share through <c>KEYPASTE_HOME</c>.
/// </summary>
/// <remarks>
/// The file holds a bearer, so it is written owner-only through <see cref="HomeFiles"/>. A file that does not read as
/// a whole sign-in reads as signed out: the worst a damaged file can do is ask the person to sign in again.
/// </remarks>
/// <param name="home">keypaste's home, from <see cref="KeypasteHome.Resolve"/>.</param>
public sealed class AccountStore(string home)
{
    /// <summary>What every token the service issues starts with.</summary>
    public const string TokenPrefix = "kpa_";

    /// <summary>The largest file read, in bytes.</summary>
    internal const int MaximumBytes = 4 * 1024;

    /// <summary>The longest address kept, as mail allows.</summary>
    public const int MaximumEmailLength = 254;

    private const int _tokenBytes = 32;

    private const int _attempts = 5;

    /// <summary>Runs once <see cref="Forget"/> has decided and before it removes anything, so a test can save a sign-in in that moment.</summary>
    internal Action? Deciding { get; init; }

    /// <summary>The file.</summary>
    public string Path { get; } = KeypasteHome.AccountPath(home ?? throw new ArgumentNullException(nameof(home)));

    /// <summary>Whether <paramref name="token"/> has the shape the service issues: <see cref="TokenPrefix"/> and 32 bytes in base64url.</summary>
    public static bool IsToken(string? token)
    {
        if (token is null || !token.StartsWith(TokenPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var encoded = token.AsSpan(TokenPrefix.Length);
        Span<byte> decoded = stackalloc byte[_tokenBytes + 2];
        return encoded.Length == Base64Url.GetEncodedLength(_tokenBytes)
            && Base64Url.TryDecodeFromChars(encoded, decoded, out var written)
            && written == _tokenBytes;
    }

    /// <summary>Whether <paramref name="email"/> could be an address to sign in with: one <c>@</c> after a name and before a domain with a dot inside it, and no space or control character, as the service checks.</summary>
    public static bool IsEmail(string? email)
    {
        if (email is not { Length: > 2 and <= MaximumEmailLength } || email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return false;
        }

        var at = email.IndexOf('@', StringComparison.Ordinal);
        if (at < 1 || email.IndexOf('@', at + 1) >= 0)
        {
            return false;
        }

        var domain = email[(at + 1)..];
        return domain.Length >= 3 && domain.Contains('.', StringComparison.Ordinal) && domain[0] != '.' && domain[^1] != '.';
    }

    /// <summary>The sign-in, or null when there is none or the file does not read as one.</summary>
    public SignedInAccount? Read() => ReadFrom(Path);

    private static SignedInAccount? ReadFrom(string path)
    {
        byte[] bytes;

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaximumBytes)
            {
                return null;
            }

            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !TryString(root, "account", out var account) || !Guid.TryParse(account, out _)
                || !TryString(root, "email", out var email) || !IsEmail(email)
                || !TryString(root, "token", out var token) || !IsToken(token)
                || !TryString(root, "issued_at", out var issued)
                || !DateTimeOffset.TryParse(issued, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var issuedAt))
            {
                return null;
            }

            return new SignedInAccount(account, email, token, issuedAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Signs this computer in, in place of any sign-in before.</summary>
    /// <exception cref="ArgumentException">The sign-in is not one <see cref="Read"/> would read back.</exception>
    public void Save(SignedInAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);

        if (!Guid.TryParse(account.AccountId, out _) || !IsEmail(account.Email) || !IsToken(account.Token))
        {
            throw new ArgumentException("not a sign-in the service issues", nameof(account));
        }

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("account", account.AccountId);
            json.WriteString("email", account.Email);
            json.WriteString("token", account.Token);
            json.WriteString("issued_at", account.IssuedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            json.WriteEndObject();
        }

        HomeFiles.CreateOwnerOnlyFolder(System.IO.Path.GetDirectoryName(Path)!);
        var contents = buffer.ToArray();
        Retrying(() => HomeFiles.Replace(Path, contents));
    }

    /// <summary>Signs this computer out, or only if the sign-in still holds <paramref name="token"/>, so a newer sign-in survives an older one's refusal.</summary>
    /// <remarks>
    /// The file is moved aside before it is read, so a sign-in saved meanwhile lands beside it rather than being deleted
    /// unread; one that is not the token's goes back unless a newer sign-in took its place, which wins.
    /// </remarks>
    /// <param name="token">The token that was refused, or null to sign out whatever is there.</param>
    /// <returns>Whether a sign-in was removed.</returns>
    public bool Forget(string? token = null)
    {
        var aside = Path + "." + Guid.NewGuid().ToString("N") + ".forgetting";

        try
        {
            if (!File.Exists(Path))
            {
                return false;
            }

            Retrying(() => HomeFiles.MoveWithoutReplacing(Path, aside));

            var ours = token is null || string.Equals(ReadFrom(aside)?.Token, token, StringComparison.Ordinal);
            Deciding?.Invoke();

            if (ours)
            {
                Retrying(() => HomeFiles.Delete(aside));
                return true;
            }

            try
            {
                Retrying(() => HomeFiles.MoveWithoutReplacing(aside, Path));
            }
            catch (IOException) when (File.Exists(Path))
            {
                HomeFiles.Delete(aside);
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Runs a file change, trying again a few times while another program, such as Windows' indexer or an antivirus, holds the file open.</summary>
    /// <remarks>A token arrives once, so a sign-in lost to a moment's sharing violation could only be had again by a new email.</remarks>
    private static void Retrying(Action change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                change();
                return;
            }
            catch (IOException ex) when (attempt < _attempts && ex is not (FileNotFoundException or DirectoryNotFoundException) && OperatingSystem.IsWindows())
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(50 * attempt));
            }
        }
    }

    private static bool TryString(JsonElement root, string name, out string value)
    {
        value = string.Empty;

        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString()!;
        return true;
    }
}
