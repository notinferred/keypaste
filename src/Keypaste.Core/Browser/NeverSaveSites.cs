using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Keypaste.Core.Web;

namespace Keypaste.Core.Browser;

/// <summary>A site where keypaste's extension never offers to save a login, and when the person chose that.</summary>
/// <param name="Site">The site's registrable domain, or the host itself when it has none.</param>
/// <param name="Added">When the person chose it.</param>
public sealed record NeverSaveSite(string Site, DateTimeOffset Added);

/// <summary>The sites as one read of the file gave them.</summary>
/// <param name="Sites">The sites, the last added first.</param>
public sealed record NeverSaveList(IReadOnlyList<NeverSaveSite> Sites)
{
    private const int _fingerprintLength = 16;

    /// <summary>A short name for exactly these sites, whatever their dates, so an extension asks for the list only when it changed.</summary>
    public string Fingerprint { get; } = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
        string.Join('\n', Sites.Select(listed => listed.Site).Order(StringComparer.Ordinal)))))[.._fingerprintLength];

    /// <summary>Whether text is written as a <see cref="Fingerprint"/> is.</summary>
    /// <param name="text">The text.</param>
    /// <returns>True when it is.</returns>
    public static bool IsFingerprint(string text) => text?.Length == _fingerprintLength && text.All(char.IsAsciiHexDigitLower);

    /// <summary>Whether a page's host is on one of the sites.</summary>
    /// <param name="host">The host, as <see cref="WebOrigin.Host"/> gives it.</param>
    /// <returns>True when it is a listed site or a name under one; an address or a single label covers only itself.</returns>
    public bool Covers(string host)
    {
        ArgumentNullException.ThrowIfNull(host);

        return Sites.Any(listed => string.Equals(host, listed.Site, StringComparison.Ordinal)
            || (listed.Site.Contains('.', StringComparison.Ordinal) && host.EndsWith("." + listed.Site, StringComparison.Ordinal)));
    }
}

/// <summary>
/// The sites where keypaste's extension never offers to save, one list for every browser paired on this computer, kept in
/// <see cref="FileName"/> in keypaste's home and in no vault, readable by whatever can read that folder (THREATS.md T-24).
/// </summary>
/// <remarks>
/// A file that can't be read, or holds anything this class doesn't write, is never written over, so no choice in it is lost.
/// </remarks>
/// <param name="path">The file.</param>
public sealed class NeverSaveSites(string path)
{
    /// <summary>The file's name in keypaste's home.</summary>
    public const string FileName = "never-save.json";

    /// <summary>The most sites kept.</summary>
    public const int MaximumCount = 1000;

    /// <summary>The most characters the sites' names have together, so the whole list fits one frame of the owner's pipe.</summary>
    public const int MaximumCharacters = 48 * 1024;

    private const int _longestHost = 253;
    private const int _largestFile = 256 * 1024;
    private const string _timestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    private static readonly TimeSpan _lockWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _lockRetry = TimeSpan.FromMilliseconds(50);
    private static readonly JsonDocumentOptions _strict = new() { AllowDuplicateProperties = false };

    /// <summary>The file.</summary>
    public string Path { get; } = System.IO.Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path)));

    /// <summary>The list in a keypaste home.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <returns>The list.</returns>
    public static NeverSaveSites In(string home) => new(System.IO.Path.Combine(home, FileName));

    /// <summary>The site a choice made on a page is kept for.</summary>
    /// <param name="address">The page's scheme and host, <c>https://example.com</c>, and nothing after them.</param>
    /// <param name="site">The site, or null.</param>
    /// <returns>Whether the address is one.</returns>
    public static bool TryReadSite(string address, [NotNullWhen(true)] out string? site)
    {
        site = OriginOf(address)?.SiteOrHost;
        return site is not null;
    }

    /// <summary>Reads the list.</summary>
    /// <returns>The list, empty when there is no file; null when the file can't be read or isn't as this class writes it.</returns>
    public NeverSaveList? Read()
    {
        byte[] bytes;

        try
        {
            using var file = File.OpenRead(Path);

            if (file.Length > _largestFile)
            {
                return null;
            }

            bytes = new byte[file.Length];
            file.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new NeverSaveList([]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(bytes, _strict);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || root.GetPropertyCount() != 2
                || !root.TryGetProperty("v", out var version) || !version.TryGetInt32(out var v) || v != 1
                || !root.TryGetProperty("sites", out var rows) || rows.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var sites = new List<NeverSaveSite>(rows.GetArrayLength());

            foreach (var row in rows.EnumerateArray())
            {
                if (ReadSite(row) is not { } listed)
                {
                    return null;
                }

                sites.Add(listed);
            }

            return Fits(sites) && sites.DistinctBy(listed => listed.Site, StringComparer.Ordinal).Count() == sites.Count
                ? Ordered(sites)
                : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Adds a site, or, for one already listed, keeps the earlier of its two dates.</summary>
    /// <param name="address">The page's scheme and host, as <see cref="TryReadSite"/> takes them.</param>
    /// <param name="added">When the person chose it; a time still to come counts as <paramref name="now"/>.</param>
    /// <param name="now">The time now.</param>
    /// <param name="problem">Why it isn't listed, naming no site, or empty.</param>
    /// <returns>Whether the site is listed.</returns>
    public bool TryAdd(string address, DateTimeOffset added, DateTimeOffset now, out string problem)
    {
        if (!TryReadSite(address, out var site))
        {
            problem = "the address is not a web page's scheme and host alone";
            return false;
        }

        var chosen = new NeverSaveSite(site, Truncated(added > now ? now : added));

        return TryChange(
            sites =>
            {
                var listed = sites.FirstOrDefault(kept => string.Equals(kept.Site, site, StringComparison.Ordinal));

                return listed is null ? [.. sites, chosen]
                    : listed.Added <= chosen.Added ? sites
                    : [.. sites.Where(kept => kept != listed), chosen];
            },
            out problem);
    }

    /// <summary>Removes a site, so the extension may offer to save there again.</summary>
    /// <param name="site">The site, as the list names it.</param>
    /// <param name="problem">Why it may still be listed, naming no site, or empty.</param>
    /// <returns>Whether the site is off the list.</returns>
    public bool TryRemove(string site, out string problem)
    {
        ArgumentNullException.ThrowIfNull(site);

        return TryChange(
            sites => sites.Any(kept => string.Equals(kept.Site, site, StringComparison.Ordinal))
                ? [.. sites.Where(kept => !string.Equals(kept.Site, site, StringComparison.Ordinal))]
                : sites,
            out problem);
    }

    private bool TryChange(Func<IReadOnlyList<NeverSaveSite>, IReadOnlyList<NeverSaveSite>> change, out string problem)
    {
        using var held = Hold();

        if (held is null)
        {
            problem = "the list is being changed by another keypaste, or can't be locked";
            return false;
        }

        if (Read() is not { } list)
        {
            problem = "the list can't be read, so it was left as it is";
            return false;
        }

        var changed = change(list.Sites);

        if (ReferenceEquals(changed, list.Sites))
        {
            problem = string.Empty;
            return true;
        }

        if (!Fits(changed))
        {
            problem = "the list is full";
            return false;
        }

        try
        {
            HomeFiles.Replace(Path, Bytes(Ordered(changed)));
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = "the list can't be written";
            return false;
        }
    }

    private FileStream? Hold()
    {
        var asked = TimeProvider.System.GetTimestamp();

        while (true)
        {
            try
            {
                HomeFiles.CreateOwnerOnlyFolder(System.IO.Path.GetDirectoryName(Path)!);
                return HomeFiles.Hold(Path + ".lock");
            }
            catch (IOException) when (TimeProvider.System.GetElapsedTime(asked) < _lockWait)
            {
                Thread.Sleep(_lockRetry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    private static WebOrigin? OriginOf(string address) =>
        WebOrigin.TryRead(address, out var origin, out _)
        && origin.Host.Length <= _longestHost
        && string.Equals(address, $"{origin.Scheme}://{origin.Host}", StringComparison.Ordinal)
            ? origin
            : null;

    // Any host counts, not only what is a site today: the bundled suffix list changes, and a file it once agreed with must stay readable.
    private static NeverSaveSite? ReadSite(JsonElement row) =>
        row.ValueKind == JsonValueKind.Object
        && row.GetPropertyCount() == 2
        && row.TryGetProperty("site", out var name) && name.GetString() is { } site
        && OriginOf("https://" + site) is not null
        && row.TryGetProperty("added", out var when)
        && DateTimeOffset.TryParseExact(when.GetString(), _timestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var added)
            ? new NeverSaveSite(site, added)
            : null;

    private static byte[] Bytes(NeverSaveList list)
    {
        using var buffer = new MemoryStream();

        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("v", 1);
            json.WriteStartArray("sites");

            foreach (var listed in list.Sites)
            {
                json.WriteStartObject();
                json.WriteString("site", listed.Site);
                json.WriteString("added", listed.Added.ToString(_timestampFormat, CultureInfo.InvariantCulture));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private static bool Fits(IReadOnlyList<NeverSaveSite> sites) =>
        sites.Count <= MaximumCount && sites.Sum(listed => listed.Site.Length) <= MaximumCharacters;

    private static NeverSaveList Ordered(IEnumerable<NeverSaveSite> sites) =>
        new([.. sites.OrderByDescending(listed => listed.Added).ThenBy(listed => listed.Site, StringComparer.Ordinal)]);

    private static DateTimeOffset Truncated(DateTimeOffset time) => DateTimeOffset.FromUnixTimeSeconds(time.ToUnixTimeSeconds());
}
