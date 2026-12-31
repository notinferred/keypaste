using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>An item in two projects is named and used only through those that are on, also where it was picked by itself; one in a single project and picked goes on being used there.</summary>
[Trait("Level", "Unit")]
public sealed class ItemInTwoProjectsTests : IDisposable
{
    private static readonly EntryName _shared = new("env/shopfront", "Shared");
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-two-projects-").FullName;
    private readonly Vault _vault;

    public ItemInTwoProjectsTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = _shared.GroupPath, Title = _shared.Title });
        _vault.SetFields(_shared, [new FieldWrite("TOKEN", "made up", Protect: true)]);
        _vault.AddTag(_shared, "env:shopfront:dev");
        ProjectVariables.Set(_vault, "billing", "dev", "LEDGER", "made up");

        foreach (var project in new[] { "shopfront", "billing" })
        {
            ProjectRecords.EnsurePlace(_vault, project, "dev");
        }
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(false, false, "", "shopfront")]
    [InlineData(true, false, "shopfront", "shopfront")]
    [InlineData(true, true, "billing", "billing")]
    [InlineData(true, true, "shopfront", "shopfront")]
    [InlineData(true, false, "", "shopfront")]
    [InlineData(true, true, "", "")]
    [InlineData(false, true, "shopfront,billing", "shopfront,billing")]
    public void It_is_named_and_used_through_what_is_on(bool isPicked, bool isInTwo, string on, string through)
    {
        if (isInTwo)
        {
            _vault.AddTag(_shared, "env:billing:dev");
            ProjectRecords.EnsurePlace(_vault, "billing", "dev");
        }

        var identity = VaultIdentity.Of(_directory, _vault.Path);
        var held = LinkedAccess.Read(_vault, identity, AccessSentences.Defaults);
        held = LinkedAccess.Read(_vault, identity, Page().Choose([.. held.Places.Where(place => on.Split(',').Contains(place.Project)).Select(place => place.ProjectId)])(held));
        held = isPicked ? LinkedAccess.Read(_vault, identity, Page().Pick([], [_vault.EntryUuid(_shared)!])(held)) : held;
        var access = AgentAccess.AsItIsSet(held, AgentRules.Defaults with { Sentences = held.Sentences }, agent: null, DateTimeOffset.UnixEpoch);
        var name = _shared with { Uuid = _vault.EntryUuid(_shared) };
        var tags = _vault.Tags(name)!;

        if (!isPicked && on.Length == 0)
        {
            Assert.False(access.Permits(name, tags, "TOKEN"));
            return;
        }

        string[] expected = through.Length == 0 ? [] : through.Split(',');
        Assert.True(access.Permits(name, tags, "TOKEN"));
        Assert.Equal(expected.Order(StringComparer.Ordinal), access.Shown(name, tags).Select(ProjectTag.Read).Select(tag => tag.Project!).Order(StringComparer.Ordinal));
        Assert.All(new[] { "shopfront", "billing" }.Where(project => isInTwo || project == "shopfront"), project => Assert.Equal(expected.Contains(project), access.Permits(name, tags, "TOKEN", held.PlaceNamed(project, "dev"))));

        AgentScopePage Page() => new(held, Who.AllAgents, VaultContents.Read(_vault));
    }
}
