using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What an agent may save without asking is a value that isn't there yet; whether one is, the vault says, never the agent.</summary>
[Trait("Level", "Integration")]
public sealed class SavedUnaskedTests : IDisposable
{
    private const string _sent = "sk_test_made_up_sent";

    private const string _held = "sk_test_made_up_held";

    private readonly SuppliedValueOwner _owner = new();

    public SavedUnaskedTests() => _owner.Rules.Rules = TestRules.Open.Saying(AccessActions.Save, AccessRule.Allow, agent: "claude-code");

    public void Dispose() => _owner.Dispose();

    [Fact]
    public async Task A_new_key_is_saved_without_asking_and_its_line_names_the_setting()
    {
        var reply = await _owner.SaveAsync(Sent());

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (reply.Decision, reply.Method));
        Assert.Empty(_owner.Channel.SuppliedPrompts);
        Assert.Equal(_sent, Kept());
        Assert.Contains("set Save keys it was given to Without asking for this agent", reply.Reason, StringComparison.Ordinal);
        Assert.Contains(_owner.Rules.Rules.Sentences.Access[^1].Id, _owner.Log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ApprovalAnswer.Denied, _held)]
    [InlineData(ApprovalAnswer.ApprovedOnce, _sent)]
    public async Task A_key_that_is_there_is_asked_about_though_the_agent_names_no_item(ApprovalAnswer answer, string kept)
    {
        Hold();
        _owner.Channel.Answer = answer;
        _owner.Channel.AnswerSupplied = _ => (0, true);

        await _owner.SaveAsync(Sent());

        Assert.True(Assert.Single(Assert.Single(_owner.Channel.SuppliedPrompts).Targets).Replaces);
        Assert.Equal(kept, Kept());
    }

    [Fact]
    public async Task A_key_that_appears_before_the_write_is_asked_about_and_not_replaced()
    {
        _owner.BeforeWrite = Hold;

        var reply = await _owner.SaveAsync(Sent());

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.True(Assert.Single(Assert.Single(_owner.Channel.SuppliedPrompts).Targets).Replaces);
        Assert.Equal(_held, Kept());
    }

    [Fact]
    public async Task A_key_the_person_never_lets_it_save_is_refused_unasked()
    {
        _owner.Rules.Rules = TestRules.Open.Saying(AccessActions.Save, AccessRule.Block);

        var reply = await _owner.SaveAsync(Sent());

        Assert.Equal(AuditMethod.Blocked, reply.Method);
        Assert.Contains("set Save keys it was given to Never for all agents", reply.Reason, StringComparison.Ordinal);
        Assert.Empty(_owner.Channel.SuppliedPrompts);
    }

    [Fact]
    public async Task A_never_for_saving_also_refuses_a_save_over_a_key_that_is_there()
    {
        Hold();
        _owner.Rules.Rules = TestRules.Open.Saying(AccessActions.Save, AccessRule.Block).Saying(AccessActions.Replace, AccessRule.Allow);

        var reply = await _owner.SaveAsync(Sent());

        Assert.Equal(AuditMethod.Blocked, reply.Method);
        Assert.Empty(_owner.Channel.SuppliedPrompts);
        Assert.Equal(_held, Kept());
    }

    /// <summary>What is said of a folder holds for an item that is to be made in it, a new folder within it included.</summary>
    [Theory]
    [InlineData("work/new", AccessRule.Block, AuditMethod.Blocked)]
    [InlineData("work/deeper/new", AccessRule.Block, AuditMethod.Blocked)]
    [InlineData("work/new", AccessRule.Ask, AuditMethod.Prompt)]
    [InlineData("home/new", AccessRule.Block, AuditMethod.Allowed)]
    public async Task What_is_said_of_a_folder_holds_for_a_new_item_in_it(string item, AccessRule said, AuditMethod expected)
    {
        var folder = VaultContents.Read(_owner.Vault).Folders.Single(held => held.Name == "work");
        _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _owner.Channel.AnswerSupplied = _ => (0, true);
        _owner.Rules.Rules = _owner.Rules.Rules.SayingIn(_owner.Vault, AccessActions.Save, said, new AccessPlace { Folder = folder.Id, FolderName = folder.Name }, agent: "claude-code");

        var reply = await _owner.SaveAsync(new SaveRequest { Item = item, Field = "API_TOKEN", Reason = "a new key", Exposure = ["**"], Value = _sent });

        Assert.Equal(expected, reply.Method);
    }

    /// <summary>What an agent doesn't see of a folder holds for a new folder in it.</summary>
    [Theory]
    [InlineData("work/new", AuditMethod.OutOfScope)]
    [InlineData("work/deeper/new", AuditMethod.OutOfScope)]
    [InlineData("home/new", AuditMethod.Allowed)]
    public async Task A_new_folder_in_one_an_agent_does_not_see_is_not_seen_either(string item, AuditMethod expected)
    {
        var folder = VaultContents.Read(_owner.Vault).Folders.Single(held => held.Name == "work");
        var rules = _owner.Rules.Rules.SayingIn(_owner.Vault, AccessActions.DeleteForever, AccessRule.Ask, new AccessPlace());
        _owner.Rules.Rules = rules.Seeing(new SightSentence("never", Who.AllAgents, new AccessPlace { Vault = rules.Sentences.Vaults[^1].Id, Folder = folder.Id, FolderName = folder.Name }, Sight.Never));

        var reply = await _owner.SaveAsync(new SaveRequest { Item = item, Field = "API_TOKEN", Reason = "a new key", Exposure = ["**"], Value = _sent });

        Assert.Equal(expected, reply.Method);
    }

    private static SaveRequest Sent() => new() { Project = "acme", Environment = "dev", Key = "STRIPE_KEY", Reason = "a new key", Exposure = ["**"], Value = _sent };

    private void Hold()
    {
        Assert.Null(TerminalEdits.Apply(_owner.Vault, new EnvSetKey("acme", "dev", "STRIPE_KEY", null, NewSecret.Of(_held)), new EditScene(_owner.Clock.GetUtcNow()), shown: null).Refusal);
        _owner.Vault.Save();
    }

    private string? Kept() => _owner.Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "STRIPE_KEY"), "STRIPE_KEY"));
}
