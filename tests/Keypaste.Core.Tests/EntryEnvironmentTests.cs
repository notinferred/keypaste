using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The environments an item's preview lists, and whether an agent gets the item there without a person's answer.</summary>
[Trait("Level", "Integration")]
public sealed class EntryEnvironmentTests : IDisposable
{
    private static readonly EntryName _stripe = new("services", "Stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-entry-environment-tests-").FullName;
    private readonly ManualClock _clock = new();
    private static readonly AgentRules _allowing = (AgentRules.Defaults with { Sentences = AccessSentences.Defaults.Reading() }).Letting(FieldType.Secret);

    private readonly Vault _vault;

    public EntryEnvironmentTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "v.kdbx"), EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("dev")]
    [InlineData("prod")]
    public void No_environment_needs_an_answer_once_its_keys_are_read_without_asking(string stage)
    {
        Assert.True(_vault.SetFields(_stripe, [new FieldWrite("API_KEY", "k", Type: FieldType.Secret)]));
        Assert.True(_vault.AddTag(_stripe, $"env:billing:{stage}"));

        Assert.Equal(("billing", stage, (bool?)false), Line(_allowing));
        Assert.Equal(("billing", stage, (bool?)true), Line(AgentRules.Defaults));
        Assert.Equal(("billing", stage, (bool?)false), Line((AgentRules.Defaults with { Sentences = AccessSentences.Defaults.Reading() }).Letting(FieldType.Secret, "cursor")));
        Assert.Equal(("billing", stage, (bool?)null), Line(null));
    }

    [Fact]
    public void A_never_for_one_environment_is_said_of_that_one()
    {
        Assert.True(_vault.SetFields(_stripe, [new FieldWrite("API_KEY", "k", Type: FieldType.Secret)]));
        Assert.True(_vault.AddTag(_stripe, "env:billing:dev"));
        Assert.True(_vault.AddTag(_stripe, "env:billing:prod"));
        ProjectRecords.EnsurePlace(_vault, "billing", "prod");
        var prod = Access(_allowing).PlaceNamed("billing", "prod");
        var rules = _allowing.SayingIn(_vault, AccessActions.Read, AccessRule.Block, new AccessPlace { Project = prod.ProjectId, Stage = prod.EnvironmentId });

        Assert.Equal([false, true], EntryEnvironment.Read(_vault, _stripe, Access(rules), rules, _clock)!.Select(each => each.ApprovalRequired));
    }

    /// <summary>An expired item's variables are refused where it is tagged, as resolving the stage refuses them.</summary>
    [Fact]
    public void An_expired_items_variables_are_its_problems_in_each_stage()
    {
        var expired = new EntryName("services", "Old");
        _vault.AddEntry(new VaultEntry { GroupPath = expired.GroupPath, Title = expired.Title });
        _vault.SetExpiryUnchecked(expired, _clock.GetUtcNow().AddDays(-1));
        Assert.True(_vault.SetFields(expired, [new FieldWrite("API_KEY", "k")]));
        Assert.True(_vault.AddTag(expired, "env:billing:dev"));
        Assert.True(_vault.AddTag(_stripe, "env:billing:dev"));

        var problem = Assert.Single(Assert.Single(EntryEnvironment.Read(_vault, expired, Access(_allowing), _allowing, _clock)!).Problems);

        Assert.Equal("API_KEY", problem.Key);
        Assert.StartsWith("expired", problem.Reason, StringComparison.Ordinal);
        Assert.Empty(Assert.Single(EntryEnvironment.Read(_vault, _stripe, Access(_allowing), _allowing, _clock)!).Problems);
    }

    private (string Project, string Environment, bool? ApprovalRequired) Line(AgentRules? rules)
    {
        var line = Assert.Single(EntryEnvironment.Read(_vault, _stripe, rules is null ? null : Access(rules), rules ?? AgentRules.Defaults, _clock)!);
        return (line.Project, line.Environment, line.ApprovalRequired);
    }

    private LinkedAccess Access(AgentRules rules) => LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, _vault.Path), rules.Sentences);
}
