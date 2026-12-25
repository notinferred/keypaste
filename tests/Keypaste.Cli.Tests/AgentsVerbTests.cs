using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste agents</c>: <c>rm</c> ends what an agent was allowed in every vault on this computer, and <c>start-over</c> goes through the
/// process holding the vault, which asks the person first.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AgentsVerbTests : IDisposable
{
    private readonly CliHarness _harness = new();

    public AgentsVerbTests() => _harness.Environment[VaultLocator.EnvironmentVariable] = _harness.VaultPath;

    public void Dispose() => _harness.Dispose();

    private string Home => _harness.Environment[KeypasteHome.EnvironmentVariable];

    private AgentRulesFile Rules => RulesOf(_harness.VaultPath);

    private AgentRulesFile RulesOf(string vault) => AgentRulesFile.For(Home, VaultIdentity.Of(KeypasteHome.Resolve(Home), vault));

    /// <summary>With nothing holding the vault, what an agent was allowed has ended by the next unlock, and stays ended once it is connected again under its name; a never stays.</summary>
    [Fact]
    public void Rm_ends_what_an_agent_was_allowed_without_opening_a_vault()
    {
        using var vault = ClaimedVault.Create(_harness.VaultPath, "correct horse battery staple");
        vault.Save();
        SealedAgentRules rules = new(Rules, () => vault, edit =>
        {
            edit(vault);
            vault.Save();
            return AgentSave.Saved;
        });
        Assert.True(rules.TryChange(held => held.Connecting("claude-code", "cursor").Letting(FieldType.Secret, "claude-code").Saying(FieldType.Note, AccessRule.Block, "claude-code"), out var problem), problem);

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "rm", "claude-code"));

        Assert.DoesNotContain("no vault opened here", _harness.Err, StringComparison.Ordinal);
        Assert.True(rules.TryRead(out var gone, out problem), problem);
        Assert.Equal(["cursor"], gone.Agents.Select(agent => agent.Name));
        Assert.True(rules.TryChange(held => held.Connecting("claude-code"), out problem), problem);
        Assert.True(rules.TryRead(out var again, out problem), problem);
        Assert.DoesNotContain(again.Sentences.Access, said => said.Answer == AccessRule.Allow);
        Assert.Contains(again.Sentences.Access, said => said.Who.Name == "claude-code" && said.Answer == AccessRule.Block);
        var log = File.ReadAllText(KeypasteHome.AuditPath(Home));
        Assert.Contains("\"method\":\"rules-changed\"", log, StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"terminal\"", log, StringComparison.Ordinal);
    }

    /// <summary>A name no vault has connected is disconnected all the same, since a vault that wasn't opened since may know it, and the terminal says to check it.</summary>
    [Fact]
    public void Rm_of_a_name_not_met_yet_says_to_check_it()
    {
        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "rm", "claud-code"));

        Assert.Contains("no vault opened here has connected an agent by that name", _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("rm")]
    [InlineData("rm", "a/b")]
    [InlineData("rm", "*")]
    [InlineData("ls")]
    [InlineData("set", "claude-code", "note=block")]
    [InlineData("forget", "claude-code", "0123456789ab")]
    public void Anything_else_is_refused_and_changes_nothing(params string[] arguments)
    {
        _harness.AssertExit(ExitCode.UsageError, _harness.Run(["agents", .. arguments]));

        Assert.False(File.Exists(Rules.Path));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(KeypasteHome.HomeIdPath(Home))!, "agent-connections.json")));
    }

    /// <summary>Rules that are ignored start over only once the person at the process holding the vault allows it, and never with no such process.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ignored_rules_start_over_only_once_the_person_allows_it(bool allows)
    {
        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "start-over"));
        Assert.Contains("Unlock the vault in the keypaste app", _harness.Err, StringComparison.Ordinal);

        await using var owner = SessionOwner.Start(_harness, records: true);
        owner.Settings.Rules = AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Block);
        owner.Settings.Ignored = SealedAgentRules.IgnoredText;
        owner.Asked.Change = allows ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied;

        _harness.AssertExit(allows ? ExitCode.Success : ExitCode.Refused, _harness.Run("agents", "start-over", "--vault", _harness.VaultPath));

        var asked = Assert.Single(owner.Asked.Changes);
        Assert.Equal(("Every agent", "keypaste agents start-over"), (asked.Item, asked.Command));
        Assert.Contains(asked.Changes, change => change.Contains("the old rules file is kept", StringComparison.Ordinal));
        Assert.Equal(allows ? null : SealedAgentRules.IgnoredText, owner.Settings.Ignored);
        Assert.Equal(allows ? AccessRule.Ask : AccessRule.Block, owner.Settings.Rules.ForTarget(new RuledType(FieldType.Note)).Rule);
    }
}
