using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>KeePassXC opens a vault keypaste 1.0.2 wrote once keypaste has upgraded it, and reads each split variable and the version as written.</summary>
[Trait("Level", "Process")]
public sealed class UpgradeTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-kpxc-upgrade-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void KeePassXC_opens_an_upgraded_vault_and_reads_each_variables_own_item()
    {
        var path = UpgradeFixture.Copy(_directory);
        using (var vault = ClaimedVault.Open(path, UpgradeFixture.Password))
        {
            Assert.NotNull(VaultUpgrade.Run(vault));
        }

        var key = new KeePassXcKey(UpgradeFixture.Password, null);
        Assert.Equal("sk-live-1\n", KeePassXcCli.Run(key, "show", path, "env/shop/API_KEY", "-s", "-a", "API_KEY"));
        Assert.Equal("https://api.shop.example\n", KeePassXcCli.Run(key, "show", path, "env/shop/api_url", "-a", "api_url"));
        Assert.Equal("sk-prod-1\n", KeePassXcCli.Run(key, "show", path, "env/shop/API_KEY (2)", "-s", "-a", "API_KEY"));

        var export = System.Xml.Linq.XDocument.Parse(KeePassXcCli.Run(key, "export", path, "-f", "xml"));
        Assert.Contains(export.Descendants("Item"), item => item.Element("Key")?.Value == "keypaste.format" && item.Element("Value")?.Value == VaultFormat.Written);
        Assert.DoesNotContain(export.Descendants("Value"), value => value.Value.Contains("\"type\":\"hidden\"", StringComparison.Ordinal));
    }
}
