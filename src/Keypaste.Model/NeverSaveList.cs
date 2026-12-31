using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Model;

/// <summary>A site where keypaste's extension never offers to save a login, and when the person chose that.</summary>
/// <param name="Site">The site's registrable domain, or the host itself when it has none.</param>
/// <param name="Added">When the person chose it.</param>
public sealed record NeverSaveSite(string Site, DateTimeOffset Added);

/// <summary>The sites as one read of the file gave them.</summary>
/// <param name="Sites">The sites, the last added first.</param>
public sealed record NeverSaveList(IReadOnlyList<NeverSaveSite> Sites)
{
    /// <summary>The most sites kept.</summary>
    public const int MaximumCount = 1000;

    private const int _longestHost = 253;
    private const int _fingerprintLength = 16;

    /// <summary>A short name for exactly these sites, whatever their dates, so an extension asks for the list only when it changed.</summary>
    public string Fingerprint { get; } = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
        string.Join('\n', Sites.Select(listed => listed.Site).Order(StringComparer.Ordinal)))))[.._fingerprintLength];

    /// <summary>Whether text is written as a <see cref="Fingerprint"/> is.</summary>
    /// <param name="text">The text.</param>
    /// <returns>True when it is.</returns>
    public static bool IsFingerprint(string text) => text?.Length == _fingerprintLength && text.All(char.IsAsciiHexDigitLower);

    /// <summary>The site a choice made on a page is kept for.</summary>
    /// <param name="address">The page's scheme and host, <c>https://example.com</c>, and nothing after them.</param>
    /// <param name="site">The site, or null.</param>
    /// <returns>Whether the address is one.</returns>
    public static bool TryReadSite(string address, [NotNullWhen(true)] out string? site)
    {
        site = OriginOf(address)?.SiteOrHost;
        return site is not null;
    }

    /// <summary>Whether a page's host is on one of the sites.</summary>
    /// <param name="host">The host, as <see cref="WebOrigin.Host"/> gives it.</param>
    /// <returns>True when it is a listed site or a name under one; an address or a single label covers only itself.</returns>
    public bool Covers(string host)
    {
        ArgumentNullException.ThrowIfNull(host);

        return Sites.Any(listed => string.Equals(host, listed.Site, StringComparison.Ordinal)
            || (listed.Site.Contains('.', StringComparison.Ordinal) && host.EndsWith("." + listed.Site, StringComparison.Ordinal)));
    }

    internal static WebOrigin? OriginOf(string address) =>
        WebOrigin.TryRead(address, out var origin, out _)
        && origin.Host.Length <= _longestHost
        && string.Equals(address, $"{origin.Scheme}://{origin.Host}", StringComparison.Ordinal)
            ? origin
            : null;
}
