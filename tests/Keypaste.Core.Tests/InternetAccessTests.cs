using System.Net;
using Keypaste.Core.CrashReports;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.SiteIcons;
using Keypaste.Core.Updates;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Offline mode sends nothing: no client's request leaves while it is on, and turning it on ends what is under way.</summary>
[Trait("Level", "Integration")]
public sealed class InternetAccessTests : IDisposable
{
    private static readonly Uri _anywhere = new("https://api.keypaste.com/v1/anything");
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-internet-tests-").FullName;
    private bool _offline;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    /// <summary>Every client's transport, over a real listener on this computer that would see a connection.</summary>
    public static TheoryData<string> Clients => new("share", "crash", "update", "icons");

    [Theory]
    [MemberData(nameof(Clients))]
    public async Task No_clients_transport_opens_a_connection_while_offline(string client)
    {
        using var server = new LocalServer();
        var internet = new InternetAccess(() => _offline);
        using var transport = Transport(client, internet);
        using var sends = new HttpMessageInvoker(transport);

        using (var request = new HttpRequestMessage(HttpMethod.Get, server.Address))
        {
            using var answer = await sends.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        }

        Assert.Equal(1, server.Requests);

        _offline = true;
        using var refused = new HttpRequestMessage(HttpMethod.Get, server.Address);
        await Assert.ThrowsAsync<OfflineException>(() => sends.SendAsync(refused, TestContext.Current.CancellationToken));

        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task A_request_waiting_for_its_answer_ends_as_offline_mode_is_turned_on()
    {
        using var never = new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        });
        var internet = new InternetAccess(() => _offline);
        using var sends = new HttpMessageInvoker(internet.Over(never));
        using var request = new HttpRequestMessage(HttpMethod.Get, _anywhere);

        var asked = sends.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.False(asked.IsCompleted);

        _offline = true;
        internet.EndRequests();

        await Assert.ThrowsAsync<OfflineException>(() => asked.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_download_under_way_ends_as_offline_mode_is_turned_on()
    {
        using var stalled = new StalledStream();
        using var answers = new Handler((_, _) => Task.FromResult(new HttpResponseMessage { Content = new StreamContent(stalled) }));
        var internet = new InternetAccess(() => _offline);
        using var sends = new HttpMessageInvoker(internet.Over(answers));
        using var request = new HttpRequestMessage(HttpMethod.Get, _anywhere);
        using var answer = await sends.SendAsync(request, TestContext.Current.CancellationToken);
        await using var body = await answer.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);

        var read = body.ReadAsync(new byte[8], TestContext.Current.CancellationToken).AsTask();
        Assert.False(read.IsCompleted);

        _offline = true;
        internet.EndRequests();

        await Assert.ThrowsAsync<OfflineException>(() => read.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_request_works_again_once_offline_mode_is_off_and_a_callers_own_cancel_stays_a_cancel()
    {
        using var answers = new Handler(async (_, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            return new HttpResponseMessage();
        });
        var internet = new InternetAccess(() => _offline);
        using var sends = new HttpMessageInvoker(internet.Over(answers));

        _offline = true;
        internet.EndRequests();
        _offline = false;

        using var request = new HttpRequestMessage(HttpMethod.Get, _anywhere);
        using var answer = await sends.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var second = new HttpRequestMessage(HttpMethod.Get, _anywhere);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sends.SendAsync(second, cancelled.Token));
    }

    [Fact]
    public async Task The_share_and_account_clients_say_offline_mode_is_why()
    {
        using var server = new FakeShareServer();
        var internet = new InternetAccess(() => true);
        using var transport = internet.Over(server);

        var (_, failure) = await new ShareClient(transport, ShareEndpoint.Default).StatusAsync(new string('A', ((ShareLink.IdBytes * 8) + 5) / 6), TestContext.Current.CancellationToken);
        Assert.Equal(ShareFailure.Offline, failure);

        var (started, message) = await new AccountSignIn(new AccountClient(transport), new AccountStore(_home), TimeProvider.System)
            .StartAsync("ada@example.com", TestContext.Current.CancellationToken);
        Assert.Null(started);
        Assert.Equal(InternetAccess.OfflineMessage, message);
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("[[internet]]\noffline_mode = 0\n", false)]
    [InlineData("[[internet]]\noffline_mode = 1\n", true)]
    [InlineData("[[internet]]\noffline_mode = 2\n", true)]
    [InlineData("[[internet]]\noffline_mode = \"yes\"\n", true)]
    [InlineData("[[settings]]\nidle_timeout_seconds = 900\n", false)]
    [InlineData("this is = not [[ a settings file\n", true)]
    public void A_homes_access_reads_app_toml_at_each_request_and_sends_nothing_when_it_cannot(string? file, bool offline)
    {
        var internet = InternetAccess.ForHome(_home);
        Assert.False(internet.IsOffline);

        if (file is not null)
        {
            File.WriteAllText(KeypasteHome.SettingsPath(_home), file);
        }

        Assert.Equal(offline, internet.IsOffline);
    }

    private static HttpMessageHandler Transport(string client, InternetAccess internet) => client switch
    {
        "share" => ShareClient.CreateTransport(internet),
        "crash" => CrashSender.CreateTransport(internet),
        "icons" => SiteIconClient.CreateTransport(internet),
        _ => UpdateClient.CreateTransport(internet),
    };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request, cancellationToken);
    }

    private sealed class StalledStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    /// <summary>An HTTP server on this computer that counts what reaches it.</summary>
    private sealed class LocalServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private int _requests;

        internal LocalServer()
        {
            using (var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                free.Start();
                Address = new Uri($"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}/");
            }

            _listener.Prefixes.Add(Address.AbsoluteUri);
            _listener.Start();
            _ = AnswerAsync();
        }

        internal Uri Address { get; }

        internal int Requests => Volatile.Read(ref _requests);

        public void Dispose() => ((IDisposable)_listener).Dispose();

        private async Task AnswerAsync()
        {
            try
            {
                while (true)
                {
                    var context = await _listener.GetContextAsync();
                    Interlocked.Increment(ref _requests);
                    context.Response.Close();
                }
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
            }
        }
    }
}
