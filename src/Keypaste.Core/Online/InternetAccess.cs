#pragma warning disable RS0030 // The one way to the internet, which every client's transport comes from.
using System.Net;
using Keypaste.Core.Home;
using Keypaste.Core.Settings;

namespace Keypaste.Core.Online;

/// <summary>Thrown for a request Offline mode refused before it was sent, or ended while it was under way.</summary>
public sealed class OfflineException() : HttpRequestException(InternetAccess.OfflineMessage);

/// <summary>
/// keypaste's one way to the internet: every client sends over a transport made here, which refuses each request while Offline
/// mode is on. A client that made its own would go round it, so <c>InternetAccessRulesTests</c> finds any made elsewhere.
/// </summary>
/// <remarks>The local connections to agents, terminals and browsers are pipes and sockets on this computer and never come here.</remarks>
/// <param name="isOffline">Whether Offline mode is on; asked at every request, on the thread that sends it.</param>
public sealed class InternetAccess(Func<bool> isOffline)
{
    /// <summary>What a front end says of a request Offline mode refused.</summary>
    public const string OfflineMessage = "Offline mode is on; turn it off in keypaste's Settings";

    private readonly Func<bool> _isOffline = isOffline ?? throw new ArgumentNullException(nameof(isOffline));

    // Told to every request under way, each of which leaves once it is over.
    private event Action? Ended;

    /// <summary>Whether Offline mode is on.</summary>
    public bool IsOffline => _isOffline();

    /// <summary>The access of a program that keeps no preferences of its own, such as the CLI: <c>app.toml</c> is read at every request.</summary>
    /// <param name="home">The value of <c>KEYPASTE_HOME</c>, or null for the default home.</param>
    public static InternetAccess ForHome(string? home) => new(() => AppSettings.Load(KeypasteHome.SettingsPath(home)).OfflineMode);

    /// <summary>Ends every request under way, once Offline mode has been turned on.</summary>
    public void EndRequests() => Ended?.Invoke();

    /// <summary>A transport to the internet, owned and disposed by the caller.</summary>
    /// <param name="connectTime">How long a connection may take.</param>
    /// <returns>A handler that follows no redirect, keeps no cookie, decompresses nothing and adds no trace header.</returns>
    public HttpMessageHandler Transport(TimeSpan connectTime) => new Gate(this, ownsInner: true)
    {
        InnerHandler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ActivityHeadersPropagator = null,
            ConnectTimeout = connectTime,
        },
    };

    /// <summary>The same refusal over a transport the caller keeps, such as a test's server.</summary>
    /// <param name="inner">The transport, which disposing the result leaves alone.</param>
    public HttpMessageHandler Over(HttpMessageHandler inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new Gate(this, ownsInner: false) { InnerHandler = inner };
    }

    private sealed class Gate(InternetAccess access, bool ownsInner) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Listening before the mode is read, so one turned on in between still ends this request.
            UnderWay? underWay = new(access);

            try
            {
                if (access.IsOffline)
                {
                    throw new OfflineException();
                }

                using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, underWay.Token);
                var response = await base.SendAsync(request, either.Token).ConfigureAwait(false);
                response.Content = new EndedContent(response.Content, underWay);
                underWay = null;
                return response;
            }
            catch (OperationCanceledException) when (underWay is { HasEnded: true } && !cancellationToken.IsCancellationRequested)
            {
                throw new OfflineException();
            }
            finally
            {
                underWay?.Dispose();
            }
        }

        // Synchronous sending would pass the check above.
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (ownsInner)
            {
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>One request, from its sending until its answer's body is read or dropped, which Offline mode ends.</summary>
    private sealed class UnderWay : IDisposable
    {
        private readonly InternetAccess _access;
        private readonly CancellationTokenSource _end = new();

        internal UnderWay(InternetAccess access)
        {
            _access = access;
            Token = _end.Token;
            _access.Ended += End;
        }

        internal CancellationToken Token { get; }

        internal bool HasEnded => Token.IsCancellationRequested;

        public void Dispose()
        {
            _access.Ended -= End;
            _end.Dispose();
        }

        private void End()
        {
            try
            {
                _end.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The request was over as Offline mode was turned on.
            }
        }
    }

    /// <summary>An answer's body, whose reading stops once Offline mode is turned on, since the send ends at its headers.</summary>
    private sealed class EndedContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly UnderWay _underWay;

        internal EndedContent(HttpContent inner, UnderWay underWay)
        {
            _inner = inner;
            _underWay = underWay;

            foreach (var header in inner.Headers)
            {
                Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        protected override async Task<Stream> CreateContentReadStreamAsync() =>
            new EndedStream(await _inner.ReadAsStreamAsync(_underWay.Token).ConfigureAwait(false), _underWay.Token);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await using var body = await CreateContentReadStreamAsync().ConfigureAwait(false);
            await body.CopyToAsync(stream, _underWay.Token).ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _inner.Headers.ContentLength ?? 0;
            return _inner.Headers.ContentLength is not null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _underWay.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class EndedStream(Stream inner, CancellationToken ended) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ended);

            try
            {
                return await inner.ReadAsync(buffer, either.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ended.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new OfflineException();
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
