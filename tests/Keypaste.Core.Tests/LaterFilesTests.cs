using Keypaste.Core.Agents;
using Keypaste.Core.Browser;
using Keypaste.Core.Recent;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a later keypaste wrote in this computer's keypaste folder is kept or refused by this one, never replaced or misread.</summary>
[Trait("Level", "Integration")]
public sealed class LaterFilesTests : IDisposable
{
    private const string _password = "correct horse battery staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-later-files-").FullName;
    private readonly Vault _vault;

    public LaterFilesTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _password);
        _vault.Save();
    }

    private string Browsers => Path.Combine(_directory, "browsers.json");

    private PairingVault[] Vaults => [new PairingVault(_vault, edit => OwnersWrite.To(_vault, edit))];

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_pairings_file_of_a_later_version_is_never_replaced()
    {
        Pair("laptop");
        File.WriteAllText(Browsers, File.ReadAllText(Browsers).Replace("\"v\": 1", "\"v\": 2", StringComparison.Ordinal));
        var held = File.ReadAllText(Browsers);
        Assert.Contains("\"v\": 2", held, StringComparison.Ordinal);

        _ = new BrowserPairings(Browsers).TryAdd(Vaults, "work", BrowserIdentity.ChromeWebStore, Key(2), DateTimeOffset.UnixEpoch, out _);

        Assert.Equal(held, File.ReadAllText(Browsers));
    }

    /// <summary>What a later version keeps there isn't read as anything here, and the person is told what to do.</summary>
    [Theory]
    [InlineData("2")]
    [InlineData("1e30")]
    public void A_pairings_file_of_a_later_version_pairs_no_browser_and_says_to_update(string version)
    {
        Pair("laptop");
        File.WriteAllText(Browsers, File.ReadAllText(Browsers).Replace("\"v\": 1", $"\"v\": {version}", StringComparison.Ordinal));
        BrowserPairings pairings = new(Browsers);

        Assert.Empty(pairings.List([_vault]));
        Assert.Equal(PairingCheck.Unreadable, pairings.Verify([_vault], "laptop", BrowserIdentity.ChromeWebStore, Key(1), out _));
        Assert.False(pairings.Lists("laptop", BrowserIdentity.ChromeWebStore, Key(1)));
        Assert.Null(pairings.HomeId());
        Assert.False(pairings.TryRemove(Vaults, "laptop", out _, out var problem));
        Assert.Contains("update keypaste", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"v":"2"}""")]
    [InlineData("""{"v":1}""")]
    [InlineData("""{"v":0,"home":"x"}""")]
    public void A_damaged_pairings_file_is_still_replaced(string damaged)
    {
        File.WriteAllText(Browsers, damaged);
        Pair("laptop");
        Assert.Equal(["laptop"], new BrowserPairings(Browsers).List([_vault]).Select(pairing => pairing.Id));
    }

    [Theory]
    [InlineData("\"home\":", "\"later\": \"kept\", \"home\":")]
    [InlineData("\"identity\":", "\"later\": \"kept\", \"identity\":")]
    public void An_unknown_part_of_the_pairings_file_stays_when_another_browser_pairs(string from, string to)
    {
        Pair("laptop");
        File.WriteAllText(Browsers, File.ReadAllText(Browsers).Replace(from, to, StringComparison.Ordinal));
        Pair("work", 2);

        Assert.Equal(["laptop", "work"], new BrowserPairings(Browsers).List([_vault]).Select(pairing => pairing.Id).Order(StringComparer.Ordinal));
        Assert.Contains("\"later\": \"kept\"", File.ReadAllText(Browsers), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_part_of_an_agents_connection_stays_when_another_agent_is_disconnected()
    {
        var connections = AgentConnections.In(_directory);
        Assert.True(connections.TryDisconnect("claude-code", out var problem), problem);
        var path = Assert.Single(Directory.GetFiles(_directory, "agent-connections.json"));
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Id\":", "\"Later\":\"kept\",\"Id\":", StringComparison.Ordinal));
        Assert.True(connections.TryDisconnect("codex", out problem), problem);

        Assert.True(connections.Knows("claude-code"));
        Assert.Contains("\"Later\":\"kept\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    /// <summary>Half a character can be read and not written: that part goes, and the agent is disconnected all the same.</summary>
    [Fact]
    public void An_unknown_part_that_cannot_be_written_never_keeps_an_agent_connected()
    {
        var connections = AgentConnections.In(_directory);
        Assert.True(connections.TryDisconnect("claude-code", out var problem), problem);
        var path = Path.Combine(_directory, "agent-connections.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Id\":", "\"Bad\":[\"\\ud800\"],\"Later\":\"kept\",\"Id\":", StringComparison.Ordinal));
        Assert.True(connections.Knows("claude-code"));

        Assert.True(connections.TryDisconnect("codex", out problem), problem);

        Assert.True(connections.Knows("codex"));
        Assert.True(connections.Knows("claude-code"));
        Assert.Contains("\"Later\":\"kept\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.DoesNotContain("Bad", File.ReadAllText(path), StringComparison.Ordinal);
    }

    /// <summary>What was added to a connection was said of that one, and another ID is another connection.</summary>
    [Fact]
    public void An_unknown_part_of_an_agents_connection_goes_with_it()
    {
        var connections = AgentConnections.In(_directory);
        Assert.True(connections.TryDisconnect("claude-code", out var problem), problem);
        var path = Path.Combine(_directory, "agent-connections.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Id\":", "\"Later\":\"kept\",\"Id\":", StringComparison.Ordinal));
        Assert.True(connections.TryDisconnect("claude-code", out problem), problem);
        Assert.DoesNotContain("Later", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_part_of_a_recent_vault_stays_when_another_is_remembered()
    {
        var path = Path.Combine(_directory, "recent.toml");
        Assert.True(RecentVaults.Save(path, RecentVaults.Remember([], _vault.Path, DateTimeOffset.UnixEpoch)));
        File.AppendAllText(path, "later = \"kept\"\n");
        Assert.True(RecentVaults.TryLoad(path, out var vaults, out var problem), problem);
        Assert.True(RecentVaults.Save(path, RecentVaults.Remember(vaults, Path.Combine(_directory, "other.kdbx"), DateTimeOffset.UnixEpoch)));

        Assert.True(RecentVaults.TryLoad(path, out vaults, out problem), problem);
        Assert.Equal(2, vaults.Count);
        Assert.Contains("later = \"kept\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    /// <summary>A section holds so many keys; one more is left out, since a list the next start can't read is no list.</summary>
    [Fact]
    public void A_recent_vault_with_as_many_unknown_parts_as_fit_is_still_read_once_it_has_a_keyfile()
    {
        var path = Path.Combine(_directory, "recent.toml");
        Assert.True(RecentVaults.Save(path, RecentVaults.Remember([], _vault.Path, DateTimeOffset.UnixEpoch)));
        File.AppendAllText(path, string.Concat(Enumerable.Range(1, 6).Select(at => $"later_{at} = \"kept\"\n")));
        Assert.True(RecentVaults.TryLoad(path, out var vaults, out var problem), problem);

        Assert.True(RecentVaults.Save(path, RecentVaults.Remember(vaults, _vault.Path, DateTimeOffset.UnixEpoch, Path.Combine(_directory, "key"), 2)));

        Assert.True(RecentVaults.TryLoad(path, out vaults, out problem), problem);
        Assert.Equal((Path.Combine(_directory, "key"), 2), (Assert.Single(vaults).KeyfilePath, vaults[0].HardwareKeySlot));
        Assert.Contains("later_4 = \"kept\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    /// <summary>The file has a most it is read at: past it an unknown part goes before anybody's connection does.</summary>
    [Fact]
    public void A_connections_file_near_its_size_is_still_read_after_another_agent_is_disconnected()
    {
        const int size = 1024 * 1024;
        var connections = AgentConnections.In(_directory);
        Assert.True(connections.TryDisconnect("claude-code", out var problem), problem);
        Assert.True(connections.TryDisconnect("gemini", out problem), problem);
        var path = Path.Combine(_directory, "agent-connections.json");
        var held = File.ReadAllText(path);
        var at = held.IndexOf("\"Id\":", StringComparison.Ordinal);
        var last = held.LastIndexOf("\"Id\":", StringComparison.Ordinal);
        var written = held[..at] + "\"Big\":\"\"," + held[at..last] + "\"Small\":\"kept\"," + held[last..];
        File.WriteAllText(path, written.Replace("\"Big\":\"\"", $"\"Big\":\"{new string('x', size - written.Length - 20)}\"", StringComparison.Ordinal));
        Assert.True(connections.Knows("claude-code"));

        Assert.True(connections.TryDisconnect("codex", out problem), problem);

        Assert.InRange(new FileInfo(path).Length, 1, size);
        Assert.All(["claude-code", "gemini", "codex"], agent => Assert.True(connections.Knows(agent)));
        Assert.Contains("\"Small\":\"kept\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    private static string Key(byte first)
    {
        var key = new byte[32];
        key[0] = first;
        return Convert.ToBase64String(key);
    }

    private void Pair(string id, byte key = 1) =>
        Assert.True(new BrowserPairings(Browsers).TryAdd(Vaults, id, BrowserIdentity.ChromeWebStore, Key(key), DateTimeOffset.UnixEpoch, out var problem), problem);
}
