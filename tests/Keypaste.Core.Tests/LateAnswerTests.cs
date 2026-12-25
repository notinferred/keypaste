using System.Collections.Concurrent;
using System.Diagnostics;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A request nobody answered while its card was up: a real vault, the owner's own authority and log, and only the person and the clock
/// faked. The person can answer within the hour; a value waits for the agent to ask again, and a save completes without it.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LateAnswerTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _connection = "conn-one";
    private const string _typed = "SENTINEL-TYPED-LATE-52aa";
    private const string _supplied = "SENTINEL-SUPPLIED-LATE-91bd";
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);
    private static readonly EntryName _github = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-late-answer-").FullName;
    private readonly ManualClock _clock = new();
    private readonly AwayChannel _person = new();
    private readonly FakeAgentRules _rules = new();
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;
    private string _session = string.Empty;

    public LateAnswerTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _master);
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Username = "octocat", Password = "first-password" });
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_person, _clock, ApprovalLimits.Default) { KeepsUnanswered = true };

        Vault? Unlocked(SessionLifetime asked) => ReferenceEquals(asked, _lifetime) && asked.IsLive ? _vault : null;

        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime.IsLive ? _lifetime : null,
            new ApproverHandler(new VaultCredentialSource(() => Unlocked(_lifetime), _clock), new VaultEntryNameLister(() => Unlocked(_lifetime)), _gate, _rules),
            () => _log.Log,
            new SessionEnvironments(_gate, Unlocked, _clock, null),
            clock: _clock,
            saver: new SessionSaver(_gate, Unlocked, (_, apply) => OwnersWrite.To(_vault, apply, null), _clock, narrate: null));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _gate.Dispose();
        _person.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_late_yes_is_collected_by_the_same_request_once_with_the_value_the_vault_holds_then()
    {
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy"))).Method);

        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("decision").GetString() == "granted");
        Assert.True(_vault.UpdateEntry(_github, new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "second-password" }));
        _vault.Save();

        var collected = await AskAsync("deploy, now that you're back");

        Assert.Equal((AuditDecision.Granted, "second-password"), (collected.Decision, collected.Value));
        Assert.Equal(["denied", "granted"], _log.Lines().Select(line => line.GetProperty("decision").GetString()));

        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("again"))).Method);
    }

    [Fact]
    public async Task A_late_yes_answers_no_other_field_and_no_other_connection()
    {
        _rules.Rules = AgentRules.Defaults.Ruling(FieldType.Text, AccessRule.Ask);
        await UnansweredAsync(() => AskAsync("deploy"));
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy", field: "username"))).Method);
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy", connection: "conn-two"))).Method);
    }

    [Fact]
    public async Task A_late_yes_reaches_the_same_agent_on_another_of_its_connections_and_outlives_only_the_last_of_them()
    {
        await UnansweredAsync(() => AskAsync("deploy", bridge: "one"));
        await AttachedAsync("conn-two", "one");
        _authority.Disconnected(_connection);
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy", connection: "conn-three", bridge: "other"))).Method);
        Assert.Equal(AuditDecision.Granted, (await AskAsync("deploy", connection: "conn-two", bridge: "one")).Decision);

        await UnansweredAsync(() => AskAsync("deploy", connection: "conn-two", bridge: "one"));
        var kept = _gate.Open;
        _authority.Disconnected("conn-two");
        Assert.False(await _gate.ReopenAsync(kept[^1], Token));
    }

    [Fact]
    public async Task A_late_yes_is_not_given_to_another_item_that_looks_the_same()
    {
        await UnansweredAsync(() => AskAsync("deploy"));
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        Assert.NotEqual(DeletionOutcome.NothingMatched, _vault.RemoveEntry(_github));
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "another" });
        _vault.Save();

        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy"))).Method);
    }

    [Theory]
    [InlineData("request", "item-1", true)]
    [InlineData("another", "item-1", false)]
    [InlineData("request", "item-2", false)]
    public async Task A_late_yes_to_a_set_stands_for_the_same_request_and_items_whatever_the_card_shows(string request, string item, bool collected)
    {
        await UnansweredAsync(() => SetAsync("request", "item-1"));
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        var asking = SetAsync(request, item);

        if (!collected)
        {
            (await _person.NextAsync()).TrySetResult(ApprovalAnswer.Denied);
        }

        Assert.Equal(collected ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied, await asking);

        async Task<ApprovalAnswer> SetAsync(string asked, string uuid)
        {
            LateAsk.Current = new LateAsk(_connection, finishes: false, asked);
            var prompt = SetPrompt.For("Claude Code", "claude-code", [(_github with { Uuid = uuid }, "password"), (_github with { Uuid = uuid }, "username")], "deploy");
            return await _gate.AskAsync([uuid], prompt, Token, "claude-code");
        }
    }

    [Fact]
    public async Task A_late_no_is_told_to_the_same_request_without_a_second_card()
    {
        await UnansweredAsync(() => AskAsync("deploy"));
        await AnsweredLaterAsync(ApprovalAnswer.Denied);
        var cards = _person.Shown;

        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), await DecidedAsync(AskAsync("deploy")));
        Assert.Equal(cards, _person.Shown);
    }

    [Fact]
    public async Task Asking_again_while_the_opened_card_is_up_waits_for_that_card_and_shows_no_second()
    {
        await UnansweredAsync(() => AskAsync("deploy"));
        var reopened = _gate.ReopenAsync(Assert.Single(_gate.Open), Token).AsTask();
        var card = await _person.NextAsync();

        var again = AskAsync("deploy");
        card.TrySetResult(ApprovalAnswer.ApprovedOnce);

        Assert.Equal(AuditDecision.Granted, (await again).Decision);
        Assert.True(await reopened);
        Assert.Equal(2, _person.Shown);
        Assert.Empty(_gate.Open);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_agent_that_does_not_wait_is_told_it_was_asked_and_collects_the_answer_once(bool allowed)
    {
        var asked = await AskAsync("deploy", waits: false);
        var card = await _person.NextAsync();

        Assert.Equal((AuditDecision.Denied, AuditMethod.TimedOut, SessionAuthority.NotAnsweredYet), (asked.Decision, asked.Method, asked.Reason));
        Assert.Empty(_gate.Open);
        Assert.Equal(SessionAuthority.NotAnsweredYet, (await AskAsync("deploy", waits: false)).Reason);

        card.TrySetResult(allowed ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied);
        var collected = await EventuallyAsync(() => AskAsync("deploy", waits: false), reply => reply.Method != AuditMethod.TimedOut);

        Assert.Equal((allowed ? AuditDecision.Granted : AuditDecision.Denied, AuditMethod.Prompt, allowed ? "first-password" : null), (collected.Decision, collected.Method, collected.Value));
        Assert.Equal(1, _person.Shown);

        if (allowed)
        {
            Assert.Equal(AuditMethod.TimedOut, (await AskAsync("deploy", waits: false)).Method);
            await _person.NextAsync();
        }
    }

    [Fact]
    public async Task An_agent_that_comes_back_to_wait_waits_for_the_card_it_already_has()
    {
        await AskAsync("deploy", waits: false);
        var card = await _person.NextAsync();

        var waiting = AskAsync("deploy");
        card.TrySetResult(ApprovalAnswer.ApprovedOnce);

        Assert.Equal("first-password", (await waiting).Value);
        Assert.Equal(1, _person.Shown);
    }

    [Fact]
    public async Task A_card_nobody_waited_for_goes_to_the_persons_list_when_its_time_is_up()
    {
        await AskAsync("deploy", waits: false);
        await _person.NextAsync();
        Assert.Empty(_gate.Open);

        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
        await Eventually.HoldsAsync(() => _gate.Open.Count == 1, TimeSpan.FromSeconds(10), "the question never reached the list");
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        Assert.Equal("first-password", (await AskAsync("deploy", waits: false)).Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lock_ends_what_nobody_waited_for_answered_or_not(bool answered)
    {
        await AskAsync("deploy", waits: false);
        var card = await _person.NextAsync();

        if (answered)
        {
            _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
            await Eventually.HoldsAsync(() => _gate.Open.Count == 1, TimeSpan.FromSeconds(10), "the question never reached the list");
            await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        }

        _lifetime.Dispose();

        await Eventually.HoldsAsync(() => card.Task.IsCompleted && _gate.Open.Count == 0, TimeSpan.FromSeconds(10), "the card outlived the lock");
        Assert.NotEqual(AuditDecision.Granted, (await AskAsync("deploy", waits: false, attaches: false)).Decision);
    }

    [Fact]
    public async Task Two_agents_that_ask_for_the_same_thing_each_get_their_own_answer()
    {
        await AskAsync("deploy", waits: false);
        var first = await _person.NextAsync();
        await AskAsync("deploy", connection: "conn-two", waits: false);
        first.TrySetResult(ApprovalAnswer.ApprovedOnce);
        var second = await _person.NextAsync();

        Assert.Equal(AuditMethod.TimedOut, (await AskAsync("deploy", connection: "conn-two", waits: false)).Method);
        Assert.Equal("first-password", (await EventuallyAsync(() => AskAsync("deploy", waits: false), reply => reply.Method != AuditMethod.TimedOut)).Value);

        second.TrySetResult(ApprovalAnswer.ApprovedOnce);
        Assert.Equal("first-password", (await EventuallyAsync(() => AskAsync("deploy", connection: "conn-two", waits: false), reply => reply.Method != AuditMethod.TimedOut)).Value);
        Assert.Equal(2, _person.Shown);
    }

    [Fact]
    public async Task A_request_that_needs_no_question_is_answered_at_once_whether_or_not_the_agent_waits()
    {
        _rules.Rules = AgentRules.Defaults.Allowing(FieldType.Secret);

        Assert.Equal("first-password", (await AskAsync("deploy", waits: false)).Value);
        Assert.Equal(0, _person.Shown);
    }

    [Fact]
    public async Task A_save_nobody_waited_for_is_made_when_the_person_answers_and_told_to_the_same_request()
    {
        Assert.Equal(SessionAuthority.NotAnsweredYet, (await SaveAsync(waits: false)).Reason);
        var card = await _person.NextAsync();
        Assert.Equal(AuditMethod.TimedOut, (await SaveAsync(waits: false)).Method);

        card.TrySetResult(ApprovalAnswer.ApprovedOnce);
        await Eventually.HoldsAsync(() => _vault.Find(_github)!.Password == _typed, TimeSpan.FromSeconds(10), "the value was not saved");

        Assert.Equal(AuditDecision.Granted, (await SaveAsync()).Decision);
        Assert.Equal(1, _person.Shown);
    }

    [Fact]
    public async Task A_value_typed_late_is_saved_without_the_agent_and_the_same_request_is_told()
    {
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => SaveAsync())).Method);
        Assert.Equal("first-password", _vault.Find(_github)!.Password);

        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        var told = await SaveAsync();

        Assert.Equal((AuditDecision.Granted, "work/github", true), (told.Decision, told.Where, told.Recorded));
        Assert.Equal(_typed, _vault.Find(_github)!.Password);
        Assert.Equal(["denied", "granted"], _log.Lines().Select(line => line.GetProperty("decision").GetString()));
        Assert.DoesNotContain(_typed, _log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("hour")]
    [InlineData("lock")]
    [InlineData("disconnect")]
    public async Task An_open_question_ends_with_its_hour_its_unlock_and_its_connection(string end)
    {
        await UnansweredAsync(() => AskAsync("deploy"));
        await UnansweredAsync(() => SaveAsync());
        Assert.Equal(2, _gate.Open.Count);
        var kept = _gate.Open;

        switch (end)
        {
            case "hour":
                _clock.Advance(OpenQuestion.KeptFor);
                break;
            case "lock":
                _lifetime.Dispose();
                break;
            default:
                _authority.Disconnected(_connection);
                break;
        }

        foreach (var question in kept)
        {
            Assert.False(await _gate.ReopenAsync(question, Token));
        }

        await Eventually.HoldsAsync(() => _gate.Open.Count == 0, TimeSpan.FromSeconds(10), "a question stayed open");
        Assert.Equal("first-password", _vault.Find(_github)!.Password);
    }

    [Theory]
    [InlineData("deny")]
    [InlineData("save")]
    [InlineData("hour")]
    [InlineData("lock")]
    [InlineData("disconnect")]
    [InlineData("quit")]
    public async Task A_value_waiting_to_be_saved_is_let_go_once_it_is_answered_or_can_no_longer_be(string end)
    {
        await UnansweredAsync(() => SaveAsync(_supplied));
        var kept = Assert.Single(_gate.Open);
        Assert.Equal(_supplied, Held());

        switch (end)
        {
            case "deny":
                await AnsweredLaterAsync(ApprovalAnswer.Denied);
                break;
            case "save":
                await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
                break;
            case "hour":
                _clock.Advance(OpenQuestion.KeptFor);
                break;
            case "lock":
                _lifetime.Dispose();
                break;
            case "disconnect":
                _authority.Disconnected(_connection);
                break;
            default:
                _gate.Dispose();
                break;
        }

        await Eventually.HoldsAsync(() => Held().Length == 0 && _gate.Open.Count == 0, TimeSpan.FromSeconds(10), "the value was still held");

        if (end == "save")
        {
            await Eventually.HoldsAsync(() => _vault.Find(_github)!.Password == _supplied, TimeSpan.FromSeconds(10), "the value was not saved");
        }
        else
        {
            Assert.Equal("first-password", _vault.Find(_github)!.Password);
        }

        string Held() => ((SuppliedValuePrompt)kept.Prompt).Value.Text;
    }

    [Fact]
    public async Task Nothing_stays_open_where_the_owner_cannot_show_it()
    {
        _gate.KeepsUnanswered = false;

        await UnansweredAsync(() => AskAsync("deploy"));
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => SaveAsync())).Method);

        Assert.Empty(_gate.Open);
    }

    private static async Task<(AuditDecision, AuditMethod)> DecidedAsync(Task<CredentialReply> asked)
    {
        var reply = await asked;
        return (reply.Decision, reply.Method);
    }

    // What the person said reaches the gate after their card has closed, so an agent that doesn't wait can still ask a moment early.
    private static async Task<T> EventuallyAsync<T>(Func<Task<T>> ask, Func<T, bool> isAnswered)
    {
        T reply;
        var waited = Stopwatch.StartNew();

        do
        {
            Assert.True(waited.Elapsed < _patience, "the answer never came");
            await Task.Yield();
            reply = await ask();
        }
        while (!isAnswered(reply));

        return reply;
    }

    private async Task<T> UnansweredAsync<T>(Func<Task<T>> ask)
    {
        var asking = ask();
        await _person.NextAsync();
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
        return await asking;
    }

    private async Task AnsweredLaterAsync(ApprovalAnswer answer)
    {
        _clock.Advance(TimeSpan.FromMinutes(20));
        var opened = _gate.ReopenAsync(Assert.Single(_gate.Open), Token).AsTask();
        (await _person.NextAsync()).TrySetResult(answer);
        Assert.True(await opened);
    }

    private async Task AttachedAsync(string connection, string? bridge = null)
    {
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Bridge = bridge, Client = new AttachClient("Claude Code", "2.1.0", "claude-code") }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);
        _session = attached.Session!;
    }

    private async Task<CredentialReply> AskAsync(string reason, string field = "password", string connection = _connection, string? bridge = null, bool waits = true, bool attaches = true)
    {
        if (attaches)
        {
            await AttachedAsync(connection, bridge);
        }

        return await _authority.RequestAsync(
            new CredentialRequest { Entry = "work/github", Field = field, Reason = reason, Waits = waits, Exposure = ["**"], ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = _session },
            connection,
            Token);
    }

    private async Task<SaveReply> SaveAsync(string? value = null, bool waits = true)
    {
        await AttachedAsync(_connection);

        return await _authority.SaveAsync(
            new SaveRequest { Item = "work/github", Field = "password", Value = value, Waits = waits, Reason = "rotate", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = _session },
            _connection,
            Token);
    }

    /// <summary>A person whose cards wait until the test answers them.</summary>
    private sealed class AwayChannel : IApprovalChannel, IDisposable
    {
        private readonly SemaphoreSlim _raised = new(0);
        private readonly ConcurrentQueue<TaskCompletionSource<ApprovalAnswer>> _cards = [];
        private int _shown;

        public void Dispose() => _raised.Dispose();

        internal int Shown => Volatile.Read(ref _shown);

        internal async Task<TaskCompletionSource<ApprovalAnswer>> NextAsync()
        {
            Assert.True(await _raised.WaitAsync(_patience, Token), "no card was shown");
            Assert.True(_cards.TryDequeue(out var card));
            return card;
        }

        public ValueTask<ApprovalAnswer> AskAsync(SetPrompt prompt, CancellationToken cancellationToken) => new(CardAsync(cancellationToken));

        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken) => new(CardAsync(cancellationToken));

        public async ValueTask<SaveAnswer> AskToSaveAsync(SavePrompt prompt, CancellationToken cancellationToken) =>
            new(await CardAsync(cancellationToken), _typed);

        public async ValueTask<SuppliedAnswer> AskAsync(SuppliedValuePrompt prompt, CancellationToken cancellationToken) =>
            new(await CardAsync(cancellationToken), 0, true);

        private async Task<ApprovalAnswer> CardAsync(CancellationToken cancellationToken)
        {
            var card = new TaskCompletionSource<ApprovalAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var withdrawn = cancellationToken.Register(() => card.TrySetCanceled(cancellationToken));
            Interlocked.Increment(ref _shown);
            _cards.Enqueue(card);
            _raised.Release();
            return await card.Task;
        }
    }
}
