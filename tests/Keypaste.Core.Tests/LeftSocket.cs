using System.Net.Sockets;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The socket a crashed app leaves at a pipe's name on macOS and Linux: its file is there and nothing listens.</summary>
internal sealed class LeftSocket : IDisposable
{
    private readonly string _path;

    internal LeftSocket(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a Windows pipe ends with its app, so no file is left behind");

        _path = Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + name);

        // The runtime removes the file it bound as it closes, so the file is moved first and stays.
        using var crashed = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        crashed.Bind(new UnixDomainSocketEndPoint(_path + "-"));
        crashed.Listen(1);
        File.Move(_path + "-", _path);
    }

    internal bool IsThere => File.Exists(_path);

    public void Dispose() => File.Delete(_path);
}
