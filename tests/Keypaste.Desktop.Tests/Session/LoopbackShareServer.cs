using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>The fake share service behind a connection on this computer, so the app reaches it over the transport it uses for the real one.</summary>
/// <remarks>It names itself in the process's environment while it lives, so a test that uses it runs alone.</remarks>
internal sealed class LoopbackShareServer : IDisposable
{
    private const string _headEnd = "\r\n\r\n";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly HttpMessageInvoker _server;
    private readonly string? _before = Environment.GetEnvironmentVariable(ShareEndpoint.EnvironmentVariable);
    private readonly string _origin;

    internal LoopbackShareServer(FakeShareServer server)
    {
        _server = new HttpMessageInvoker(server, disposeHandler: false);
        _listener.Start();
        _origin = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        Environment.SetEnvironmentVariable(ShareEndpoint.EnvironmentVariable, _origin);
        _ = AcceptAsync();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ShareEndpoint.EnvironmentVariable, _before);
        _listener.Dispose();
        _server.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                _ = AnswerAsync(await _listener.AcceptTcpClientAsync());
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // The test is over.
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                using var request = await ReadAsync(stream);
                using var response = await _server.SendAsync(request, CancellationToken.None);
                var body = await response.Content.ReadAsByteArrayAsync();
                var hasBody = response.StatusCode != HttpStatusCode.NoContent;
                var length = hasBody ? string.Create(CultureInfo.InvariantCulture, $"Content-Length: {body.Length}\r\n") : string.Empty;
                var head = string.Create(CultureInfo.InvariantCulture, $"HTTP/1.1 {(int)response.StatusCode} Answered\r\n{response.Headers}{length}Connection: close{_headEnd}");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head));

                if (hasBody)
                {
                    await stream.WriteAsync(body);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The app hung up, which the test sees as an answer that never came.
        }
    }

    private async Task<HttpRequestMessage> ReadAsync(NetworkStream stream)
    {
        var head = new StringBuilder();
        var one = new byte[1];

        while (!head.ToString().EndsWith(_headEnd, StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(one);
            head.Append((char)one[0]);
        }

        var lines = head.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var asked = lines[0].Split(' ');
        var request = new HttpRequestMessage(new HttpMethod(asked[0]), _origin + asked[1]) { Content = new ByteArrayContent([]) };

        foreach (var line in lines.Skip(1))
        {
            var parts = line.Split(": ", 2);

            if (parts[0] == "Content-Length")
            {
                var body = new byte[int.Parse(parts[1], CultureInfo.InvariantCulture)];
                await stream.ReadExactlyAsync(body);
                request.Content = new ByteArrayContent(body);
            }
            else
            {
                request.Headers.TryAddWithoutValidation(parts[0], parts[1]);
            }
        }

        return request;
    }
}
