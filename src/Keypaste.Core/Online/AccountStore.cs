using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using Keypaste.Core.Home;

namespace Keypaste.Core.Online;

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

    private const int _lockAttempts = 250;

    // Windows' ERROR_FILE_EXISTS and ERROR_ALREADY_EXISTS: the file is there, which waiting does not change.
    private const int _fileExists = unchecked((int)0x80070050);
    private const int _alreadyExists = unchecked((int)0x800700B7);

    private static readonly TimeSpan _lockWait = TimeSpan.FromMilliseconds(20);

    /// <summary>The clock the waits for the lock and for a file another program holds open run on.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Runs once <see cref="Forget"/> has decided, under its lock and before it removes anything, so a test can try to save a sign-in in that moment.</summary>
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

    /// <summary>Whether a value the service made may stand in a path, a body or a file: base64url or a UUID, at most 64 characters.</summary>
    public static bool IsServiceValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return value.Length is > 0 and <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    /// <summary>Whether <paramref name="email"/> could be an address to sign in with: one <c>@</c> after a name and before a domain with a dot inside it, and no space or control character, as the service checks.</summary>
    public static bool IsEmail(string? email)
    {
        if (email is not { Length: > 2 and <= MaximumEmailLength } || email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return false;
        }

        var at = email.IndexOf('@', StringComparison.Ordinal);
        if (at < 1 || email.IndexOf('@', at + 1, StringComparison.Ordinal) >= 0)
        {
            return false;
        }

        var domain = email[(at + 1)..];
        return domain.Length >= 3 && domain.Contains('.', StringComparison.Ordinal) && domain[0] != '.' && domain[^1] != '.';
    }

    /// <summary>The sign-in, or null when there is none or the file does not read as one.</summary>
    public SignedInAccount? Read()
    {
        RecoverMovedAside();
        return ReadFrom(Path);
    }

    /// <summary>The sign-in as the file holds it, changing nothing, for <c>keypaste doctor</c>.</summary>
    public SignedInAccount? ReadAsIs() => ReadFrom(Path);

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

        var contents = buffer.ToArray();
        using var held = Lock();
        Retrying(() => HomeFiles.Replace(Path, contents));
    }

    /// <summary>Signs this computer out, or only if the sign-in still holds <paramref name="token"/>, so a newer sign-in survives an older one's refusal.</summary>
    /// <remarks>It reads, compares and deletes under the lock <see cref="Save"/> takes, so a sign-in saved meanwhile is never deleted unread and the file is never moved away.</remarks>
    /// <param name="token">The token that was refused, or null to sign out whatever is there.</param>
    /// <returns>Whether a sign-in was removed.</returns>
    public bool Forget(string? token = null)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return false;
            }

            using var held = Lock();
            if (!File.Exists(Path) || (token is not null && !string.Equals(ReadFrom(Path)?.Token, token, StringComparison.Ordinal)))
            {
                return false;
            }

            Deciding?.Invoke();
            Retrying(() => HomeFiles.Delete(Path));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Holds the lock beside the file that orders <see cref="Save"/> and <see cref="Forget"/>, across the app and the CLI, waiting a few seconds for another holder.</summary>
    private FileStream Lock()
    {
        HomeFiles.CreateOwnerOnlyFolder(System.IO.Path.GetDirectoryName(Path)!);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return HomeFiles.Hold(Path + ".lock");
            }
            catch (IOException) when (attempt < _lockAttempts)
            {
                Task.Delay(_lockWait, Clock).GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>Puts back a sign-in an unreleased build moved aside to forget and left there, when no newer one has taken its place.</summary>
    private void RecoverMovedAside()
    {
        try
        {
            var directory = System.IO.Path.GetDirectoryName(Path)!;
            if (File.Exists(Path) || !Directory.Exists(directory))
            {
                return;
            }

            var aside = Directory.GetFiles(directory, System.IO.Path.GetFileName(Path) + ".*.forgetting")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
            if (aside.Count == 0)
            {
                return;
            }

            using var held = Lock();
            if (!File.Exists(Path))
            {
                HomeFiles.MoveWithoutReplacing(aside[0], Path);
                aside.RemoveAt(0);
            }

            foreach (var older in aside)
            {
                HomeFiles.Delete(older);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left as found; the person is asked to sign in again.
        }
    }

    /// <summary>Runs a file change, trying again a few times while another program, such as Windows' indexer or an antivirus, holds the file open.</summary>
    /// <remarks>A token arrives once, so a sign-in lost to a moment's sharing violation could only be had again by a new email. A file already there is no such moment.</remarks>
    private void Retrying(Action change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                change();
                return;
            }
            catch (Exception ex) when (attempt < _attempts && OperatingSystem.IsWindows() && IsMomentary(ex))
            {
                Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), Clock).GetAwaiter().GetResult();
            }
        }
    }

    private static bool IsMomentary(Exception ex) => ex switch
    {
        FileNotFoundException or DirectoryNotFoundException => false,
        IOException io => io.HResult is not (_fileExists or _alreadyExists),
        UnauthorizedAccessException => true,
        _ => false,
    };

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
