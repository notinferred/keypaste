using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What a connected tool asks for that needs a switch of its Scope that is off is asked about once: the person keeps it off, which is kept, or turns it on.
/// The tool is told nothing that says whether something matched.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SwitchedOffTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static readonly ScopeKind[] _outside = [ScopeKind.Logins, ScopeKind.Notes, ScopeKind.Cards, ScopeKind.Others, ScopeKind.PrivateKeys];

    private readonly DecidingOwner _owner = new() { Rules = { Rules = AgentRules.Defaults with { Agents = [TestRules.Theirs(DecidingOwner.Claude)] } } };

    public void Dispose() => _owner.Dispose();

    /// <summary>What is there and what isn't ask the same, wait the same and read the same once the person keeps it off, whether their answer comes in the call or later.</summary>
    [Theory]
    [InlineData("save", "Work/Northwind")]
    [InlineData("save", "Work/Nothing")]
    [InlineData("edit", "Work/Northwind")]
    [InlineData("edit", "Work/Nothing")]
    [InlineData("run", "Work/Northwind")]
    [InlineData("run", "Work/Nothing")]
    public async Task A_request_outside_projects_asks_once_whether_it_stays_off(string request, string item)
    {
        var asked = AskAsync(request, item);
        var card = await _owner.Person.NextAsync();

        Assert.Equal((AskedFor.SwitchOn, 0, DecidingOwner.Claude), (card.Question.Ask.For, card.Question.Ask.Keys.Count, card.Question.Ask.Who.Name));
        Assert.Equal(_outside, card.Question.Ask.SwitchesOff);
        Assert.False(asked.IsCompleted);
        card.Answer(ApprovalAnswer.KeptOff);

        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await asked.WaitAsync(_wait, DecidingOwner.Token));
        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await AskAsync(request, item).WaitAsync(_wait, DecidingOwner.Token));
        Assert.Equal((1, 0), (_owner.Person.Shown, _owner.Writes));
        Assert.Contains("keeps these off in Scope: Logins, Notes, Cards, Other items, ", _owner.Log.Text(), StringComparison.Ordinal);
        Assert.False(LinkedScope().HasOwnScope(Claude));
    }

    /// <summary>A no keeps nothing off: what is there and what isn't read the one refusal, nobody is asked again for the minute after it, and then they are.</summary>
    [Theory]
    [InlineData("read", "Work/Northwind")]
    [InlineData("read", "Work/Nothing")]
    [InlineData("save", "Work/Northwind")]
    [InlineData("save", "Work/Nothing")]
    [InlineData("edit", "Work/Northwind")]
    [InlineData("edit", "Work/Nothing")]
    [InlineData("run", "Work/Northwind")]
    [InlineData("run", "Work/Nothing")]
    public async Task A_no_refuses_the_request_and_is_asked_about_again_after_the_minute(string request, string item)
    {
        var unanswered = LinkedScope().OffUnanswered(Claude);
        var asked = AskAsync(request, item);
        (await _owner.Person.NextAsync()).Answer(ApprovalAnswer.Denied);

        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await asked.WaitAsync(_wait, DecidingOwner.Token));
        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await AskAsync(request, item).WaitAsync(_wait, DecidingOwner.Token));
        Assert.Equal((1, 0), (_owner.Person.Shown, _owner.Writes));
        Assert.Equal(unanswered, LinkedScope().OffUnanswered(Claude));
        Assert.DoesNotContain("keeps these off in Scope", _owner.Log.Text(), StringComparison.Ordinal);

        _owner.Clock.Advance(ApprovalLimits.Default.DenialCooldown);
        var again = AskAsync(request, item);
        (await _owner.Person.NextAsync()).Answer(ApprovalAnswer.Denied);
        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await again.WaitAsync(_wait, DecidingOwner.Token));
    }

    /// <summary>Reading is asked about before anything is looked for, so a key that is there and one that isn't are alike.</summary>
    [Theory]
    [InlineData("STRIPE_KEY")]
    [InlineData("NO_SUCH_KEY")]
    public async Task Reading_a_value_asks_about_reading_alone(string key)
    {
        var asked = ReadAsync(key);
        var card = await _owner.Person.NextAsync();

        Assert.Equal([ScopeKind.ReadValues], card.Question.Ask.SwitchesOff);
        card.Answer(ApprovalAnswer.KeptOff);

        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await asked.WaitAsync(_wait, DecidingOwner.Token));
        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await ReadAsync(key).WaitAsync(_wait, DecidingOwner.Token));
        Assert.Equal(1, _owner.Person.Shown);
    }

    /// <summary>Opening Settings grants nothing and leaves the request waiting; turning the switch on there has it decided again.</summary>
    [Fact]
    public async Task Turning_it_on_ends_the_question_and_decides_the_request_again()
    {
        var asked = ReadAsync("STRIPE_KEY");
        var card = await _owner.Person.NextAsync();

        Assert.True(_owner.Gate.PutBack(card.Question));
        await card.Closed.Task.WaitAsync(_wait, DecidingOwner.Token);
        Assert.False(asked.IsCompleted);
        await Eventually.HoldsAsync(() => _owner.Gate.Open.Count == 1, _wait, "the question left the list");

        Turn(ScopeKind.ReadValues, isOn: true);

        var value = await _owner.Person.NextAsync();
        Assert.Equal(AskedFor.Read, value.Question.Ask.For);
        value.Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal(AuditMethod.Prompt, (await asked.WaitAsync(_wait, DecidingOwner.Token)).Method);
        Assert.Empty(_owner.Gate.Open);
    }

    /// <summary>A switch the person turned off by hand, for the agent or for all agents it follows, is answered, and one turned on and off again too.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_switch_turned_off_by_hand_is_not_asked_about(bool isForAll)
    {
        var who = isForAll ? Who.AllAgents : Claude;

        foreach (var kind in _outside.Append(ScopeKind.ReadValues))
        {
            Turn(kind, isOn: true, who);
            Turn(kind, isOn: false, who);
        }

        Assert.Equal(NothingGiven.Method, (await AskAsync("edit", "Work/Northwind").WaitAsync(_wait, DecidingOwner.Token)).Method);
        Assert.Equal(NothingGiven.Method, (await ReadAsync("STRIPE_KEY").WaitAsync(_wait, DecidingOwner.Token)).Method);
        Assert.Equal(0, _owner.Person.Shown);
    }

    /// <summary>A search is answered at once with what it finds and raises the question beside it; what comes after it joins that card.</summary>
    [Fact]
    public async Task A_search_raises_the_question_and_waits_for_nothing()
    {
        Assert.Empty((await _owner.FindAsync("Northwind").WaitAsync(_wait, DecidingOwner.Token)).Found);
        var card = await _owner.Person.NextAsync();
        Assert.Equal(_outside, card.Question.Ask.SwitchesOff);

        Assert.Empty((await _owner.FindAsync("Northwind")).Found);
        var asked = AskAsync("edit", "Work/Northwind");
        Assert.False(asked.IsCompleted);
        card.Answer(ApprovalAnswer.KeptOff);

        Assert.Equal(NothingGiven.Method, (await asked.WaitAsync(_wait, DecidingOwner.Token)).Method);
        Assert.Empty((await _owner.FindAsync("Northwind")).Found);
        Assert.Equal(1, _owner.Person.Shown);
    }

    /// <summary>A search of one kind asks about that kind, and one of a project about none.</summary>
    [Fact]
    public async Task A_search_asks_only_about_what_it_could_find()
    {
        await _owner.FindAsync("key", project: "shop");
        await _owner.FindAsync("key", kind: ItemKind.Card);

        Assert.Equal([ScopeKind.Cards], (await _owner.Person.NextAsync()).Question.Ask.SwitchesOff);
        Assert.Equal(1, _owner.Person.Shown);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a-tool-nobody-connected")]
    public async Task A_tool_nobody_recognizes_never_raises_it(string? label)
    {
        await _owner.FindAsync("Northwind", label: label);
        await AskAsync("edit", "Work/Nothing", label).WaitAsync(_wait, DecidingOwner.Token);
        await _owner.ReadAsync("Work/Nothing", label: label).WaitAsync(_wait, DecidingOwner.Token);

        Assert.Equal(0, _owner.Person.Shown);
    }

    /// <summary>A save the person is asked this about outlasts its call, and is asked about itself once the switch is on.</summary>
    [Fact]
    public async Task A_save_goes_on_after_its_call_once_the_switch_is_on()
    {
        Assert.Equal(AuditMethod.TimedOut, (await _owner.SaveItemAsync("Work/Northwind", waits: false).WaitAsync(_wait, DecidingOwner.Token)).Method);
        await _owner.Person.NextAsync();

        Turn(ScopeKind.Logins, isOn: true);

        var save = await _owner.Person.NextAsync();
        Assert.Equal(AskedFor.Save, save.Question.Ask.For);
        save.Answer(ApprovalAnswer.ApprovedOnce);
        await Eventually.HoldsAsync(() => _owner.Writes == 1, _wait, "the save was never made");
    }

    /// <summary>A value asked for while it couldn't be found turns out to be stored once the switch is on, after the call ended: nothing is read for it, and the next same call asks for that field.</summary>
    [Fact]
    public async Task A_value_found_after_its_call_is_asked_about_by_the_next_one()
    {
        Turn(ScopeKind.ReadValues, isOn: true);
        Assert.Equal(AuditMethod.TimedOut, (await ValueAsync(waits: false)).Method);
        await _owner.Person.NextAsync();

        Turn(ScopeKind.Logins, isOn: true);
        var asked = ValueAsync(waits: true);

        var card = await _owner.Person.NextAsync();
        Assert.Equal(AskedFor.Read, card.Question.Ask.For);
        card.Answer(ApprovalAnswer.ApprovedOnce);
        Assert.NotNull((await asked).Release);
        Assert.Equal(2, _owner.Person.Shown);

        Task<ValueReply> ValueAsync(bool waits) =>
            _owner.ValueAsync(string.Empty, string.Empty, waits: waits, with: request => request with { Stage = string.Empty, Item = "Work/Northwind", Field = "password" }).WaitAsync(_wait, DecidingOwner.Token);
    }

    /// <summary>A field of a login the tool finds reads as one it doesn't have while it is a private key, so both ask about private keys.</summary>
    [Theory]
    [InlineData("deploy key")]
    [InlineData("no such field")]
    public async Task A_field_it_cant_find_of_an_item_it_finds_asks_about_private_keys(string field)
    {
        Assert.True(_owner.Vault.SetFields(new EntryName("Work", "Northwind"), [new FieldWrite("deploy key", DecidingOwner.Secret, Protect: true, FieldType.PrivateKey)]));
        _owner.Vault.Save();
        Turn(ScopeKind.Logins, isOn: true);
        Turn(ScopeKind.ReadValues, isOn: true);

        var asked = _owner.ReadAsync("Work/Northwind", field);
        var card = await _owner.Person.NextAsync();
        Assert.Equal([ScopeKind.PrivateKeys], card.Question.Ask.SwitchesOff);
        card.Answer(ApprovalAnswer.KeptOff);
        Assert.Equal(AuditMethod.InvalidRequest, (await asked.WaitAsync(_wait, DecidingOwner.Token)).Method);
    }

    /// <summary>What the person keeps off for one tool stays off for it once all agents have it on, and what they picked for all agents is still found.</summary>
    [Fact]
    public async Task What_is_kept_off_stays_off_when_all_agents_turn_it_on()
    {
        var asked = AskAsync("edit", "Work/Northwind");
        (await _owner.Person.NextAsync()).Answer(ApprovalAnswer.KeptOff);
        await asked.WaitAsync(_wait, DecidingOwner.Token);

        Turn(ScopeKind.Logins, isOn: true, Who.AllAgents);

        var page = new AgentScopePage(LinkedScope(), Claude, VaultContents.None);
        Assert.Equal((SwitchState.Off, true), (page.Switches.First(row => row.Kind == ScopeKind.Logins).State, page.IsOwn));
        Assert.Equal(NothingGiven.Method, (await AskAsync("edit", "Work/Northwind").WaitAsync(_wait, DecidingOwner.Token)).Method);
        Assert.Equal(1, _owner.Person.Shown);

        var item = _owner.ItemAt("Northwind").Item!;
        _owner.Change(rules => rules with { Sentences = new AgentScopePage(LinkedScope(), Who.AllAgents, VaultContents.None).Pick([], [item])(LinkedScope()) });
        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;
        Assert.Equal(AuditMethod.Prompt, (await AskAsync("edit", "Work/Northwind").WaitAsync(_wait, DecidingOwner.Token)).Method);

        _owner.Change(rules => rules with { Sentences = new AgentScopePage(LinkedScope(), Claude, VaultContents.None).FollowAll()(LinkedScope()) });
        Assert.Equal(SwitchState.On, new AgentScopePage(LinkedScope(), Claude, VaultContents.None).Switches.First(row => row.Kind == ScopeKind.Logins).State);
    }

    private static Who Claude { get; } = Who.Agent(DecidingOwner.Claude);

    private LinkedAccess LinkedScope() => _owner.Linked();

    private void Turn(ScopeKind kind, bool isOn, Who? who = null) =>
        _owner.Change(rules => rules with { Sentences = new AgentScopePage(LinkedScope(), who ?? Claude, VaultContents.None).Turn(kind, isOn)(LinkedScope()) });

    private async Task<(AuditMethod Method, string Reason)> ReadAsync(string key) =>
        await _owner.ReadAsync(_owner.Vault.ReadEntries().FirstOrDefault(entry => entry.Title == key) is { } held ? $"{held.GroupPath}/{held.Title}" : $"Work/{key}", key) is var read ? (read.Method, read.Reason) : default;

    private async Task<(AuditMethod Method, string Reason)> AskAsync(string request, string item, string? label = DecidingOwner.Claude)
    {
        switch (request)
        {
            case "save":
                var saved = await _owner.SaveItemAsync(item, label: label);
                return (saved.Method, saved.Reason);
            case "read":
                var read = await _owner.ReadAsync(item, label: label);
                return (read.Method, read.Reason);
            case "edit":
                var changed = await _owner.ChangeItemAsync(item, label: label);
                return (changed.Method, changed.Reason);
            default:
                var ran = await _owner.RunAsync("shop", label: label, with: run => run with { Project = null, Keys = null, References = [new RunReference("PASSWORD", KpReferences.For(EntryName.Parse(item), "password"))] });
                return (ran.Method, ran.Reason);
        }
    }
}
