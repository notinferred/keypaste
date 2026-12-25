namespace Keypaste.Core.Web;

/// <summary>Which website an item's icon may be asked for: a name registered on the public internet, never one of the person's own network or a tenant's.</summary>
public static class IconSite
{
    // Names routers and home servers answer to on the person's own network, though someone registered them publicly.
    private static readonly HashSet<string> _homeNames = new(StringComparer.Ordinal)
    {
        "fritz.box", "routerlogin.net", "routerlogin.com", "tplinkwifi.net", "tplinklogin.net", "asusrouter.com", "plex.direct",
    };

    /// <summary>The website an item's web address belongs to, as an icon is asked for and matched.</summary>
    /// <param name="address">The item's web address.</param>
    /// <returns>
    /// The host and its registered name, such as <c>mail.google.com</c> and <c>google.com</c>, both in lowercase A-labels; null when
    /// there is none to ask for: an IP address, <c>localhost</c>, a single label, a name whose top level the Public Suffix List does
    /// not name, such as <c>.local</c> or <c>.internal</c>, one under <c>.arpa</c> or <c>.onion</c>, a name a home router answers to, or
    /// one of a platform's tenants, such as <c>someone.github.io</c>, which the platform's icon would vouch for.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is null.</exception>
    public static (string Host, string Site)? Of(string address)
    {
        if (!WebOrigin.TryReadItem(address, out var origin) || origin.IsExactHost)
        {
            return null;
        }

        var host = origin.Host;
        var top = host[(host.LastIndexOf('.', StringComparison.Ordinal) + 1)..];

        if (host.Length > 253 || top is "arpa" or "onion" || !PublicSuffixList.Names(top) || PublicSuffixList.RegisteredName(host) is not { } site || _homeNames.Contains(site))
        {
            return null;
        }

        return (host, site);
    }

    /// <summary>Whether text is a site exactly as <see cref="Of"/> gives one, so nothing else can go in a request.</summary>
    /// <param name="text">The text.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal static bool IsSite(string text) => Of("https://" + text) is { } asked && string.Equals(asked.Host, text, StringComparison.Ordinal) && string.Equals(asked.Site, text, StringComparison.Ordinal);
}
