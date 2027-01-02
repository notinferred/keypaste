using Keypaste.Core.Approval;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A tool that saves to a key hidden from it, or asks for one, gets what it would get for a key that isn't there, and no answer gives it the hidden one.</summary>
[Trait("Level", "Integration")]
public sealed class HiddenKeyTests : IDisposable
{
    private readonly DecidingOwner _owner = new();

    public void Dispose() => _owner.Dispose();

    /// <summary>The person is asked either way, sees which it is, and the tool reads the same after any answer.</summary>
    [Theory]
    [InlineData("save", ApprovalAnswer.Denied)]
    [InlineData("type", ApprovalAnswer.Denied)]
    [InlineData("ask", ApprovalAnswer.Denied)]
    [InlineData("item", ApprovalAnswer.Denied)]
    [InlineData("save", ApprovalAnswer.ApprovedOnce)]
    [InlineData("type", ApprovalAnswer.ApprovedOnce)]
    [InlineData("ask", ApprovalAnswer.ApprovedOnce)]
    [InlineData("item", ApprovalAnswer.ApprovedOnce)]
    public async Task A_hidden_key_is_asked_about_as_a_missing_one_and_never_given(string request, ApprovalAnswer answer)
    {
        _owner.Hide(_owner.ItemAt("HIDDEN_KEY"));
        _owner.Hide(_owner.ItemAt("Northwind"));
        _owner.Person.Says = ApprovalAnswer.Denied;
        var missing = await AskedAsync(request, "MISSING_KEY", "Work/Nowhere");
        Assert.False(_owner.Person.Last.HiddenKeyExists);
        _owner.Clock.Advance(TimeSpan.FromMinutes(2));
        _owner.Person.Says = answer;

        var hidden = await AskedAsync(request, "HIDDEN_KEY", "Work/Northwind");

        Assert.Equal(missing, hidden);
        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), hidden);
        Assert.Equal((2, true, false), (_owner.Person.Shown, _owner.Person.Last.HiddenKeyExists, _owner.Person.Last.KeyHasValue));
        Assert.Null(_owner.Person.LastQuestion!.OtherValue);
        Assert.Equal("prompt", _owner.Log.LastMethod);
        Assert.Equal(0, _owner.Writes);
        Assert.Equal(DecidingOwner.Secret, _owner.Vault.ReadEntries().Single(entry => entry.Title == "Northwind").Password);
    }

    /// <summary>A Never on it refuses it with no card, in the same words.</summary>
    [Theory]
    [InlineData("save")]
    [InlineData("type")]
    [InlineData("ask")]
    [InlineData("item")]
    public async Task A_key_set_to_never_is_refused_unasked(string request)
    {
        _owner.Say(AgentAccessTree.Every, AccessRule.Block, _owner.ItemAt("HIDDEN_KEY"));
        _owner.Say(AgentAccessTree.Every, AccessRule.Block, _owner.ItemAt("Northwind"));
        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;

        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await AskedAsync(request, "HIDDEN_KEY", "Work/Northwind"));

        Assert.Equal(0, _owner.Person.Shown);
        Assert.Equal("blocked", _owner.Log.LastMethod);
    }

    /// <summary>In a project the tool can't see, one that is there and one that isn't are both refused with no card.</summary>
    [Theory]
    [InlineData("save")]
    [InlineData("type")]
    [InlineData("ask")]
    public async Task A_hidden_project_refuses_what_is_there_and_what_isnt(string request)
    {
        _owner.Hide(_owner.ProjectAt("billing"));
        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;

        var hidden = await AskedAsync(request, "LEDGER_KEY", string.Empty, "billing");
        var missing = await AskedAsync(request, "MISSING_KEY", string.Empty, "billing");

        Assert.Equal(missing, hidden);
        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), hidden);
        Assert.Equal(0, _owner.Person.Shown);
    }

    /// <summary>Saving new keys without asking never replaces or reaches a hidden one: the person is asked.</summary>
    [Fact]
    public async Task A_hidden_key_asks_where_new_keys_are_saved_without_asking()
    {
        _owner.Hide(_owner.ItemAt("HIDDEN_KEY"));
        _owner.Change(rules => rules.Saying(AccessActions.Save, AccessRule.Allow));
        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;

        Assert.Equal(AuditDecision.Granted, (await _owner.SaveAsync("shop", "MISSING_KEY")).Decision);
        Assert.Equal(0, _owner.Person.Shown);

        Assert.Equal(AuditDecision.Denied, (await _owner.SaveAsync("shop", "HIDDEN_KEY")).Decision);
        Assert.Equal((1, 1), (_owner.Person.Shown, _owner.Writes));
    }

    private async Task<(AuditMethod, string)> AskedAsync(string request, string key, string item, string project = "shop")
    {
        if (request == "ask")
        {
            var asked = await _owner.ValueAsync(project, key);
            return (asked.Method, asked.Reason);
        }

        var saved = request == "item" ? await _owner.SaveItemAsync(item) : await _owner.SaveAsync(project, key, request == "type" ? null : DecidingOwner.Supplied);
        return (saved.Method, saved.Reason);
    }
}
