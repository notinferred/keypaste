#pragma warning disable RS0030 // The site icon client: one of the routes to the network.
using System.Net;
using Keypaste.Core.Online;
using Keypaste.Core.Web;

namespace Keypaste.Core.SiteIcons;

/// <summary>Thrown when the icon library can't be reached or refuses more requests, so asking for another site would do no better.</summary>
public sealed class IconLibraryAwayException() : Exception("the icon library can't be asked now");

/// <summary>Asks the icon library for one website's icons. The app makes one while a vault is open; the CLI, the bridge and the relay never do.</summary>
/// <remarks>
/// A request is <c>GET &lt;address&gt;/v1/&lt;site&gt;</c>, whose version names the shape of the answer this app reads, so a later shape gets an
/// address of its own. The site is a registered name such as <c>google.com</c>, and the request carries nothing else: no path, port or user name of the item's address, not its subdomain, no cookie, referrer or name for this app. The answer lists
/// the site's own icon and its products', from which the app picks by itself (<see cref="SiteIconSet"/>).
/// </remarks>
public sealed class SiteIconClient
{
    /// <summary>The largest answer read; the library's largest site is under a tenth of it.</summary>
    public const int MaximumAnswer = 64 * 1024;

    private const string _version = "v1/";

    private readonly HttpMessageHandler _handler;
    private readonly Uri _address;
    private readonly TimeProvider _clock;

    /// <summary>Asks one library.</summary>
    /// <param name="handler">The transport, owned by the caller.</param>
    /// <param name="address">The library's address, ending in a slash: <c>https</c>, or a loopback server.</param>
    /// <param name="clock">The clock a request's time is measured on.</param>
    /// <exception cref="ArgumentException">The address is not one a site can be added to.</exception>
    public SiteIconClient(HttpMessageHandler handler, Uri address, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(address);

        if ((address.Scheme != Uri.UriSchemeHttps && !(address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
            || address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0 || address.AbsolutePath is not [.., '/'])
        {
            throw new ArgumentException("the icon library is an https address ending in a slash, or a loopback server", nameof(address));
        }

        _handler = handler;
        _address = address;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The icon library, which answers for one website at a time.</summary>
    public static Uri Library { get; } = new("https://icons.notinferred.com/");

    /// <summary>How long one request may take, from connecting to its last byte.</summary>
    internal static TimeSpan RequestTime { get; } = TimeSpan.FromSeconds(10);

    /// <summary>The transport the app asks over, owned and disposed by the caller.</summary>
    /// <param name="internet">The app's way to the internet.</param>
    public static HttpMessageHandler CreateTransport(InternetAccess internet)
    {
        ArgumentNullException.ThrowIfNull(internet);
        return internet.Transport(RequestTime);
    }

    /// <summary>Asks for one website's icons.</summary>
    /// <param name="site">The website, from <see cref="IconSite.Of"/>.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>Its icons, none when the library has none, or null when this site got no usable answer, which says nothing about another.</returns>
    /// <exception cref="ArgumentException"><paramref name="site"/> is anything but a website's registered name.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    /// <exception cref="IconLibraryAwayException">The library can't be reached or asks for fewer requests, whichever site is asked for.</exception>
    /// <exception cref="OfflineException">Offline mode refused the request or ended it, which says nothing about the library.</exception>
    public async Task<SiteIconSet?> AskAsync(string site, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(site);

        if (!IconSite.IsSite(site))
        {
            throw new ArgumentException("only a website's registered name is asked for", nameof(site));
        }

        using var time = new CancellationTokenSource(RequestTime, _clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, time.Token);
        using var client = new HttpMessageInvoker(_handler, disposeHandler: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_address, _version + site));

        try
        {
            using var response = await client.SendAsync(request, either.Token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return SiteIconSet.None;
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new IconLibraryAwayException();
            }

            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "text/plain")
            {
                return null;
            }

            await using var body = await response.Content.ReadAsStreamAsync(either.Token).ConfigureAwait(false);
            var bytes = new byte[MaximumAnswer + 1];
            var length = await body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, either.Token).ConfigureAwait(false);
            return length <= MaximumAnswer && SiteIconSet.TryRead(site, bytes.AsSpan(0, length), out var icons) ? icons : null;
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError)
        {
            throw new IconLibraryAwayException();
        }
        catch (Exception exception) when (exception is (HttpRequestException and not OfflineException) or IOException || (exception is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }
}
