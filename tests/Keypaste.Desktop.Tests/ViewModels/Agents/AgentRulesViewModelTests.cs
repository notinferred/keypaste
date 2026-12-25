using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>Agents › Every agent over the app's own authority: each change sealed by it, and Allow or a switch turned on only once the person confirmed it.</summary>
[Trait("Level", "Integration")]
public sealed class AgentRulesViewModelTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly AppAuthority _authority;

    public AgentRulesViewModelTests()
    {
#pragma warning disable CA2000 // The authority owns the session and disposes it.
        _authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _authority.Session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _authority.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void Allow_holds_only_once_the_person_confirms_it_and_names_what_it_releases()
    {
        using var model = new AgentRulesViewModel(_authority);

        model.ChooseCommand.Press(Choice(model, FieldType.Secret, AccessRule.Allow));

        Assert.True(model.IsConfirming);
        Assert.Equal("Every agent will receive every secret value without asking (the value).", model.ConfirmText);
        Assert.Equal(AccessRule.Ask, Held(FieldType.Secret));

        model.ConfirmGrantCommand.Press();

        Assert.False(model.IsConfirming);
        Assert.Equal(AccessRule.Allow, Held(FieldType.Secret));
        Assert.True(Choice(model, FieldType.Secret, AccessRule.Allow).IsChosen);
    }

    /// <summary>When an agent asks sets every type at once: Block and Ask at once, each type's default back only once confirmed where it releases a type (A50).</summary>
    [Fact]
    public void When_an_agent_asks_sets_every_type_and_its_defaults_come_back_once_confirmed()
    {
        using var model = new AgentRulesViewModel(_authority);
        Assert.Equal(("Each type's default", true), (model.AsksHeld, model.AsksMenu[0].IsChosen));

        model.ChooseEveryTypeCommand.Press((RuleChoice)model.AsksMenu[2].Parameter!);
        Assert.Equal((AccessRule.Block, AccessRule.Block, "Block"), (Held(FieldType.Text), Held(FieldType.Secret), model.AsksHeld));
        Assert.True(model.PerTypeOpen);

        model.ChooseEveryTypeCommand.Press((RuleChoice)model.AsksMenu[0].Parameter!);
        Assert.True(model.IsConfirming);
        Assert.Equal(AccessRule.Block, Held(FieldType.Text));
        model.ConfirmGrantCommand.Press();

        Assert.Equal((AccessRule.Allow, AccessRule.Ask, "Each type's default"), (Held(FieldType.Text), Held(FieldType.Secret), model.AsksHeld));
    }

    /// <summary>Can see says whether agents see usernames, which follows text values, and its menu sets them, an Allow only once confirmed (A50).</summary>
    [Fact]
    public void Can_see_follows_text_values_and_its_menu_sets_them()
    {
        using var model = new AgentRulesViewModel(_authority);
        Assert.Equal("Titles, groups, tags, URLs and usernames", model.CanSee);

        model.ChooseCommand.Press(model.CanSeeMenu[1].Parameter);
        Assert.Equal((AccessRule.Ask, "Titles, groups, tags and URLs; usernames when it asks"), (Held(FieldType.Text), model.CanSee));

        model.ChooseCommand.Press(model.CanSeeMenu[0].Parameter);
        Assert.True(model.IsConfirming);
        model.ConfirmGrantCommand.Press();
        Assert.Equal((AccessRule.Allow, true), (Held(FieldType.Text), model.CanSeeMenu[0].IsChosen));
    }

    [Fact]
    public void Always_allow_lasts_until_the_vault_locks_until_the_person_chooses_until_removed_and_back()
    {
        using var model = new AgentRulesViewModel(_authority);
        var untilLocked = model.LastsChoices[0];

        model.ChooseLastsCommand.Press(model.LastsChoices[1]);
        var removed = (Rules().AlwaysAllowLasts, model.LastsChoices[1].IsChosen);
        model.ChooseLastsCommand.Press(model.LastsChoices[0]);

        Assert.Equal(("Until the vault locks", true), (untilLocked.Words, untilLocked.IsChosen));
        Assert.Equal((AlwaysAllowLasts.UntilRemoved, true), removed);
        Assert.Equal(AlwaysAllowLasts.UntilLocked, Rules().AlwaysAllowLasts);
        Assert.False(model.IsConfirming);
    }

    [Fact]
    public void Cancel_leaves_the_rule_as_it_was()
    {
        using var model = new AgentRulesViewModel(_authority);

        model.ChooseCommand.Press(Choice(model, FieldType.Note, AccessRule.Allow));
        model.CancelGrantCommand.Press();

        Assert.False(model.IsConfirming);
        Assert.Equal(AccessRule.Ask, Held(FieldType.Note));
    }

    [Fact]
    public void Block_takes_effect_at_once()
    {
        using var model = new AgentRulesViewModel(_authority);

        model.ChooseCommand.Press(Choice(model, FieldType.File, AccessRule.Block));

        Assert.False(model.IsConfirming);
        Assert.Equal(AccessRule.Block, Held(FieldType.File));
        Assert.False(model.IsIgnored);
    }

    /// <summary>A private key leaves only under a rule naming it, which the person confirms here, named for what it gives.</summary>
    [Fact]
    public void Loosening_a_type_never_released_holds_only_once_confirmed()
    {
        using var model = new AgentRulesViewModel(_authority);

        model.ChooseCommand.Press(Choice(model, FieldType.PrivateKey, AccessRule.Ask));

        Assert.True(model.IsConfirming);
        Assert.Contains("private keys themselves", model.ConfirmText, StringComparison.Ordinal);
        Assert.Equal(AccessRule.Block, Held(FieldType.PrivateKey));

        model.ConfirmGrantCommand.Press();

        Assert.Equal(AccessRule.Ask, Held(FieldType.PrivateKey));
    }

    [Fact]
    public void Hosts_and_references_start_hidden_turn_on_once_confirmed_and_off_at_once()
    {
        var said = new SaidNotices();
        using var model = new AgentRulesViewModel(_authority) { Toast = said.Tell };
        Assert.False(model.ShowsLinkedHosts);
        var redrawn = Redrawn(model);

        model.ShowsLinkedHosts = true;

        Assert.True(model.IsConfirming);
        Assert.Equal("Every agent's searches will show the host in each item's Host field and which items its fields reference. What an agent sees reaches its AI tool's provider.", model.ConfirmText);
        Assert.Equal("Show hosts and references", model.ConfirmAction);
        Assert.Contains(nameof(AgentRulesViewModel.ShowsLinkedHosts), redrawn);
        Assert.False(model.ShowsLinkedHosts);
        Assert.False(Rules().ShowsLinkedHosts);

        model.ConfirmGrantCommand.Press();

        Assert.True(model.ShowsLinkedHosts);
        Assert.True(Rules().ShowsLinkedHosts);
        Assert.Equal(("Agents' searches show hosts and references.", ToastTone.Success), Assert.Single(said.All));

        model.ShowsLinkedHosts = false;

        Assert.False(model.IsConfirming);
        Assert.False(Rules().ShowsLinkedHosts);
        Assert.False(model.IsIgnored);
    }

    [Fact]
    public void Cancel_leaves_hosts_and_references_hidden()
    {
        using var model = new AgentRulesViewModel(_authority);

        model.ShowsLinkedHosts = true;
        model.CancelGrantCommand.Press();

        Assert.False(model.IsConfirming);
        Assert.False(model.ShowsLinkedHosts);
        Assert.False(Rules().ShowsLinkedHosts);
    }

    /// <summary>Every agent's run starts off, goes on only once the person confirms it, which an agent without its own run then follows, and goes off at once.</summary>
    [Fact]
    public void Every_agents_run_goes_on_once_confirmed_reaches_agents_without_their_own_and_goes_off_at_once()
    {
        using var model = new AgentRulesViewModel(_authority);
        Assert.False(model.RunsCommands);
        var redrawn = Redrawn(model);

        model.RunsCommands = true;

        Assert.True(model.IsConfirming);
        Assert.Equal(AgentRules.RunConfirmation, model.ConfirmText);
        Assert.Equal("Let agents run commands", model.ConfirmAction);
        Assert.Contains(nameof(AgentRulesViewModel.RunsCommands), redrawn);
        Assert.False(model.RunsCommands);
        Assert.False(Rules().EveryAgentRuns);

        model.ConfirmGrantCommand.Press();

        Assert.True(model.RunsCommands);
        Assert.True(Rules().Runs("claude-code"));

        model.RunsCommands = false;

        Assert.False(model.IsConfirming);
        Assert.False(Rules().Runs("claude-code"));
    }

    [Fact]
    public void Cancel_leaves_every_agents_run_off()
    {
        using var model = new AgentRulesViewModel(_authority);

        model.RunsCommands = true;
        model.CancelGrantCommand.Press();

        Assert.False(model.RunsCommands);
        Assert.False(Rules().EveryAgentRuns);
    }

    [Fact]
    public void Rules_changed_outside_keypaste_are_said_to_be_ignored()
    {
        _fixture.WriteRules("[[rules]]\npassword = \"allow\"\n");

        using var model = new AgentRulesViewModel(_authority);

        Assert.True(model.IsIgnored);
        Assert.StartsWith("keypaste isn't using this vault's agent rules, because their file doesn't match the vault. Every value that isn't blocked", model.Ignored, StringComparison.Ordinal);
        Assert.Contains("keypaste agents start-over", model.Ignored, StringComparison.Ordinal);
        Assert.True(Choice(model, FieldType.Secret, AccessRule.Ask).IsChosen);
    }

    [Fact]
    public void A_new_rule_says_its_one_agent_or_project_and_offers_a_choice_only_once_there_are_more()
    {
        using var model = new AgentRulesViewModel(_authority);

        Assert.Equal(["Every project"], model.ProjectOptions.Select(option => option.Words));
        Assert.False(model.ChoosesProject, "Every project alone was offered as a choice");
        Assert.Equal(model.AgentOptions.Count > 1, model.ChoosesAgent);

        Scope(model, FieldType.Secret, agent: null, project: "acme", AccessRule.Block);
        model.AddRuleCommand.Press();

        Assert.True(model.ChoosesProject, "a project a rule names was not offered beside Every project");
    }

    [Fact]
    public void A_narrowing_rule_for_a_project_is_set_listed_and_removed_at_once()
    {
        using var model = new AgentRulesViewModel(_authority);
        Scope(model, FieldType.Secret, agent: null, project: "acme", AccessRule.Block);

        model.AddRuleCommand.Press();

        Assert.False(model.IsConfirming);
        Assert.Equal(AccessRule.Block, Rules().RuleFor(new RuledType(FieldType.Secret), null, "acme"));
        var row = Assert.Single(model.ScopedRules);
        Assert.Equal("Secrets for every agent in project acme", row.Scope);
        Assert.Contains(model.ProjectOptions, option => option.Name == "acme");

        model.RemoveRuleCommand.Press(row);

        Assert.False(model.IsConfirming);
        Assert.Null(Rules().RuleFor(new RuledType(FieldType.Secret), null, "acme"));
        Assert.Empty(model.ScopedRules);
    }

    /// <summary>A scoped Allow is put to the person as the Confirmation form, naming its scope, and holds only once confirmed.</summary>
    [Fact]
    public void A_scoped_allow_holds_only_once_confirmed()
    {
        using var model = new AgentRulesViewModel(_authority);
        Scope(model, FieldType.Secret, agent: null, project: "acme", AccessRule.Allow);

        model.AddRuleCommand.Press();

        Assert.True(model.IsConfirming);
        var form = Assert.IsType<LooseningForm>(model.Form);
        Assert.Equal("Allow Every agent to get secrets without asking in project acme?", form.Title);
        Assert.Equal("Every agent will receive every secret value without asking (the value).", form.Statement);
        Assert.Contains(new LooseningFact("Project", "acme"), form.Facts);
        Assert.Null(Rules().RuleFor(new RuledType(FieldType.Secret), null, "acme"));

        form.Confirm.Execute(null);

        Assert.False(model.IsConfirming);
        Assert.Equal(AccessRule.Allow, Rules().RuleFor(new RuledType(FieldType.Secret), null, "acme"));
        Assert.Equal(AccessRule.Ask, Held(FieldType.Secret));
    }

    /// <summary>A rule naming a private key for one agent says it releases the raw key, and Cancel leaves the rules as they were.</summary>
    [Fact]
    public void Cancel_leaves_the_rules_unchanged_and_a_private_key_rule_says_it_releases_the_raw_value()
    {
        using var model = new AgentRulesViewModel(_authority);
        var before = Rules();
        Scope(model, FieldType.PrivateKey, agent: "claude-code", project: null, AccessRule.Allow);

        model.AddRuleCommand.Press();

        Assert.True(model.IsConfirming);
        Assert.Contains("This releases the raw private key itself", model.ConfirmText, StringComparison.Ordinal);
        Assert.Contains(new LooseningFact("Agent", "claude-code"), model.Form!.Facts);

        model.CancelGrantCommand.Press();

        Assert.False(model.IsConfirming);
        Assert.Equal(before, Rules());
        Assert.Null(Rules().RuleFor(new RuledType(FieldType.PrivateKey), "claude-code"));
    }

    /// <summary>Removing a Block that holds back an Allow releases values unasked, so the removal is confirmed first.</summary>
    [Fact]
    public void Removing_a_scoped_block_under_an_allow_is_confirmed_first()
    {
        using var model = new AgentRulesViewModel(_authority);
        model.ChooseCommand.Press(Choice(model, FieldType.Secret, AccessRule.Allow));
        model.ConfirmGrantCommand.Press();
        Scope(model, FieldType.Secret, agent: null, project: "acme", AccessRule.Block);
        model.AddRuleCommand.Press();
        var row = Assert.Single(model.ScopedRules);

        model.RemoveRuleCommand.Press(row);

        Assert.True(model.IsConfirming);
        Assert.Equal("Remove rule", model.ConfirmAction);
        Assert.Equal(AccessRule.Block, Rules().RuleFor(new RuledType(FieldType.Secret), null, "acme"));

        model.ConfirmGrantCommand.Press();

        Assert.Null(Rules().RuleFor(new RuledType(FieldType.Secret), null, "acme"));
    }

    private static void Scope(AgentRulesViewModel model, FieldType type, string? agent, string? project, AccessRule rule)
    {
        model.NewType = model.TypeOptions.Single(option => option.Type == new RuledType(type));
        model.NewAgent = new ScopeOption(agent ?? "Every agent", Name: agent);
        model.NewProject = new ScopeOption(project ?? "Every project", Name: project);
        model.ChooseNewRuleCommand.Press(model.NewRuleChoices.Single(choice => choice.Rule == rule));
    }

    private AccessRule Held(FieldType type) => Rules().ForTarget(new RuledType(type)).Rule;

    private AgentRules Rules()
    {
        Assert.True(_authority.TryRules(out var rules, out _));
        return rules;
    }

    /// <summary>The properties the model says changed from now on, as a bound switch reads them again.</summary>
    private static List<string?> Redrawn(AgentRulesViewModel model)
    {
        List<string?> changed = [];
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        return changed;
    }

    private static CategoryChoice Choice(AgentRulesViewModel model, FieldType type, AccessRule rule) =>
        model.Rows.Single(row => row.Category == new RuledType(type)).Choices.Single(choice => choice.Rule == rule);
}
