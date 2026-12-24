using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Web;

namespace Keypaste.Core.Browser;

/// <summary>A page's request for logins, as KeePassXC-Browser names it, and which items' web addresses it matches.</summary>
/// <remarks>
/// <para>
/// An item matches a page on its own host, or a subdomain of it at a label boundary, within one registrable domain, and on the
/// same scheme and port: <c>gist.github.com</c> matches an item for <c>https://github.com</c>, while <c>ab.example.com</c> does not
/// match one for <c>b.example.com</c>, nor <c>example.com</c> one for <c>login.example.com</c>. An IP address, <c>localhost</c>
/// or a single label such as <c>nas</c> matches only itself, and a public suffix, which has no registrable domain, matches nothing. An item's address with no scheme
/// is <c>https</c>, and one with no port has its scheme's default.
/// </para>
/// <para>
/// An item's address in double quotes matches only the page's URL exactly, and one holding <c>*</c> matches nothing, since
/// keypaste honours no wildcard.
/// </para>
/// </remarks>
public sealed class LoginLookup
{
    /// <summary>The prefix of the custom fields KeePassXC and Keepass2Android read as more of an item's web addresses.</summary>
    private const string _keePass2AndroidAddresses = "KP2A_URL";

    /// <summary>The prefix KeePassDX numbers more of an item's web addresses under, from <c>URL_1</c>.</summary>
    private const string _keePassDxAddresses = "URL_";

    private readonly string _url;

    private LoginLookup(string url, WebOrigin page, WebOrigin? otherSiteForm)
    {
        _url = url;
        Page = page;
        OtherSiteForm = otherSiteForm;
    }

    /// <summary>The page's origin.</summary>
    public WebOrigin Page { get; }

    /// <summary>Where the page's form posts when that is another registrable domain, which the person is told; otherwise null.</summary>
    public WebOrigin? OtherSiteForm { get; }

    /// <summary>What the page's list warns of before a pick, such as its connection not being secure, or empty.</summary>
    public string Warning =>
        OtherSiteForm is { } form ? $"This form sends what you fill to {form.Host}, another site."
        : Page.Scheme == Uri.UriSchemeHttp ? "This page's connection is not secure."
        : Page.IsSingleLabel ? $"Anyone on this network can answer to {Page.Host}."
        : string.Empty;

    /// <summary>Whether the page, or the other site its form posts to, is on this host.</summary>
    /// <param name="host">The host, compared ordinally.</param>
    /// <returns><see langword="true"/> when either is.</returns>
    public bool IsOn(string host) => host == Page.Host || host == OtherSiteForm?.Host;

    /// <summary>Reads the extension's request.</summary>
    /// <param name="url">The page's URL, which a browser writes with its host in A-labels.</param>
    /// <param name="submitUrl">Where the page's form posts, or null or empty when it names nowhere else.</param>
    /// <param name="httpAuthentication">Whether the request is for HTTP authentication rather than a page's form.</param>
    /// <param name="lookup">The request, or null when it gets no logins.</param>
    /// <param name="refusal">Why it gets none, or <see cref="LookupRefusal.None"/>.</param>
    /// <returns>Whether any item can match it.</returns>
    public static bool TryRead(
        string? url,
        string? submitUrl,
        bool httpAuthentication,
        [NotNullWhen(true)] out LoginLookup? lookup,
        out LookupRefusal refusal)
    {
        lookup = null;

        if (httpAuthentication)
        {
            refusal = LookupRefusal.HttpAuthentication;
            return false;
        }

        if (!WebOrigin.TryRead(url, out var page, out refusal))
        {
            return false;
        }

        if (page.Site is null)
        {
            refusal = LookupRefusal.PublicSuffix;
            return false;
        }

        WebOrigin? form = null;

        if (!string.IsNullOrEmpty(submitUrl) && !WebOrigin.TryRead(submitUrl, out form, out refusal))
        {
            return false;
        }

        lookup = new LoginLookup(url, page, form is null || form.Site == page.Site ? null : form);
        refusal = LookupRefusal.None;
        return true;
    }

    /// <summary>Whether one of an item's web addresses matches the page.</summary>
    /// <param name="address">The item's URL, or the value of one of its fields <see cref="IsMoreAddressField"/> accepts.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool Matches(string? address)
    {
        var text = address?.Trim() ?? string.Empty;

        if (text is ['"', .. var exact, '"'])
        {
            return string.Equals(exact, _url, StringComparison.Ordinal);
        }

        if (text.Contains('*', StringComparison.Ordinal)
            || !WebOrigin.TryReadItemParts(text, out var item)
            || item.Scheme != Page.Scheme
            || item.Port != Page.Port)
        {
            return false;
        }

        if (item.IsExactHost || Page.IsExactHost)
        {
            return item.Host == Page.Host;
        }

        // The page's own host is on the page's site, which is never null; only a parent label's site needs looking up.
        return item.Host == Page.Host || (IsParentLabelOfPage(item.Host) && item.Site == Page.Site);
    }

    /// <summary>Whether an item matches the page by its URL or by a field <see cref="IsMoreAddressField"/> accepts.</summary>
    /// <param name="url">The item's URL.</param>
    /// <param name="fields">The item's custom fields, by name and value.</param>
    /// <returns><see langword="true"/> when one of them does.</returns>
    public bool MatchesItem(string? url, IEnumerable<KeyValuePair<string, string>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        return Matches(url)
            || fields.Any(field => IsMoreAddressField(field.Key) && Matches(field.Value));
    }

    /// <summary>
    /// Whether an item matches the page as <see cref="MatchesItem(string?, IEnumerable{KeyValuePair{string, string}})"/> says, or beyond
    /// its own host: on any page of its registrable domain when its switch says so, or on a site the bundled library says shares its
    /// sign-in (<see cref="SharedSignIns"/>); either way on the same scheme and port, and never for an address that names one exact host.
    /// </summary>
    /// <param name="url">The item's URL.</param>
    /// <param name="fields">The item's custom fields, by name and value.</param>
    /// <param name="anyPageOnDomain">Whether the item's switch widens it to any page of its registrable domain.</param>
    /// <returns><see langword="true"/> when one of its addresses does.</returns>
    public bool MatchesItem(string? url, IEnumerable<KeyValuePair<string, string>> fields, bool anyPageOnDomain)
    {
        ArgumentNullException.ThrowIfNull(fields);

        if (MatchesItem(url, fields))
        {
            return true;
        }

        IEnumerable<string?> addresses = [url, .. fields.Where(field => IsMoreAddressField(field.Key)).Select(field => field.Value)];
        return addresses.Any(address => MatchesWidened(address, anyPageOnDomain));
    }

    /// <summary>
    /// Whether a custom field holds more of an item's web addresses: a name starting <c>KP2A_URL</c>, as Keepass2Android writes and
    /// KeePassXC reads, or <c>URL_</c> and a number, as KeePassDX writes. KeePassDX's <c>AndroidApp</c> fields name an Android app,
    /// which no desktop page is, so none is one.
    /// </summary>
    /// <param name="name">The field's name, compared ordinally.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal static bool IsMoreAddressField(string name) =>
        name.StartsWith(_keePass2AndroidAddresses, StringComparison.Ordinal)
        || (name.Length > _keePassDxAddresses.Length
            && name.StartsWith(_keePassDxAddresses, StringComparison.Ordinal)
            && !name.AsSpan(_keePassDxAddresses.Length).ContainsAnyExceptInRange('0', '9'));

    /// <summary>
    /// Whether an address could be a login of the page's site, wider than any fill: any host of its registrable domain or of one that
    /// shares its sign-in, whatever the scheme and port, in quotes or not. One that can't be read counts only when it names the site.
    /// </summary>
    /// <param name="address">An item's URL, or the value of one of its fields <see cref="IsMoreAddressField"/> accepts, its references followed.</param>
    /// <returns><see langword="true"/> when it could.</returns>
    internal bool MayBeOnSite(string? address)
    {
        var text = WithAsciiHost(address?.Trim().Trim('"').Trim() ?? string.Empty);

        return !text.Contains('*', StringComparison.Ordinal) && WebOrigin.TryReadItemParts(text, out var item)
            ? item.Host == Page.Host || (item.Site is { } site && site == Page.Site) || SharedSignIns.Joining(item.Host, Page.Host) is not null
            : text.Contains(Page.SiteOrHost, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An address with its host in the A-labels a browser names it by, or as it is when it has none to convert.</summary>
    private static string WithAsciiHost(string address)
    {
        if (Ascii.IsValid(address))
        {
            return address;
        }

        var scheme = address.IndexOf("://", StringComparison.Ordinal);
        var start = scheme < 0 ? 0 : scheme + 3;
        var length = address.AsSpan(start).IndexOfAny("/?#\\");
        var end = length < 0 ? address.Length : start + length;
        start += address.AsSpan(start, end - start).LastIndexOf('@') + 1;
        var port = address.AsSpan(start, end - start).IndexOf(':');
        var hostEnd = port < 0 ? end : start + port;

        try
        {
            return $"{address[..start]}{new IdnMapping().GetAscii(address[start..hostEnd].ToLowerInvariant())}{address[hostEnd..]}";
        }
        catch (ArgumentException)
        {
            return address;
        }
    }

    private bool MatchesWidened(string? address, bool anyPageOnDomain)
    {
        var text = address?.Trim() ?? string.Empty;

        if (text.Length == 0
            || text.StartsWith('"', StringComparison.Ordinal)
            || text.Contains('*', StringComparison.Ordinal)
            || Page.IsExactHost
            || !WebOrigin.TryReadItemParts(text, out var item)
            || item.IsExactHost
            || item.Scheme != Page.Scheme
            || item.Port != Page.Port)
        {
            return false;
        }

        return (anyPageOnDomain && item.Site is { } site && site == Page.Site) || SharedSignIns.Joining(item.Host, Page.Host) is not null;
    }

    private bool IsParentLabelOfPage(string host) =>
        Page.Host.Length > host.Length
        && Page.Host.EndsWith(host, StringComparison.Ordinal)
        && Page.Host[Page.Host.Length - host.Length - 1] == '.';
}
