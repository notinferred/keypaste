#pragma warning disable RS0030 // The update client: the desktop's route to dl.keypaste.com, and to nowhere else.
using System.Net;
using System.Net.Http.Headers;

namespace Keypaste.Core.Updates;

/// <summary>
/// Reads the update feed, a release's checksum and its package from https://dl.keypaste.com, and from no other origin.
/// </summary>
/// <remarks>
/// Each request is a GET carrying only the running version as its User-Agent. Only a 200 counts: a redirect is not
/// followed, so an answer pointing elsewhere is a failure like any other. A failure, a timeout or an answer past its size
/// returns nothing rather than throwing; only the caller's cancellation throws.
/// </remarks>
internal sealed class UpdateClient
{
    /// <summary>The largest package downloaded.</summary>
    internal const long MaximumPackageBytes = 1L << 30;

    private readonly HttpMessageHandler _handler;
    private readonly ProductInfoHeaderValue _agent;

    /// <summary>Reads from dl.keypaste.com.</summary>
    /// <param name="handler">The transport, owned by the caller: <see cref="CreateTransport"/>, or a test's fake.</param>
    /// <param name="origin">Must be <see cref="Origin"/>.</param>
    /// <param name="runningVersion">The running app's version, sent as its User-Agent.</param>
    /// <exception cref="ArgumentException"><paramref name="origin"/> is another scheme, host, port or path.</exception>
    internal UpdateClient(HttpMessageHandler handler, Uri origin, string runningVersion)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentException.ThrowIfNullOrEmpty(runningVersion);

        if (!IsOrigin(origin))
        {
            throw new ArgumentException("updates come only from https://dl.keypaste.com", nameof(origin));
        }

        _handler = handler;
        _agent = new ProductInfoHeaderValue("keypaste", runningVersion);
    }

    /// <summary>Where releases are published.</summary>
    internal static Uri Origin { get; } = new("https://dl.keypaste.com/");

    /// <summary>How long a feed or checksum request may take.</summary>
    internal static TimeSpan SmallRequestTime { get; } = TimeSpan.FromSeconds(20);

    /// <summary>How long a download may go without a byte before it is given up.</summary>
    internal static TimeSpan StallTime { get; } = TimeSpan.FromSeconds(60);

    /// <summary>The transport the app reads over, owned and disposed by the caller.</summary>
    /// <returns>A handler that follows no redirect, keeps no cookie, decompresses nothing and adds no trace header.</returns>
    internal static HttpMessageHandler CreateTransport() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        ActivityHeadersPropagator = null,
        ConnectTimeout = SmallRequestTime,
    };

    /// <summary>Runs <paramref name="use"/> over a client on a transport of its own, closed once it is done.</summary>
    /// <param name="runningVersion">The running copy's version, sent as its User-Agent.</param>
    /// <param name="use">What reads through the client.</param>
    /// <returns>What <paramref name="use"/> returned.</returns>
    internal static async Task<T> OverOwnTransportAsync<T>(string runningVersion, Func<UpdateClient, Task<T>> use)
    {
        using var transport = CreateTransport();
        return await use(new UpdateClient(transport, Origin, runningVersion)).ConfigureAwait(false);
    }

    /// <summary>Reads a small file whole.</summary>
    /// <param name="path">Its path under the origin, such as <c>latest.json</c>.</param>
    /// <param name="maximumBytes">The most it may hold.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>Its bytes, or null for anything but a 200 within the size and time.</returns>
    internal async Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken ct)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(SmallRequestTime);

        try
        {
            using var invoker = new HttpMessageInvoker(_handler, disposeHandler: false);
            using var request = Request(path);
            using var response = await invoker.SendAsync(request, time.Token).ConfigureAwait(false);

            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > maximumBytes)
            {
                return null;
            }

            await using var body = await response.Content.ReadAsStreamAsync(time.Token).ConfigureAwait(false);
            using var copy = new MemoryStream();
            var buffer = new byte[4096];

            for (int read; (read = await body.ReadAsync(buffer, time.Token).ConfigureAwait(false)) > 0;)
            {
                if (copy.Length + read > maximumBytes)
                {
                    return null;
                }

                copy.Write(buffer, 0, read);
            }

            return copy.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Downloads a package into <paramref name="destination"/>.</summary>
    /// <param name="path">Its path under the origin.</param>
    /// <param name="destination">Where its bytes go, as they arrive.</param>
    /// <param name="progress">Told the fraction done while the size is known.</param>
    /// <param name="ct">Cancels the download.</param>
    /// <returns>Whether the whole package arrived: a 200, within <see cref="MaximumPackageBytes"/>, as long as its stated length, never stalling past <see cref="StallTime"/>.</returns>
    internal async Task<bool> DownloadAsync(string path, Stream destination, IProgress<double>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(destination);

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallTime);

        try
        {
            using var invoker = new HttpMessageInvoker(_handler, disposeHandler: false);
            using var request = Request(path);
            using var response = await invoker.SendAsync(request, stall.Token).ConfigureAwait(false);
            var length = response.Content.Headers.ContentLength;

            if (response.StatusCode != HttpStatusCode.OK || length > MaximumPackageBytes)
            {
                return false;
            }

            await using var body = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            var buffer = new byte[81920];
            long total = 0;

            for (int read; (read = await body.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0;)
            {
                total += read;

                if (total > MaximumPackageBytes || total > length)
                {
                    return false;
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
                stall.CancelAfter(StallTime);

                if (length > 0)
                {
                    progress?.Report((double)total / length.Value);
                }
            }

            return length is null || total == length;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static bool IsOrigin(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && string.Equals(uri.Host, Origin.Host, StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath == "/"
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0;

    private HttpRequestMessage Request(string path)
    {
        var uri = new Uri(Origin, path);

        if (!string.Equals(uri.GetLeftPart(UriPartial.Authority), Origin.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal))
        {
            throw new ArgumentException("a path may not name another origin", nameof(path));
        }

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.Add(_agent);
        return request;
    }
}
