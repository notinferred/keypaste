using System.Globalization;
using System.Text.Json;
using Keypaste.Core.Home;

namespace Keypaste.Core.Online;

/// <summary>
/// The sign-ins this computer asked for and has not finished, in <c>account-pending.json</c> under keypaste's home, which the
/// app and the CLI share.
/// </summary>
/// <remarks>
/// A sign-in link is acted on only when its id is here, so a link mailed because somebody else asked to sign in as you finds
/// nothing to confirm (THREATS T-62). Each holds its poll secret, which collects the token once the link is confirmed, so the
/// file is written owner-only, as <c>account.json</c> is. A file that does not read whole reads as empty: the worst a
/// damaged one can do is send the person through the emailed page's code instead.
/// </remarks>
/// <param name="home">keypaste's home, from <see cref="KeypasteHome.Resolve"/>.</param>
/// <param name="clock">What time it is, which drops a sign-in once its link and the collecting grace after it are over.</param>
public sealed class PendingSignIns(string home, TimeProvider clock)
{
    /// <summary>The most sign-ins kept; asking for more drops the oldest.</summary>
    internal const int MaximumKept = 8;

    /// <summary>The largest file read, in bytes.</summary>
    internal const int MaximumBytes = 8 * 1024;

    private const int _lockAttempts = 250;

    // A token confirmed in a link's last moments is still collected this long after it expires, as the service allows.
    private static readonly TimeSpan _collectGrace = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan _lockWait = TimeSpan.FromMilliseconds(20);

    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <summary>The file.</summary>
    public string Path { get; } = KeypasteHome.PendingSignInsPath(home ?? throw new ArgumentNullException(nameof(home)));

    /// <summary>Whether the file holds a sign-in as keypaste writes one, still waiting or over.</summary>
    internal bool HoldsAny => ReadFile().Count > 0;

    /// <summary>The sign-in this computer asked for under <paramref name="id"/>, or null when it asked for none or that one is over.</summary>
    public LoginStarted? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        return Live(ReadFile()).FirstOrDefault(login => string.Equals(login.Id, id, StringComparison.Ordinal));
    }

    /// <summary>Keeps a sign-in this computer just asked for. A file that cannot be written loses only the link's shortcut, so it is said, not thrown.</summary>
    /// <returns>Whether it was kept.</returns>
    public bool Add(LoginStarted login)
    {
        ArgumentNullException.ThrowIfNull(login);

        return Change(kept => [.. kept.Where(other => other.Id != login.Id).TakeLast(MaximumKept - 1), login]);
    }

    /// <summary>Forgets a sign-in that ended: signed in, expired, refused or stopped.</summary>
    /// <returns>Whether it was there.</returns>
    public bool Remove(string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        var removed = false;
        Change(kept =>
        {
            removed = kept.Any(login => login.Id == id);
            return [.. kept.Where(login => login.Id != id)];
        });
        return removed;
    }

    private IEnumerable<LoginStarted> Live(IEnumerable<LoginStarted> logins)
    {
        var now = _clock.GetUtcNow();
        return logins.Where(login => login.ExpiresAt + _collectGrace > now);
    }

    private bool Change(Func<IReadOnlyList<LoginStarted>, IReadOnlyList<LoginStarted>> change)
    {
        try
        {
            using var held = Lock();
            var next = change([.. Live(ReadFile())]);

            if (next.Count == 0)
            {
                if (File.Exists(Path))
                {
                    HomeFiles.Delete(Path);
                }

                return true;
            }

            HomeFiles.Replace(Path, Write(next));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static byte[] Write(IReadOnlyList<LoginStarted> logins)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteStartArray("pending");
            foreach (var login in logins)
            {
                json.WriteStartObject();
                json.WriteString("id", login.Id);
                json.WriteString("poll", login.Poll);
                json.WriteString("code", login.Code);
                json.WriteString("expires_at", login.ExpiresAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private List<LoginStarted> ReadFile()
    {
        byte[] bytes;

        try
        {
            var info = new FileInfo(Path);
            if (!info.Exists || info.Length > MaximumBytes)
            {
                return [];
            }

            bytes = File.ReadAllBytes(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("pending", out var pending)
                || pending.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            List<LoginStarted> read = [];
            foreach (var element in pending.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.Object
                    && Text(element, "id") is { } id && AccountStore.IsServiceValue(id)
                    && Text(element, "poll") is { } poll && AccountStore.IsServiceValue(poll)
                    && Text(element, "code") is { } code
                    && Text(element, "expires_at") is { } expires
                    && DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expiresAt))
                {
                    read.Add(new LoginStarted(id, poll, code, expiresAt));
                }
            }

            return read;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Holds the lock beside the file, across the app and the CLI, waiting a few seconds for another holder.</summary>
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
                Thread.Sleep(_lockWait);
            }
        }
    }
}
