using System.Collections.Concurrent;
using System.Diagnostics;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Local;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A request nobody answered while its card was up: a real vault, the owner's own authority and log, and only the person and the clock
/// faked. The person can answer while it is kept; a value waits for the agent to ask again, and a save completes without it.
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

    private static readonly EntryName _keys = new("work", "keys");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-late-answer-").FullName;
    private readonly ManualClock _clock = new();
    private readonly AwayChannel _person = new();
    private readonly FakeAgentRules _rules = new();
    private readonly ApprovalGate _gate;
    private Vault _vault;
    private Action? _duringWrite;
    private Action? _beforeSaved;
    private int _writing;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;
    private readonly ConcurrentQueue<SaveEnd> _ends = [];
    private AgentSave? _fails;
    private string _session = string.Empty;

    public LateAnswerTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _master);
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Username = "octocat", Password = "first-password" });
        ProjectVariables.Set(_vault, "acme", "DATABASE_URL", "postgres");
        _vault.AddEntry(new VaultEntry { GroupPath = _keys.GroupPath, Title = _keys.Title, Password = "unused" });
        Assert.True(_vault.AddTag(_keys, "env:acme"));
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
            saver: new SessionSaver(_gate, Unlocked, (_, apply) => Written(apply, change => _duringWrite is null ? OwnersWrite.To(_vault, change, _fails) : Merging(change)), _clock, narrate: null, ended: _ends.Enqueue),
            changer: new SessionItemChanger(_gate, Unlocked, (_, apply) => Written(apply, change => OwnersWrite.To(_vault, change, null)), _clock, narrate: null),
            values: new SessionValues(_gate, (_, apply) => Written(apply, change => OwnersWrite.To(_vault, change, null)), narrate: null));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        // A value is seen in the open vault before its file is written, so a test can end while a save it made goes on.
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _writing) == 0, _patience), "a save never ended");
        _gate.Dispose();
        _person.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_late_yes_is_collected_by_the_same_request_once()
    {
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy"))).Method);

        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("decision").GetString() == "granted");

        var collected = await AskAsync("deploy");

        Assert.Equal((AuditDecision.Granted, "first-password"), (collected.Decision, collected.Value));
        Assert.Equal(["denied", "granted"], _log.Lines().Select(line => line.GetProperty("decision").GetString()));

        // The value went out once, so the same request is told that, and one for another reason is asked about.
        var repeated = await AskAsync("deploy");
        Assert.Equal((AuditDecision.Denied, AuditMethod.Repeated, null), (repeated.Decision, repeated.Method, repeated.Value));
        Assert.Equal("repeated", _log.LastMethod);
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("again"))).Method);
    }

    /// <summary>A yes is for the reason the person read, so a request that gives another one is asked about and never takes it.</summary>
    [Fact]
    public async Task A_late_yes_is_not_for_another_reason()
    {
        await UnansweredAsync(() => AskAsync("deploy"));
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        var other = AskAsync("send it to a friend");
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.Denied);

        Assert.Null((await other).Value);
    }

    /// <summary>A yes given once the item left what the agent finds, was set to Never, or values stopped being read gives nothing, and the reply is the one for what isn't there. Only what the agent can find is asked about.</summary>
    [Theory]
    [InlineData("off", "out-of-scope")]
    [InlineData("never", "blocked")]
    [InlineData("not read", "blocked")]
    public async Task A_late_yes_gives_nothing_that_was_turned_off_since(string since, string method)
    {
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy"))).Method);
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        _rules.Rules = since switch
        {
            "off" => _rules.Rules.Viewing("env/**"),
            "never" => _rules.Rules.Saying(AccessActions.Read | AccessActions.Use, AccessRule.Block),
            _ => _rules.Rules with { Sentences = _rules.Rules.Sentences with { Reading = [] } },
        };
        var asked = AskAsync("deploy");

        if (since != "never")
        {
            (await _person.NextAsync()).TrySetResult(ApprovalAnswer.Denied);
        }

        var refused = await asked.WaitAsync(_patience, Token);

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (refused.Decision, refused.Method, refused.Value));
        Assert.Equal((NothingGiven.Reason, method), (refused.Reason, _log.LastMethod));
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("decision").GetString() == "granted");
    }

    /// <summary>A yes is for the value the card was about, so one put there since is asked about.</summary>
    [Fact]
    public async Task A_late_yes_is_not_for_a_value_put_there_since()
    {
        await UnansweredAsync(() => AskAsync("deploy"));
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        Assert.True(_vault.UpdateEntry(_github, new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "second-password" }));
        _vault.Save();

        var asked = AskAsync("deploy");
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.ApprovedOnce);

        Assert.Equal("second-password", (await asked).Value);
    }

    /// <summary>The person edits the item while the request waits: the repeat is still the same request, and their yes, given after the edit, is for the item as it is then.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task An_edit_while_a_request_waits_leaves_it_one_request_and_its_yes_collected(bool changesWhatTheCardSays, bool repeats)
    {
        await UnansweredAsync(() => AskAsync("deploy"));
        var ends = Assert.Single(_gate.Open).Ends;

        for (var edit = 1; edit <= 3; edit++)
        {
            Edit($"password-{edit}", changesWhatTheCardSays ? _clock.GetUtcNow().AddDays(edit) : null);

            if (repeats)
            {
                Assert.Equal(AuditMethod.TimedOut, (await AskAsync("deploy", waits: false)).Method);
            }
        }

        var open = Assert.Single(_gate.Open);
        Assert.Equal((repeats ? 4 : 1, ends), (open.Attempts, open.Ends));
        Assert.Equal(1, _person.Shown);

        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        Assert.Equal("password-3", (await AskAsync("deploy", waits: false)).Value);
        Assert.Equal(2, _person.Shown);
    }

    /// <summary>A card that came up after the edit was about the item as it was then, so the call that waited for it gets its value and no second card.</summary>
    [Fact]
    public async Task An_edit_before_a_waiting_calls_card_comes_up_asks_once()
    {
        var other = OtherAsync("codex");
        var first = await _person.NextAsync();
        var asked = AskAsync("deploy");
        await Eventually.HoldsAsync(() => _gate.InLine == 2, _patience, "the request never joined the line");
        Edit("second-password");

        first.TrySetResult(ApprovalAnswer.Denied);
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.ApprovedOnce);

        Assert.Equal("second-password", (await asked.WaitAsync(_patience, Token)).Value);
        await other;
        Assert.Equal(2, _person.Shown);
    }

    /// <summary>What the card up says changed, so the repeat's card takes its place, and the call that waited with the first has that one's answer.</summary>
    [Fact]
    public async Task An_edit_while_the_card_is_up_replaces_it_for_every_call()
    {
        var first = AskAsync("deploy");
        var before = await _person.NextAsync();
        Edit("second-password", _clock.GetUtcNow().AddDays(3));

        var second = AskAsync("deploy");
        var now = await _person.NextAsync();
        now.TrySetResult(ApprovalAnswer.ApprovedOnce);

        var replies = await Task.WhenAll(first, second).WaitAsync(_patience, Token);
        Assert.Equal([null, "second-password"], replies.Select(reply => reply.Value).Order());
        Assert.Contains(replies, reply => reply.Method == AuditMethod.Repeated);
        Assert.True(before.Task.IsCompleted);
        Assert.Equal(2, _person.Shown);
    }

    private void Edit(string password, DateTimeOffset? expires = null)
    {
        Assert.True(_vault.UpdateEntry(_github, new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = password }));

        if (expires is { } at)
        {
            Assert.True(_vault.SetExpiry(_github, at));
        }

        _vault.Save();
    }

    /// <summary>An agent can call itself something else with each request, which makes the request no other one; its line has the name it gave.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("claude-code")]
    public async Task A_late_yes_is_collected_whatever_name_the_request_gives(string? label)
    {
        await UnansweredAsync(() => AskAsync("deploy", name: "first-tool", label: label));
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        Assert.Equal(AuditDecision.Granted, (await AskAsync("deploy", name: "second-tool", label: label).WaitAsync(_patience, Token)).Decision);
        Assert.Equal(["first-tool", "second-tool"], _log.Lines().Select(line => line.GetProperty("client").GetProperty("name").GetString()));
    }

    /// <summary>A variable that has a value is given as its field is, and collected whatever name the request gives.</summary>
    [Fact]
    public async Task A_late_yes_to_a_variable_is_collected_whatever_name_the_request_gives()
    {
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskVariableAsync("first-tool", "1.0"))).Method);
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        var collected = await AskVariableAsync("second-tool", "2.0").WaitAsync(_patience, Token);

        Assert.Equal((AuditDecision.Granted, "postgres"), (collected.Decision, collected.Value));
        Assert.Equal(["first-tool", "second-tool"], _log.Lines().Select(line => line.GetProperty("client").GetProperty("name").GetString()));

        async Task<ValueReply> AskVariableAsync(string name, string version)
        {
            await AttachedAsync(_connection);

            return await _authority.RequestValueAsync(
                new ValueRequest { Project = "acme", Stage = "dev", Variable = "DATABASE_URL", Reason = "verify", Exposure = ["**"], ClientName = name, ClientVersion = version, ClientLabel = "claude-code", Vault = VaultPath, Session = _session },
                _connection,
                Token);
        }
    }

    /// <summary>A test that ends as soon as it sees a value waits for its save, whose folder it deletes.</summary>
    [Fact]
    public async Task The_folder_stays_until_a_save_has_ended()
    {
        TaskCompletionSource saving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim goesOn = new();
        var other = new LateAnswerTests
        {
            _beforeSaved = () =>
            {
                saving.TrySetResult();
                goesOn.Wait(_patience);
            },
        };
        await other.UnansweredAsync(() => other.SaveAsync());
        var answered = Task.Run(() => other.AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce), Token);
        await saving.Task.WaitAsync(_patience, Token);

        var ending = Task.Run(other.Dispose, Token);
        await Task.WhenAny(ending, Task.Delay(TimeSpan.FromMilliseconds(300), Token));
        var hasEnded = ending.IsCompleted;
        var isThere = File.Exists(other.VaultPath);
        goesOn.Set();
        await Task.WhenAll(answered, ending);

        Assert.Equal((false, true), (hasEnded, isThere));
        Assert.False(Directory.Exists(other._directory));
    }

    [Fact]
    public async Task A_late_yes_answers_no_other_field_and_no_other_connection()
    {
        _rules.Rules = TestRules.Open.Saying(FieldType.Text, AccessRule.Ask);
        await UnansweredAsync(() => AskAsync("deploy"));
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy", field: "username"))).Method);
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy", connection: "conn-two"))).Method);
    }

    [Fact]
    public async Task A_late_yes_reaches_the_same_agent_on_another_of_its_connections_and_outlives_only_the_last_of_them()
    {
        PipeCaller.CurrentBridge = new PipePeer(7001, null, null);
        await UnansweredAsync(() => AskAsync("deploy", bridge: "one"));
        await AttachedAsync("conn-two", "one");
        _authority.Disconnected(_connection);
        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);

        // The ID alone proves nothing, since any program can send another's.
        PipeCaller.CurrentBridge = new PipePeer(7002, null, null);
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => AskAsync("deploy", connection: "conn-three", bridge: "one"))).Method);
        PipeCaller.CurrentBridge = new PipePeer(7001, null, null);
        Assert.Equal(AuditDecision.Granted, (await AskAsync("deploy", connection: "conn-two", bridge: "one")).Decision);

        await UnansweredAsync(() => AskAsync("deploy again", connection: "conn-two", bridge: "one"));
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
            LateAsk.Current = new LateAsk(_connection, finishes: false, asked, string.Empty) { Call = Deadline.Starting(_clock, ApprovalLimits.Default.Window) };
            var question = CardAnswers.Question(_github);
            var key = question.Ask.Keys[0] with { Item = uuid };
            question = question with { Ask = question.Ask with { Keys = [key, key with { Name = "username", Field = "username" }] } };
            return (await _gate.AskAsync(uuid, question, Token)).Answer;
        }
    }

    [Fact]
    public async Task A_late_no_is_told_to_the_same_request_without_a_second_card()
    {
        await UnansweredAsync(() => AskAsync("deploy"));
        await AnsweredLaterAsync(ApprovalAnswer.Denied);
        var cards = _person.Shown;

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), await DecidedAsync(AskAsync("deploy")));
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

        Assert.Equal((allowed ? AuditDecision.Granted : AuditDecision.Denied, allowed ? AuditMethod.Prompt : NothingGiven.Method, allowed ? "first-password" : null), (collected.Decision, collected.Method, collected.Value));
        Assert.Equal(1, _person.Shown);

        if (allowed)
        {
            Assert.Equal(AuditMethod.Repeated, (await AskAsync("deploy", waits: false)).Method);
            Assert.Equal(1, _person.Shown);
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
        _rules.Rules = TestRules.Open.Letting(FieldType.Secret);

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

    /// <summary>A lock takes the card of every kind of request down, and the agent and the log are told it was the lock and not the agent.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("value")]
    [InlineData("save")]
    [InlineData("change")]
    [InlineData("run")]
    public async Task A_lock_while_a_card_is_up_is_what_the_agent_and_the_log_are_told(string request)
    {
        _rules.Rules = TestRules.Open;
        var asked = AnsweredAsync(request);
        await _person.NextAsync();

        _lifetime.End();

        var (method, reason) = await asked;
        Assert.Equal(AuditMethod.VaultLocked, method);
        Assert.DoesNotContain(ApprovalAnswers.StoppedWaiting, reason, StringComparison.Ordinal);
        Assert.Equal("vault-locked", Assert.Single(_log.Lines()).GetProperty("method").GetString());
        Assert.DoesNotContain(ApprovalAnswers.StoppedWaiting, _log.Text(), StringComparison.Ordinal);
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
                _clock.Advance(ApprovalLimits.Default.KeptFor);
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

    /// <summary>Its card's time never ends what the person has begun, and the time the request was given does, since a program may act on it then.</summary>
    [Fact]
    public async Task A_card_the_person_has_begun_to_answer_ends_with_its_request()
    {
        _person.IsBegun = true;
        var asked = SaveAsync();
        var card = await _person.NextAsync();
        _clock.Advance(ApprovalLimits.Default.Window);
        Assert.Equal(AuditMethod.TimedOut, (await asked).Method);

        _clock.Advance(ApprovalLimits.Default.KeptFor - ApprovalLimits.Default.Window - TimeSpan.FromSeconds(1));
        Assert.False(card.Task.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(1));

        await Eventually.HoldsAsync(() => card.Task.IsCanceled && _gate.InLine == 0, _patience, "the card stayed up past its request's time");
        Assert.Equal("first-password", _vault.Find(_github)!.Password);
    }

    [Theory]
    [InlineData("deny")]
    [InlineData("save")]
    [InlineData("hour")]
    [InlineData("lock")]
    [InlineData("disconnect")]
    [InlineData("quit")]
    public async Task A_value_waiting_to_be_saved_is_saved_only_by_a_yes_and_waits_no_longer_than_its_question(string end)
    {
        await UnansweredAsync(() => SaveAsync(_supplied));
        Assert.Single(_gate.Open);

        switch (end)
        {
            case "deny":
                await AnsweredLaterAsync(ApprovalAnswer.Denied);
                break;
            case "save":
                await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
                break;
            case "hour":
                _clock.Advance(ApprovalLimits.Default.KeptFor);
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

        await Eventually.HoldsAsync(() => _gate.Open.Count == 0, _patience, "the question was still open");

        if (end == "save")
        {
            await Eventually.HoldsAsync(() => _vault.Find(_github)!.Password == _supplied, TimeSpan.FromSeconds(10), "the value was not saved");
        }
        else
        {
            Assert.Equal("first-password", _vault.Find(_github)!.Password);
        }
    }

    [Fact]
    public async Task Nothing_stays_open_where_the_owner_cannot_show_it()
    {
        _gate.KeepsUnanswered = false;

        await UnansweredAsync(() => AskAsync("deploy"));
        Assert.Equal(AuditMethod.TimedOut, (await UnansweredAsync(() => SaveAsync())).Method);

        Assert.Empty(_gate.Open);
    }

    /// <summary>A tool ends a call on its own after about a minute, so a request behind another card is answered within one window and stays for the person.</summary>
    [Fact]
    public async Task A_request_behind_another_card_is_answered_in_time_and_its_card_waits_on_for_the_person()
    {
        var up = OtherAsync("one");
        var first = await _person.NextAsync();
        var behind = AskAsync("deploy");
        await Eventually.HoldsAsync(() => _gate.InLine == 2, _patience, "the second never joined");

        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds - 5));
        first.TrySetResult(ApprovalAnswer.Denied);
        await up;
        var second = await _person.NextAsync();
        _clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal((AuditDecision.Denied, AuditMethod.TimedOut), await DecidedAsync(behind));
        second.TrySetResult(ApprovalAnswer.ApprovedOnce);
        var collected = await EventuallyAsync(() => AskAsync("deploy", waits: false), reply => reply.Decision == AuditDecision.Granted);
        Assert.Equal("first-password", collected.Value);
        Assert.Equal(2, _person.Shown);
    }

    /// <summary>The time a call waited for the unlock is part of what its tool gives it, so what is left of a window is all its card gets of it.</summary>
    [Fact]
    public async Task A_request_that_waited_for_the_unlock_is_answered_in_what_is_left_of_the_call()
    {
        await AttachedAsync(_connection, waited: TimeSpan.FromSeconds(30));
        var asked = AskAsync("deploy", attaches: false);
        var card = await _person.NextAsync();
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds - 30));

        Assert.Equal((AuditDecision.Denied, AuditMethod.TimedOut), await DecidedAsync(asked));
        Assert.Equal(1, _gate.InLine);
        card.TrySetResult(ApprovalAnswer.ApprovedOnce);
        var collected = await EventuallyAsync(() => AskAsync("deploy", waits: false), reply => reply.Decision == AuditDecision.Granted);
        Assert.Equal("first-password", collected.Value);
    }

    [Fact]
    public async Task A_request_whose_turn_never_came_in_time_is_on_the_persons_list_once_its_card_went_unanswered()
    {
        var up = OtherAsync("one");
        await _person.NextAsync();
        var behind = AskAsync("deploy");
        await Eventually.HoldsAsync(() => _gate.InLine == 2, _patience, "the second never joined");

        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
        await up;
        Assert.Equal((AuditDecision.Denied, AuditMethod.TimedOut), await DecidedAsync(behind));

        await _person.NextAsync();
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
        await Eventually.HoldsAsync(() => _gate.Open.Count == 1, _patience, "the request never reached the list");
    }

    [Fact]
    public async Task A_request_behind_another_card_is_answered_at_once_when_the_person_answers_in_time()
    {
        var up = OtherAsync("one");
        var first = await _person.NextAsync();
        var behind = AskAsync("deploy");
        await Eventually.HoldsAsync(() => _gate.InLine == 2, _patience, "the second never joined");

        first.TrySetResult(ApprovalAnswer.Denied);
        await up;
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.ApprovedOnce);

        Assert.Equal("first-password", (await behind).Value);
        Assert.Empty(_gate.Open);
    }

    /// <summary>A lock cancels every call under way and ends the app if that throws, so a call that ends at that instant must not make it throw.</summary>
    [Fact]
    public async Task A_save_that_ends_as_it_is_cancelled_never_fails_who_cancels()
    {
        using var call = new CancellationTokenSource();
        Thread? canceller = null;
        TaskCompletionSource<ApprovalAnswer>? card = null;

        // Run on the cancelling thread after it took the call's callback and before it runs it, which is when the save ends.
        var inTheCall = new AsyncLocal<bool>(changed =>
        {
            if (changed.CurrentValue && Thread.CurrentThread == canceller)
            {
                card!.TrySetResult(ApprovalAnswer.Denied);
                Thread.Sleep(300);
            }
        })
        { Value = true };

        var asked = SaveAsync(token: call.Token);
        card = await _person.NextAsync();
        Exception? thrown = null;

        using (ExecutionContext.SuppressFlow())
        {
            canceller = new Thread(() => thrown = Record.Exception(call.Cancel));
            canceller.Start();
        }

        Assert.True(canceller.Join(_patience));
        Assert.Null(thrown);
        Assert.Equal(AuditDecision.Denied, (await asked).Decision);
        Assert.True(inTheCall.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_agent_that_stops_waiting_closes_its_card_and_keeps_nothing(bool isBehindAnother)
    {
        using var gaveUp = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var up = isBehindAnother ? OtherAsync("one") : Task.FromResult(new CardAnswer(ApprovalAnswer.Denied));
        var first = isBehindAnother ? await _person.NextAsync() : null;
        await AttachedAsync(_connection);
        var asked = AskAsync("deploy", attaches: false, token: gaveUp.Token);

        if (isBehindAnother)
        {
            await Eventually.HoldsAsync(() => _gate.InLine == 2, _patience, "the second never joined");
            first!.TrySetResult(ApprovalAnswer.Denied);
            await up;
        }

        var card = await _person.NextAsync();
        await gaveUp.CancelAsync();
        var reply = await asked;

        Assert.Equal((AuditMethod.Cancelled, ApprovalAnswers.StoppedWaiting), (reply.Method, reply.Reason));
        await Eventually.HoldsAsync(() => card.Task.IsCanceled && _gate.InLine == 0, _patience, "the card stayed up");
        Assert.Empty(_gate.Open);
    }

    [Fact]
    public async Task A_save_behind_another_card_is_answered_in_time_and_made_once_the_person_answers()
    {
        var up = OtherAsync("one");
        var first = await _person.NextAsync();
        var behind = SaveAsync();
        await Eventually.HoldsAsync(() => _gate.InLine == 2, _patience, "the second never joined");

        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds - 5));
        first.TrySetResult(ApprovalAnswer.Denied);
        await up;
        var second = await _person.NextAsync();
        _clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(AuditMethod.TimedOut, (await behind).Method);
        second.TrySetResult(ApprovalAnswer.ApprovedOnce);
        await Eventually.HoldsAsync(() => _vault.Find(_github)!.Password == _typed, _patience, "the value was never saved");
    }

    [Fact]
    public async Task A_repeated_save_raises_no_second_card_and_adds_to_its_attempts()
    {
        await UnansweredAsync(() => SaveAsync());
        _clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuditMethod.TimedOut, (await SaveAsync(waits: false)).Method);

        var open = Assert.Single(_gate.Open);
        Assert.Equal((2, _clock.GetUtcNow()), (open.Attempts, open.LastAttempted));
        Assert.Equal((1, 0), (_person.Shown, _gate.InLine));
    }

    /// <summary>A no to one value rests every other value for the same place, and a request that waits already is neither ended by it nor shown again.</summary>
    [Fact]
    public async Task A_save_of_another_value_rests_after_a_no_and_one_that_waits_goes_on_waiting()
    {
        await UnansweredAsync(() => SaveAsync());
        var refused = SaveAsync(_supplied);
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.Denied);
        Assert.Equal(NothingGiven.Method, (await refused).Method);
        Assert.Equal(AuditMethod.Cooldown, (await SaveAsync("another")).Method);

        Assert.Equal(AuditMethod.TimedOut, (await SaveAsync(waits: false)).Method);
        Assert.Equal((2, 1), (_person.Shown, _gate.Open.Count));
    }

    [Theory]
    [InlineData(ApprovalAnswer.Denied, "second-password")]
    [InlineData(ApprovalAnswer.ApprovedOnce, _supplied)]
    public async Task A_late_save_keeps_a_value_the_person_put_there_since(ApprovalAnswer onceSeen, string kept)
    {
        await UnansweredAsync(() => SaveAsync(_supplied));
        Assert.True(_vault.UpdateEntry(_github, new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "second-password" }));
        _vault.Save();

        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        var asked = SaveAsync(_supplied);
        (await _person.NextAsync()).TrySetResult(onceSeen);
        await asked;

        Assert.Equal(kept, _vault.Find(_github)!.Password);
    }

    [Fact]
    public async Task A_typed_value_replaces_only_the_one_its_card_was_about()
    {
        var asked = SaveAsync();
        var card = await _person.NextAsync();
        Assert.True(_vault.UpdateEntry(_github, new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "second-password" }));
        _vault.Save();
        card.TrySetResult(ApprovalAnswer.ApprovedOnce);

        var fresh = await _person.NextAsync();
        Assert.Equal("second-password", _vault.Find(_github)!.Password);
        fresh.TrySetResult(ApprovalAnswer.ApprovedOnce);

        Assert.Equal(AuditDecision.Granted, (await asked).Decision);
        Assert.Equal(_typed, _vault.Find(_github)!.Password);
        Assert.True(Assert.Single(_ends).Saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_save_to_another_item_of_the_stage_keeps_what_it_holds_by_then(bool filled)
    {
        await UnansweredAsync(() => ProjectSaveAsync());

        if (filled)
        {
            Assert.True(_vault.SetFields(_keys, [new FieldWrite("STRIPE_KEY", "persons-own", Protect: true)]));
            _vault.Save();
        }

        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        var asked = ProjectSaveAsync();

        if (filled)
        {
            (await _person.NextAsync()).TrySetResult(ApprovalAnswer.Denied);
        }

        await asked;

        Assert.Equal(filled ? "persons-own" : _supplied, EnvResolution.List(_vault, "acme", "dev").Variables.Single(variable => variable.Key == "STRIPE_KEY").Value);
    }

    [Theory]
    [InlineData("value")]
    [InlineData("save")]
    [InlineData("run")]
    public async Task A_request_whose_card_is_up_has_no_second_one_when_its_agent_stops_waiting(string request)
    {
        _rules.Rules = TestRules.Open;
        var asked = AnsweredAsync(waits: true);
        var card = await _person.NextAsync();

        Assert.Equal((AuditMethod.TimedOut, SessionAuthority.NotAnsweredYet), await AnsweredAsync(waits: false));

        card.TrySetResult(ApprovalAnswer.ApprovedOnce);
        Assert.Equal(AuditMethod.Prompt, (await asked).Method);
        Assert.Equal(1, _person.Shown);

        async Task<(AuditMethod Method, string Reason)> AnsweredAsync(bool waits)
        {
            switch (request)
            {
                case "value":
                    var value = await AskAsync("deploy", waits: waits);
                    return (value.Method, value.Reason);
                case "save":
                    var saved = await SaveAsync(waits: waits);
                    return (saved.Method, saved.Reason);
                default:
                    var run = await RunAsync(waits);
                    return (run.Method, run.Reason);
            }
        }
    }

    [Fact]
    public async Task The_log_records_the_reason_the_person_saw()
    {
        await AskAsync("deploy the site", waits: false);
        var card = await _person.NextAsync();
        await AskAsync("something else", waits: false);
        card.TrySetResult(ApprovalAnswer.ApprovedOnce);
        await EventuallyAsync(() => AskAsync("deploy the site", waits: false), reply => reply.Method != AuditMethod.TimedOut);

        Assert.Contains("deploy the site", _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain("something else", _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_owner_is_told_once_that_a_save_answered_late_is_saved_and_never_the_value()
    {
        await UnansweredAsync(() => SaveAsync());
        Assert.Empty(_ends);

        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        await Eventually.HoldsAsync(() => !_ends.IsEmpty, TimeSpan.FromSeconds(10), "the owner was not told");

        var end = Assert.Single(_ends);
        Assert.True(end.Saved);
        Assert.Equal(("password", "github", false), (end.Field, end.Where, end.Locked));
        Assert.DoesNotContain(_typed, end.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A value an agent supplies goes over the one the item held, and the owner's notice knows whether history still has that one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_owner_is_told_when_a_save_left_no_earlier_version(bool isTooLarge)
    {
        if (isTooLarge)
        {
            TooLargeForHistory.Make(_vault, _github);
            _vault.Save();
        }

        var asked = SaveAsync(_supplied);
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.ApprovedOnce);
        await asked;

        Assert.Equal((true, isTooLarge), (Assert.Single(_ends).Saved, Assert.Single(_ends).HistoryDropped));
        Assert.Equal(!isTooLarge, _vault.ReadHistory(_github)!.Any(version => version.Fields.Password == "first-password"));
    }

    /// <summary>The save merged another program's change, whose version took the only place history has.</summary>
    [Fact]
    public async Task The_owner_is_told_when_a_merged_save_lost_the_version_it_replaced()
    {
        ForeignEdit.InFile(VaultPath, _master, database => database.HistoryMaxItems = 1);
        Swap(_vault.Reload());
        _duringWrite = () => ForeignEdit.Apply(VaultPath, _master, _github.Title, DateTime.UtcNow.AddMinutes(1), entry => entry.Strings.Set("Notes", new KeePassLib.Security.ProtectedString(false, "theirs")));

        var asked = SaveAsync(_supplied);
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.ApprovedOnce);
        await asked;

        Assert.Equal((true, true), (Assert.Single(_ends).Saved, Assert.Single(_ends).HistoryDropped));
        Assert.DoesNotContain(_vault.ReadHistory(_github)!, version => version.Fields is { Password: "first-password", Notes: "" });
    }

    /// <summary>A new item had no version before the save, even where the vault keeps no history and the item is made in two steps.</summary>
    [Fact]
    public async Task A_save_that_makes_its_item_replaces_nothing()
    {
        ForeignEdit.InFile(VaultPath, _master, database => database.HistoryMaxItems = 0);
        Swap(_vault.Reload());

        var asked = SaveAsync(_supplied, item: "work/new", field: "API_KEY");
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.ApprovedOnce);
        await asked;

        Assert.Equal((true, false), (Assert.Single(_ends).Saved, Assert.Single(_ends).HistoryDropped));
    }

    /// <summary>With another item of its title in the vault, the card and the owner's notice know the folder of the one saved to.</summary>
    [Theory]
    [InlineData("personal", "github", "work")]
    [InlineData("personal", "gitlab", null)]
    public async Task An_item_whose_title_another_has_is_told_by_its_folder(string folder, string title, string? told)
    {
        _vault.AddEntry(new VaultEntry { GroupPath = folder, Title = title, Password = "other" });
        _vault.Save();

        var asked = SaveAsync();
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.ApprovedOnce);
        await asked;

        Assert.Equal(told is not null, _person.Last!.Keys[0].HasNamesake);
        Assert.Equal(told, Assert.Single(_ends).Folder);
    }

    /// <summary>An item kept in another project's folder is said to be in its own, on the card, in the owner's notice and on Agents.</summary>
    [Theory]
    [InlineData("env:acme", "env:acme:prod", "acme")]
    [InlineData("env:acme", "env:shop", "acme and shop")]
    [InlineData(null, null, "env/billing")]
    public async Task An_item_in_another_projects_folder_is_told_by_its_own_project(string? tag, string? other, string told)
    {
        EntryName kept = new("env/billing", "github");
        _vault.AddEntry(new VaultEntry { GroupPath = kept.GroupPath, Title = kept.Title, Password = "other" });
        Assert.All(new[] { tag, other }.OfType<string>(), each => Assert.True(_vault.AddTag(kept, each)));
        _vault.Save();

        var asked = SaveAsync(item: "env/billing/github");
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.ApprovedOnce);
        await asked;

        var reading = AskAsync("read it", item: "env/billing/github");
        (await _person.NextAsync()).TrySetResult(ApprovalAnswer.Denied);
        await reading;

        Assert.Equal($"github from {told}", Word.Join(AskWords.Of(_person.Last!).Lines[0]));
        Assert.Equal(told, Assert.Single(_ends).Folder);
        Assert.Equal(told, LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, VaultPath), AccessSentences.Defaults).FolderToTellApart(_vault.EntryUuid(kept)!));
    }

    [Fact]
    public async Task The_owner_is_told_why_a_save_they_allowed_was_not_made()
    {
        _fails = new AgentSave(AgentSaveOutcome.Failed, "the disk is full");
        await UnansweredAsync(() => SaveAsync());

        await AnsweredLaterAsync(ApprovalAnswer.ApprovedOnce);
        await Eventually.HoldsAsync(() => !_ends.IsEmpty, TimeSpan.FromSeconds(10), "the owner was not told");

        Assert.Equal("the disk is full", Assert.Single(_ends).Problem);

        // The owner is told before the save's line is written, and the agent only after it.
        await EventuallyAsync(() => SaveAsync(waits: false), reply => reply.Method != AuditMethod.TimedOut);
    }

    [Fact]
    public async Task The_owner_is_told_nothing_of_a_save_the_person_refused()
    {
        await UnansweredAsync(() => SaveAsync());
        await AnsweredLaterAsync(ApprovalAnswer.Denied);

        var told = await EventuallyAsync(() => SaveAsync(waits: false), reply => reply.Method != AuditMethod.TimedOut);
        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), (told.Decision, told.Method));
        Assert.Empty(_ends);
    }

    private Task<CardAnswer> OtherAsync(string label) =>
        _gate.AskAsync(label, CardAnswers.Question(_github, agent: label) with { IsRecognized = true }, Token).AsTask();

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

    // The agent is told as the card's time ends, which can be a moment before the question is on the person's list.
    private async Task<T> UnansweredAsync<T>(Func<Task<T>> ask)
    {
        var before = _gate.Open;
        var asking = ask();
        await _person.NextAsync();
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
        var reply = await asking;

        if (_gate.KeepsUnanswered)
        {
            await Eventually.HoldsAsync(() => _gate.Open.Any(question => !before.Contains(question)), _patience, "the question never reached the list");
        }

        return reply;
    }

    private async Task AnsweredLaterAsync(ApprovalAnswer answer)
    {
        _clock.Advance(TimeSpan.FromMinutes(20));
        var opened = _gate.ReopenAsync(Assert.Single(_gate.Open), Token).AsTask();
        (await _person.NextAsync()).TrySetResult(answer);
        Assert.True(await opened);
    }

    private async Task AttachedAsync(string connection, string? bridge = null, TimeSpan waited = default, string? label = "claude-code")
    {
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Bridge = bridge, Waited = waited, Client = new AttachClient("Claude Code", "2.1.0", label) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);
        _session = attached.Session!;
    }

    private async Task<CredentialReply> AskAsync(string reason, string field = "password", string connection = _connection, string? bridge = null, bool waits = true, bool attaches = true, CancellationToken? token = null, string name = "Claude Code", string? label = "claude-code", string item = "work/github")
    {
        if (attaches)
        {
            await AttachedAsync(connection, bridge, label: label);
        }

        return await _authority.RequestAsync(
            new CredentialRequest { Entry = item, Field = field, Reason = reason, Waits = waits, Exposure = ["**"], ClientName = name, ClientLabel = label, Vault = VaultPath, Session = _session },
            connection,
            token ?? Token);
    }

    private AgentSave Written(Func<Vault, bool> apply, Func<Func<Vault, bool>, AgentSave> write)
    {
        Interlocked.Increment(ref _writing);

        try
        {
            return write(open =>
            {
                var isChanged = apply(open);
                _beforeSaved?.Invoke();
                return isChanged;
            });
        }
        finally
        {
            Interlocked.Decrement(ref _writing);
        }
    }

    private AgentSave Merging(Func<Vault, bool> apply)
    {
        _duringWrite?.Invoke();
        return OwnersWrite.Merging(_vault, apply, Swap);
    }

    private void Swap(Vault other)
    {
        var replaced = _vault;
        _vault = other;
        replaced.Dispose();
    }

    private async Task<SaveReply> SaveAsync(string? value = null, bool waits = true, string item = "work/github", string field = "password", CancellationToken? token = null)
    {
        await AttachedAsync(_connection);

        return await _authority.SaveAsync(
            new SaveRequest { Item = item, Field = field, Value = value, Waits = waits, Reason = "rotate", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = _session },
            _connection,
            token ?? Token);
    }

    private async Task<(AuditMethod Method, string Reason)> AnsweredAsync(string request)
    {
        await AttachedAsync(_connection);

        switch (request)
        {
            case "read":
                var read = await AskAsync("deploy");
                return (read.Method, read.Reason);
            case "value":
                var value = await _authority.RequestValueAsync(
                    new ValueRequest { Project = "acme", Stage = "dev", Variable = "WEBHOOK_SECRET", Reason = "verify", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = _session },
                    _connection,
                    Token);
                return (value.Method, value.Reason);
            case "save":
                var saved = await SaveAsync(_supplied);
                return (saved.Method, saved.Reason);
            case "change":
                var changed = await _authority.ChangeItemAsync(
                    new ItemChangeRequest { Entry = "work/github", Change = ItemChangeRules.MoveToRecycleBin, Reason = "unused", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = _session },
                    _connection,
                    Token);
                return (changed.Method, changed.Reason);
            default:
                var run = await RunAsync(waits: true);
                return (run.Method, run.Reason);
        }
    }

    private async Task<SaveReply> ProjectSaveAsync()
    {
        await AttachedAsync(_connection);

        return await _authority.SaveAsync(
            new SaveRequest { Project = "acme", Environment = "dev", Key = "STRIPE_KEY", Value = _supplied, Reason = "keep", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = _session },
            _connection,
            Token);
    }

    private async Task<RunReply> RunAsync(bool waits)
    {
        await AttachedAsync(_connection);
        var program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm";

        return await _authority.ReleaseRunAsync(
            new RunRequest { Program = program, Command = ["npm", "test"], Directory = _directory, Project = "acme", Keys = ["DATABASE_URL"], Reason = "test", Waits = waits, Exposure = ["**"], ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = _session },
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

        internal AgentAsk? Last { get; private set; }

        internal bool IsBegun { get; set; }

        internal async Task<TaskCompletionSource<ApprovalAnswer>> NextAsync()
        {
            Assert.True(await _raised.WaitAsync(_patience, Token), "no card was shown");
            Assert.True(_cards.TryDequeue(out var card));
            return card;
        }

        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            Last = question.Ask;
            CardOutlook.Current!.IsBegun = IsBegun;
            var card = new TaskCompletionSource<ApprovalAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var withdrawn = cancellationToken.Register(() => card.TrySetCanceled(cancellationToken));
            Interlocked.Increment(ref _shown);
            _cards.Enqueue(card);
            _raised.Release();
            return CardAnswers.To(await card.Task, typed: _typed);
        }
    }
}
