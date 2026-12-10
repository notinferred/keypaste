using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Install;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Tests;

/// <summary>dl.keypaste.com as the updater's tests serve it: each path's answer, and every request recorded.</summary>
internal sealed class FakeDownloads : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    internal List<(HttpMethod Method, Uri Uri, string Headers)> Requests { get; } = [];

    /// <summary>Serves <paramref name="body"/> at <paramref name="path"/> under the origin.</summary>
    internal void Serve(string path, byte[] body) => _routes[Url(path)] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    internal void Serve(string path, string body) => Serve(path, Encoding.UTF8.GetBytes(body));

    internal void Answer(string path, Func<HttpResponseMessage> answer) => _routes[Url(path)] = answer;

    /// <summary>Serves a release: its feed, its package and the package's published checksum.</summary>
    internal static FakeDownloads Release(UpdateTarget target, string version, byte[] package, string? notes = null)
    {
        var downloads = new FakeDownloads();
        var name = target.PackageName(Parse(version));
        downloads.Serve("latest.json", notes is null ? $$"""{"schema":1,"version":"{{version}}"}""" : $$"""{"schema":1,"version":"{{version}}","notes":"{{notes}}"}""");
        downloads.Serve($"v{version}/{name}", package);
        downloads.Serve($"v{version}/{name}.sha256", $"{Convert.ToHexStringLower(SHA256.HashData(package))}  {name}\n");
        return downloads;
    }

    internal static SemanticVersion Parse(string version) =>
        SemanticVersion.TryParse(version, out var parsed) ? parsed : throw new ArgumentException(version, nameof(version));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Yield();
        Requests.Add((request.Method, request.RequestUri!, request.Headers.ToString().Trim()));

        if (_routes.TryGetValue(request.RequestUri!.ToString(), out var answer))
        {
            return answer();
        }

        return Missing();
    }

    private static HttpResponseMessage Missing() => new(HttpStatusCode.NotFound);

    private static string Url(string path) => new Uri(new Uri("https://dl.keypaste.com/"), path).ToString();
}

/// <summary>A body that delivers its first bytes and then fails, as a dropped connection does.</summary>
internal sealed class BrokenBody(byte[] bytes, int breakAt) : Stream
{
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => bytes.Length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    /// <summary>A 200 claiming the whole length, whose body breaks at <paramref name="breakAt"/>.</summary>
    internal static HttpResponseMessage Response(byte[] bytes, int breakAt)
    {
        var content = new StreamContent(new BrokenBody(bytes, breakAt));
        content.Headers.ContentLength = bytes.Length;
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_position >= breakAt)
        {
            throw new IOException("the connection was reset");
        }

        var read = Math.Min(count, breakAt - _position);
        Array.Copy(bytes, _position, buffer, offset, read);
        _position += read;
        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
