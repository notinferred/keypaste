using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The agent rules a person set for a project hold for its items under each name keypaste gives it, at every moment of the rename and
/// whichever write fails, and never for another project.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectRulesFollowTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _other = "cursor";
    private const string _key = "API_KEY";

    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType _note = new(FieldType.Note);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-project-rules-").FullName;
    private readonly AgentRulesFile _file;
    private Vault _vault;

    public ProjectRulesFollowTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        ProjectVariables.Set(_vault, "acme", _key, "acme-key");
        _vault.Save();
        _file = FileOf(_directory, VaultPath);
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(AccessRule.Block, null, false)]
    [InlineData(AccessRule.Block, null, true)]
    [InlineData(AccessRule.Block, _agent, false)]
    [InlineData(AccessRule.Block, _agent, true)]
    [InlineData(AccessRule.Allow, null, false)]
    [InlineData(AccessRule.Allow, null, true)]
    [InlineData(AccessRule.Allow, _agent, false)]
    [InlineData(AccessRule.Allow, _agent, true)]
    public void A_renamed_project_keeps_its_rule_and_leaves_none_under_its_old_name(AccessRule rule, string? agent, bool thisVault)
    {
        Set(Scope("acme", agent: agent, thisVault: thisVault), rule);

        Rename("acme", "billing");
        ProjectVariables.Set(_vault, "acme", _key, "another-key");
        _vault.Save();

        Assert.Equal(rule, Decided("billing", _agent));
        Assert.Equal(agent is null ? rule : AccessRule.Ask, Decided("billing", _other));
        Assert.Equal(AccessRule.Ask, Decided("acme", _agent));
    }

    /// <summary>The next change to the rules writes the new name into the file, after which the rename is not followed again.</summary>
    [Fact]
    public void A_later_change_seals_the_new_name_and_a_rule_for_the_old_one_stays_there()
    {
        Set(Scope("acme"), AccessRule.Block);
        Rename("acme", "billing");
        ProjectVariables.Set(_vault, "acme", _key, "another-key");
        _vault.Save();

        Set(Scope("acme"), AccessRule.Allow);
        Reopen();
        Set(Scope("acme", _note), AccessRule.Block);

        Assert.True(_file.TryRead(out var written, out var problem), problem);
        Assert.Equal(AccessRule.Block, written.RuleFor(_secret, null, "billing"));
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Decided("billing", _agent), Decided("acme", _agent)));
        Assert.Null(Sealer(_file).Ignored);
    }

    [Fact]
    public void Renames_one_after_the_other_and_back_carry_the_rule_each_time()
    {
        Set(Scope("acme"), AccessRule.Block);

        Rename("acme", "billing");
        Rename("billing", "payments");
        Assert.Equal(AccessRule.Block, Decided("payments", _agent));

        Rename("payments", "acme");
        Reopen();
        Assert.Equal(AccessRule.Block, Decided("acme", _agent));
        Assert.Equal(AccessRule.Ask, Read().ForTarget(_secret, _agent, ["billing"]).Rule);
        Assert.Equal(AccessRule.Ask, Read().ForTarget(_secret, _agent, ["payments"]).Rule);
    }

    [Fact]
    public void A_project_of_the_same_name_in_another_vault_keeps_its_rules()
    {
        var path = Path.Combine(_directory, "another.kdbx");
        using var another = ClaimedVault.Create(path, EnvStoreTests.MasterPassword);
        ProjectVariables.Set(another, "acme", _key, "their-key");
        another.Save();
        var theirs = Sealer(FileOf(_directory, path), another);
        Set(Scope("acme"), AccessRule.Block);
        Assert.True(theirs.TryChange(rules => rules.Setting(Scope("acme"), AccessRule.Block, confirmed: true), out var problem), problem);

        Rename("acme", "billing");

        Assert.Equal(AccessRule.Block, Decided("billing", _agent));
        Assert.True(theirs.TryRead(out var held, out problem), problem);
        Assert.Equal(AccessRule.Block, held.ForTarget(_secret, _agent, ["acme"]).Rule);
        Assert.Equal(AccessRule.Ask, held.ForTarget(_secret, _agent, ["billing"]).Rule);
    }

    /// <summary>Another computer that opens the vault keeps rules of its own, which follow a rename made here once it has the vault's save.</summary>
    [Fact]
    public void Another_homes_rules_for_the_vault_follow_too()
    {
        var home = Path.Combine(_directory, "other-home");
        var there = FileOf(home, VaultPath);
        Assert.True(Sealer(there).TryChange(rules => rules.Setting(Scope("acme"), AccessRule.Block, confirmed: true), out var problem), problem);
        Set(Scope("acme"), AccessRule.Allow);

        Rename("acme", "billing");
        Set(Scope("billing", _note), AccessRule.Block);
        Reopen();

        Assert.Equal(AccessRule.Allow, Decided("billing", _agent));
        Assert.True(Sealer(there).TryRead(out var held, out problem), problem);
        Assert.Equal((AccessRule.Block, AccessRule.Ask), (held.ForTarget(_secret, _agent, ["billing"]).Rule, held.ForTarget(_secret, _agent, ["acme"]).Rule));
    }

    [Theory]
    [InlineData(AccessRule.Block, AccessRule.Allow, AccessRule.Block)]
    [InlineData(AccessRule.Allow, AccessRule.Block, AccessRule.Block)]
    [InlineData(AccessRule.Allow, AccessRule.Ask, AccessRule.Ask)]
    [InlineData(null, AccessRule.Block, AccessRule.Block)]
    [InlineData(null, AccessRule.Allow, AccessRule.Ask)]
    public void A_rule_left_under_the_new_name_never_loosens_the_projects(AccessRule? carried, AccessRule left, AccessRule expected)
    {
        Set(Scope("billing"), left);
        Set(Scope("acme", _note), AccessRule.Block);

        if (carried is { } rule)
        {
            Set(Scope("acme"), rule);
        }

        Rename("acme", "billing");

        Assert.Equal(expected, Decided("billing", _agent));
    }

    /// <summary>Rules of different scopes, where the more specific one of one name would override the stricter one of the other.</summary>
    [Fact]
    public void A_specific_rule_of_one_name_never_overrides_a_stricter_broad_one_of_the_other()
    {
        Set(Scope("acme", agent: _agent), AccessRule.Allow);
        Set(Scope("acme", _note), AccessRule.Block);
        Set(Scope("billing") with { Type = null }, AccessRule.Block);
        Set(Scope("billing", _note, _other), AccessRule.Ask);

        Rename("acme", "billing");

        var held = Read();
        Assert.Equal(AccessRule.Block, held.ForTarget(_secret, _agent, ["billing"]).Rule);
        Assert.Equal(AccessRule.Block, held.ForTarget(_secret, _other, ["billing"]).Rule);
        Assert.Equal(AccessRule.Block, held.ForTarget(_note, _other, ["billing"]).Rule);
    }

    /// <summary>
    /// Whatever rules both names had, no agent gets more of any type than from the project before or than a rule left under the new
    /// name blocked, for an item of the project alone and for one another project holds too.
    /// </summary>
    [Fact]
    public void No_joined_rules_give_any_agent_more_than_either_name_did()
    {
        var random = new Random(20261224);

        for (var round = 0; round < 60; round++)
        {
            Assert.True(Sealer(_file).TryChange(rules => Drawn(rules, random), out var problem), problem);
            var before = Read();

            Rename("acme", "billing");
            var after = Read();

            foreach (var agent in (string?[])[null, _agent, _other])
            {
                foreach (var target in RuledType.All)
                {
                    var was = before.ForTarget(target, agent, ["acme"]);
                    var now = after.ForTarget(target, agent, ["billing"]);
                    Assert.False(was.IsStricterThan(now), $"round {round}: {target.Token} for {agent ?? "every agent"} was {was.Rule} and is {now.Rule}");
                    var left = before.ForTarget(target, agent, ["billing"]);
                    Assert.False(left is { Rule: AccessRule.Block, By.Project: "billing" } && now.Rule != AccessRule.Block, $"round {round}: {target.Token} for {agent ?? "every agent"} was blocked under the new name and is {now.Rule}");
                    was = before.ForTarget(target, agent, ["acme", "shared"]);
                    now = after.ForTarget(target, agent, ["billing", "shared"]);
                    Assert.False(was.IsStricterThan(now), $"round {round}: {target.Token} for {agent ?? "every agent"} beside another project was {was.Rule} and is {now.Rule}");
                }
            }

            Rename("billing", "acme");
        }
    }

    /// <summary>An agent's request is answered while a rename is being made, so the rule holds after each edit the rename is made of.</summary>
    [Fact]
    public void The_rule_holds_after_every_edit_of_the_rename()
    {
        Set(Scope("acme"), AccessRule.Block);
        var item = Home("acme").Uuid!;
        List<AccessRule> seen = [];
        _vault.Edited += (_, _) => seen.Add(DecidedNow(item));

        var rename = ProjectRename.Preview(_vault, "acme", "billing");
        Assert.True(rename.TryApply(_vault, out var problem), problem);

        Assert.True(seen.Count > 2, $"the rename made {seen.Count} edits");
        Assert.All(seen, rule => Assert.Equal(AccessRule.Block, rule));
    }

    /// <summary>A save the vault's file refuses takes the rename back, and the rule holds under the old name as before.</summary>
    [Fact]
    public void A_rename_taken_back_leaves_the_rule_as_it_was()
    {
        Set(Scope("acme"), AccessRule.Block);
        var before = _vault.Checkpoint();
        Assert.True(ProjectRename.Preview(_vault, "acme", "billing").TryApply(_vault, out var problem), problem);
        Assert.Equal(AccessRule.Block, Decided("billing", _agent));

        _vault.Restore(before);

        Assert.Equal(AccessRule.Block, Decided("acme", _agent));
        Assert.Equal(AccessRule.Ask, Read().ForTarget(_secret, _agent, ["billing"]).Rule);
    }

    /// <summary>keypaste ending before the save leaves the project and its rule under the old name; ending right after it leaves both under the new one.</summary>
    [Theory]
    [InlineData(false, "acme")]
    [InlineData(true, "billing")]
    public void A_rename_cut_short_leaves_the_project_and_its_rule_under_one_name(bool saved, string name)
    {
        Set(Scope("acme"), AccessRule.Block);
        var written = File.ReadAllText(_file.Path);
        Assert.True(ProjectRename.Preview(_vault, "acme", "billing").TryApply(_vault, out var problem), problem);

        if (saved)
        {
            _vault.Save();
        }

        Reopen();

        Assert.Equal([name], ProjectCatalog.Read(_vault).Names);
        Assert.Equal(AccessRule.Block, Decided(name, _agent));
        Assert.Equal(written, File.ReadAllText(_file.Path));
    }

    /// <summary>A rename writes the vault alone, so rules that cannot be written now still follow it.</summary>
    [Fact]
    public void A_rules_file_that_cannot_be_written_still_follows()
    {
        Set(Scope("acme"), AccessRule.Block);
        var refuses = new SealedAgentRules(_file, () => _vault, _ => new AgentSave(AgentSaveOutcome.Refused, "the vault was locked"));

        Rename("acme", "billing");
        Assert.False(refuses.TryChange(rules => rules.WithRun(_agent, run: false), out _));

        Assert.Equal(AccessRule.Block, Decided("billing", _agent));
        Assert.Null(Sealer(_file).Ignored);
    }

    private static TypeRule Scope(string project, RuledType? type = null, string? agent = null, bool thisVault = false) =>
        new(type ?? _secret, agent, thisVault, project, AccessRule.Ask);

    /// <summary>The rules with a few of each kind of scope under the project's name, the name it takes and another project's.</summary>
    private static AgentRules Drawn(AgentRules rules, Random random)
    {
        rules = rules.Rules.Aggregate(rules, (held, rule) => held.Setting(rule, null, confirmed: true)).WithRun(_agent, null).WithRun(_other, null);

        foreach (var project in (string?[])["acme", "billing", "shared", null])
        {
            for (var i = random.Next(5); i > 0; i--)
            {
                RuledType? type = random.Next(3) == 0 ? null : RuledType.All[random.Next(RuledType.All.Count)];
                var agent = random.Next(3) switch { 0 => null, 1 => _agent, _ => _other };
                rules = rules.Setting(new TypeRule(type, agent, random.Next(2) == 0, project, AccessRule.Ask), (AccessRule)random.Next(3), confirmed: true);
            }
        }

        return rules;
    }

    private static AgentRulesFile FileOf(string home, string vault) => AgentRulesFile.For(home, VaultIdentity.Of(home, vault));

    private SealedAgentRules Sealer(AgentRulesFile file, Vault? vault = null) => new(file, () => vault ?? _vault, edit =>
    {
        edit(vault ?? _vault);
        (vault ?? _vault).Save();
        return AgentSave.Saved;
    });

    private void Set(TypeRule scope, AccessRule rule) =>
        Assert.True(Sealer(_file).TryChange(rules => rules.Setting(scope, rule, confirmed: true), out var problem), problem);

    private void Rename(string project, string renamed)
    {
        Assert.True(ProjectRename.Preview(_vault, project, renamed).TryApply(_vault, out var problem), problem);
        _vault.Save();
    }

    private void Reopen()
    {
        _vault.Dispose();
        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
    }

    private AgentRules Read()
    {
        Assert.True(Sealer(_file).TryRead(out var rules, out var problem), problem);
        return rules;
    }

    private EntryName Home(string project)
    {
        var name = ProjectVariables.Home(project, EnvProfileNames.Default);
        return name with { Uuid = _vault.EntryUuid(name) };
    }

    /// <summary>What a request for the project's variable is decided as, by the projects its item's own tags name.</summary>
    private AccessRule Decided(string project, string agent)
    {
        var name = Home(project);
        return Read().Decide(agent, name.Uuid, _key, FieldType.Secret, ProjectTag.ProjectsOf(_vault.Tags(name)!)).Rule;
    }

    private AccessRule DecidedNow(string item)
    {
        var tags = _vault.ReadTags().Single(tagged => string.Equals(tagged.Name.Uuid, item, StringComparison.Ordinal)).Tags;
        return Read().Decide(_agent, item, _key, FieldType.Secret, ProjectTag.ProjectsOf(tags)).Rule;
    }
}
