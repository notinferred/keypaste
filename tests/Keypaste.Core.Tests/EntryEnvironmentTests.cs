using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The environments an item's preview lists, and whether an agent gets the item there without a person's answer.</summary>
[Trait("Level", "Integration")]
public sealed class EntryEnvironmentTests : IDisposable
{
    private static readonly EntryName _stripe = new("services", "Stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-entry-environment-tests-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeAgentRules _allowing = new() { Rules = AgentRules.Defaults.Allowing(FieldCategory.ProjectVariable, confirmed: true) };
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

    [Fact]
    public void An_unprotected_stage_needs_no_approval_once_project_variables_are_allowed()
    {
        Assert.True(_vault.AddTag(_stripe, "env:billing:dev"));

        var environment = Assert.Single(EntryEnvironment.Read(_vault, _stripe, _allowing, _clock)!);

        Assert.Equal(("billing", "dev", (bool?)false), (environment.Project, environment.Environment, environment.ApprovalRequired));
    }

    [Fact]
    public void A_protected_stage_needs_approval_on_every_line_although_project_variables_are_allowed()
    {
        Assert.True(_vault.AddTag(_stripe, "env:billing:dev"));
        Assert.True(_vault.AddTag(_stripe, "env:billing:prod"));

        var environments = EntryEnvironment.Read(_vault, _stripe, _allowing, _clock)!;

        Assert.Equal(2, environments.Count);
        Assert.All(environments, environment => Assert.True(environment.ApprovalRequired));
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

        var problem = Assert.Single(Assert.Single(EntryEnvironment.Read(_vault, expired, _allowing, _clock)!).Problems);

        Assert.Equal("API_KEY", problem.Key);
        Assert.StartsWith("expired", problem.Reason, StringComparison.Ordinal);
        Assert.Empty(Assert.Single(EntryEnvironment.Read(_vault, _stripe, _allowing, _clock)!).Problems);
    }
}
