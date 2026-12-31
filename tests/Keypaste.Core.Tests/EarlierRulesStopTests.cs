using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>An earlier keypaste's rules written in the new form when keypaste stops before the file takes its place.</summary>
[Trait("Level", "Integration")]
public sealed class EarlierRulesStopTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-earlier-stop-").FullName;
    private readonly Vault _vault;
    private readonly AgentRulesFile _file;
    private readonly AgentRulesFile _shared;

    public EarlierRulesStopTests()
    {
        var path = Path.Combine(_directory, "vault.kdbx");
        var written = Path.Combine(AppContext.BaseDirectory, "UpgradeVaults", "v1.0.2", "rules");
        File.Copy(Path.Combine(written, "vault.kdbx"), path);
        _vault = ClaimedVault.Open(path, UpgradeFixture.Password);
        _file = AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, path));
        _shared = AgentRulesFile.Shared(_directory);
        Directory.CreateDirectory(Path.GetDirectoryName(_file.Path)!);
        File.Copy(Path.Combine(written, "agents.id"), _file.HomeIdPath);
        File.Copy(Path.Combine(written, "agents.toml"), _shared.Path);
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rules_counted_and_not_in_place_hold(bool isShared)
    {
        if (!isShared)
        {
            File.Move(_shared.Path, _file.Path);
        }

        var earlier = isShared ? null : File.ReadAllBytes(_file.Path);
        var refused = Refused(Rules());
        Assert.NotEmpty(refused);
        Assert.True(Rules().TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);
        File.Move(_file.Path, _file.Path + ".next");

        if (earlier is not null)
        {
            File.WriteAllBytes(_file.Path, earlier);
        }

        Assert.Equal(refused, Refused(Rules()));
        Assert.True(Rules().TryChange(rules => rules.Connecting("cursor"), out problem), problem);
        Assert.Equal(refused, Refused(Rules()));
        Assert.False(Rules().TryRewriteEarlierForm(() => true, () => [], out _, out _));
    }

    /// <summary>Reading before the log opens leaves the counted conversion for one owner to report, including the shared file.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_conversion_the_vault_counted_is_reported_once(bool isShared)
    {
        if (!isShared)
        {
            File.Move(_shared.Path, _file.Path);
        }

        var stopped = new SealedAgentRules(_file, () => _vault, new RulesWrite(), edit =>
        {
            Saved(edit);
            throw new InvalidOperationException("stopped");
        }, _shared);
        var refused = Refused(stopped);
        Assert.Throws<InvalidOperationException>(() => stopped.TryRewriteEarlierForm(() => true, () => [], out _, out _));

        Assert.Equal(refused, Refused(Rules()));
        Assert.False(Rules().TryRewriteEarlierForm(() => false, () => [], out _, out _));
        var writing = new RulesWrite();
        var owner = new SealedAgentRules(_file, () => _vault, writing, Saved, _shared);
        Assert.Equal(refused, Refused(owner));
        var id = Assert.IsType<string>(writing.IdForLine(_file.VaultKey));
        Assert.True(owner.TryRewriteEarlierForm(() => true, () => [], out var from, out var problem), problem);
        Assert.Equal(AgentRulesUpgrade.FirstFormat, from);
        Assert.Equal(id, writing.IdForLine(_file.VaultKey));
        Assert.Equal(refused, Refused(Rules()));
        Assert.False(Rules().TryRewriteEarlierForm(() => true, () => [], out _, out _));
    }

    private SealedAgentRules Rules() => new(_file, () => _vault, new RulesWrite(), Saved, _shared);

    private static List<string> Refused(SealedAgentRules rules)
    {
        Assert.True(rules.TryRead(out var read, out var problem), problem);
        Assert.Null(rules.Ignored);
        return [.. read.Sentences.Access.Where(sentence => !sentence.IsDefault && sentence.Answer == AccessRule.Block).Select(sentence => sentence.Id).Order(StringComparer.Ordinal)];
    }

    private AgentSave Saved(Func<Vault, bool> edit)
    {
        edit(_vault);
        _vault.Save();
        return AgentSave.Saved;
    }
}
