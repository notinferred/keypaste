using System.Net;
using System.Net.Sockets;
using System.Text;
using Keypaste.Core.Online;
using Keypaste.Core.SiteIcons;
using Xunit;

namespace Keypaste.Core.Tests.SiteIcons;

/// <summary>What a request for a website's icon holds, byte for byte over a real connection, and what is made of a hostile answer.</summary>
[Trait("Level", "Integration")]
public sealed class SiteIconClientTests : IDisposable
{
    private const string _mark = "M2 2H22V22H2Z";

    private readonly HttpMessageHandler _transport = SiteIconClient.CreateTransport(new InternetAccess(() => false));

    public void Dispose() => _transport.Dispose();

    [Fact]
    public async Task A_request_names_the_website_and_nothing_else()
    {
        using var server = new RawServer($"github.com {_mark}\n");

        var icons = await Client(server).AskAsync("github.com", TestContext.Current.CancellationToken);

        Assert.NotNull(icons?.For("github.com"));
        Assert.Equal([$"GET /sites/v1/github.com HTTP/1.1\r\nHost: 127.0.0.1:{server.Address.Port}\r\n\r\n"], server.Requests);
    }

    [Theory]
    [InlineData("mail.google.com")]
    [InlineData("192.168.1.1")]
    [InlineData("nas.local")]
    [InlineData("someone.github.io")]
    [InlineData("github.com/login")]
    [InlineData("GITHUB.com")]
    public async Task Anything_but_a_registered_name_is_refused_before_it_is_sent(string site)
    {
        using var server = new RawServer(string.Empty);

        await Assert.ThrowsAsync<ArgumentException>(() => Client(server).AskAsync(site, TestContext.Current.CancellationToken));

        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_product_has_its_own_icon_and_any_other_host_its_sites()
    {
        using var server = new RawServer("google.com M1 1H2\nmail.google.com M1 1H3\r\ngithub.com M1 1H6\n");

        var icons = await Client(server).AskAsync("google.com", TestContext.Current.CancellationToken);

        Assert.NotNull(icons);
        Assert.Equal(3, icons.For("mail.google.com")!.Steps[1].X);
        Assert.Equal(2, icons.For("google.com")!.Steps[1].X);
        Assert.Equal(2, icons.For("secret-project.google.com")!.Steps[1].X);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_website_the_library_does_not_know_has_no_icon_and_that_is_an_answer()
    {
        using var server = new RawServer("nothing here", "404 Not Found");

        var icons = await Client(server).AskAsync("example.com", TestContext.Current.CancellationToken);

        Assert.Same(SiteIconSet.None, icons);
        Assert.Null(icons!.For("example.com"));
    }

    [Theory]
    [InlineData("200 OK", "text/html", "<!DOCTYPE html><html></html>")]
    [InlineData("200 OK", "image/svg+xml", "github.com M1 1H2\n")]
    [InlineData("500 Internal Server Error", "text/plain", "github.com M1 1H2\n")]
    [InlineData("200 OK", "text/plain", "no-space-in-this-line\n")]
    [InlineData("200 OK", "text/plain", "github.com M1 1H2 \u00e9\n")]
    public async Task Any_other_answer_is_none(string status, string type, string body)
    {
        using var server = new RawServer(body, status, type);

        Assert.Null(await Client(server).AskAsync("github.com", TestContext.Current.CancellationToken));
    }

    /// <summary>What stops every site is told apart from what one site got.</summary>
    [Fact]
    public async Task A_library_that_refuses_more_or_cannot_be_reached_says_so()
    {
        var server = new RawServer(string.Empty, "429 Too Many Requests");
        await Assert.ThrowsAsync<IconLibraryAwayException>(() => Client(server).AskAsync("github.com", TestContext.Current.CancellationToken));

        server.Dispose();
        await Assert.ThrowsAsync<IconLibraryAwayException>(() => new SiteIconClient(new SocketsHttpHandler(), new Uri(server.Address, "sites/")).AskAsync("github.com", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        using var other = new RawServer($"github.com {_mark}\n");
        using var server = new RawServer(string.Empty, "302 Found", "text/plain", $"Location: {other.Address}github.com\r\n");

        Assert.Null(await Client(server).AskAsync("github.com", TestContext.Current.CancellationToken));
        Assert.Empty(other.Requests);
    }

    [Fact]
    public async Task An_answer_past_the_limits_is_none()
    {
        using var large = new RawServer("github.com " + new string('M', SiteIconClient.MaximumAnswer));
        Assert.Null(await Client(large).AskAsync("github.com", TestContext.Current.CancellationToken));

        using var many = new RawServer(string.Concat(Enumerable.Range(0, SiteIconSet.MaximumIcons + 1).Select(i => $"a{i}.github.com {_mark}\n")));
        Assert.Null(await Client(many).AskAsync("github.com", TestContext.Current.CancellationToken));

        // A header block without end is stopped by the transport's own limit.
        using var headers = new RawServer(string.Empty, extra: string.Concat(Enumerable.Range(0, 5_000).Select(i => $"X-{i}: {new string('a', 40)}\r\n")));
        Assert.Null(await Client(headers).AskAsync("github.com", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_server_that_never_ends_its_answer_is_left_after_its_time()
    {
        var clock = new ManualClock();
        using var server = new RawServer("github.com M1 1", endless: true);
        var asked = new SiteIconClient(_transport, new Uri(server.Address, "sites/"), clock).AskAsync("github.com", TestContext.Current.CancellationToken);
        Assert.True(await server.Reached.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.False(asked.IsCompleted);

        clock.Advance(SiteIconClient.RequestTime);

        Assert.Null(await asked.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_cancelled_request_says_it_was_cancelled()
    {
        using var server = new RawServer(string.Empty, endless: true);
        using var cancelled = new CancellationTokenSource();
        var asked = Client(server).AskAsync("github.com", cancelled.Token);

        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
    }

    [Theory]
    [InlineData("http://icons.example.com/sites/")]
    [InlineData("https://icons.example.com/sites")]
    [InlineData("https://me@icons.example.com/")]
    [InlineData("https://icons.example.com/?site=")]
    [InlineData("file:///icons/")]
    public void The_library_is_an_https_address_a_site_can_be_added_to(string address) =>
        Assert.Throws<ArgumentException>(() => new SiteIconClient(_transport, new Uri(address)));

    private SiteIconClient Client(RawServer server) => new(_transport, new Uri(server.Address, "sites/"));

    /// <summary>A server on this computer that keeps each request as its bytes came and answers all of them alike.</summary>
    private sealed class RawServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource<bool> _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<string> _requests = [];
        private readonly byte[] _answer;
        private readonly bool _endless;

        internal RawServer(string body, string status = "200 OK", string type = "text/plain", string extra = "", bool endless = false)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            _endless = endless;
            _answer = [.. Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {(endless ? 60_000 : bytes.Length)}\r\n{extra}\r\n"), .. bytes];
            _listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
            _ = AnswerAsync();
        }

        internal Uri Address { get; }

        internal Task<bool> Reached => _reached.Task;

        internal List<string> Requests
        {
            get
            {
                lock (_requests)
                {
                    return [.. _requests];
                }
            }
        }

        public void Dispose() => _listener.Dispose();

        private async Task AnswerAsync()
        {
            try
            {
                while (true)
                {
                    using var connection = await _listener.AcceptTcpClientAsync();
                    var stream = connection.GetStream();
                    var buffer = new byte[8 * 1024];
                    var read = await stream.ReadAsync(buffer);

                    lock (_requests)
                    {
                        _requests.Add(Encoding.ASCII.GetString(buffer, 0, read));
                    }

                    await stream.WriteAsync(_answer);
                    _reached.TrySetResult(true);

                    if (_endless)
                    {
                        await stream.CopyToAsync(Stream.Null);
                    }
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
            }
        }
    }
}
