using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A vault is a file on this computer: KeePassLib reads and writes any path holding <c>://</c> over the network, so a vault
/// or key file path that is a web address or a <c>data:</c> URI is refused before KeePassLib sees it, and no connection is made (THREATS T-9).
/// </summary>
[Trait("Level", "Integration")]
public sealed class KeePassInteropTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-interop-tests-").FullName;

    public KeePassInteropTests() => _listener.Start();

    private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Dispose()
    {
        _listener.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    [InlineData("ftp")]
    public void A_web_address_is_refused_as_no_file_and_nothing_connects(string scheme)
    {
        var address = $"{scheme}://127.0.0.1:{Port}/vault.kdbx";

        var refused = Assert.Throws<VaultException>(() => Vault.OpenReadOnly(address, "the-password").Dispose());

        Assert.False(_listener.Pending(), $"opening {address} connected to it");
        Assert.Contains("not a file on this computer", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_file_that_is_a_web_address_is_refused_and_nothing_connects()
    {
        var address = $"http://127.0.0.1:{Port}/vault.key";

        var refused = Assert.Throws<VaultException>(() => Vault.OpenReadOnly(Path.Combine(_directory, "vault.kdbx"), "the-password", address).Dispose());

        Assert.False(_listener.Pending(), $"opening with the key file {address} connected to it");
        Assert.Contains("not a file on this computer", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_URI_and_a_data_URI_are_refused_too()
    {
        var file = Path.Combine(_directory, "vault.kdbx");
        File.WriteAllBytes(file, [1, 2, 3]);

        foreach (var path in new[] { new Uri(file).AbsoluteUri, "data:application/octet-stream;base64,AQID" })
        {
            var refused = Assert.Throws<VaultException>(() => Vault.OpenReadOnly(path, "the-password").Dispose());
            Assert.Contains("not a file on this computer", refused.Message, StringComparison.Ordinal);
        }
    }
}
