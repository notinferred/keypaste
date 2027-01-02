using System.Collections.Concurrent;
using System.Threading.Channels;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An owner of a real vault, its authority and its log, with only the person and the clock faked. Two projects each hold keys, and one login
/// is outside projects, so a test can turn off or refuse part of it and ask for what is there and what isn't.
/// </summary>
internal sealed class DecidingOwner : IDisposable
{
    internal const string Claude = "claude-code";
    internal const string Secret = "SENTINEL-DECIDED-VALUE-7d1f";
    internal const string Supplied = "SENTINEL-DECIDED-SUPPLIED-2b9c";
    private const string _master = "a made-up master password";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-deciding-").FullName;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;
    private string? _session;

    internal DecidingOwner()
    {
        Vault = ClaimedVault.Create(VaultPath, _master);

        foreach (var (project, key) in new[] { ("shop", "STRIPE_KEY"), ("shop", "MAIL_KEY"), ("shop", "HIDDEN_KEY"), ("billing", "LEDGER_KEY") })
        {
            Assert.Null(new EnvStore(Vault).Set(project, "dev", key, Secret).Refusal);
        }

        ProjectRecords.EnsurePlace(Vault, "shop", "dev");
        ProjectRecords.EnsurePlace(Vault, "billing", "dev");
        Vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "Northwind", Username = "ada", Password = Secret });
        Vault.SetKind(new EntryName("Work", "Northwind"), ItemKind.Login);
        Vault.Save();
        Log = new OwnerLog(_directory);
        Gate = new ApprovalGate(Person, Clock, ApprovalLimits.Default) { KeepsUnanswered = true };
        Handler = new ApproverHandler(new VaultCredentialSource(() => Unlocked(_lifetime), Clock), new VaultEntryNameLister(() => Unlocked(_lifetime)), Gate, Rules)
        {
            ExpiryReminderDays = () =>
            {
                var asked = AsItIsAsked;
                AsItIsAsked = null;
                asked?.Invoke();
                return 0;
            },
        };

        _authority = new SessionAuthority(
            Identity,
            () => _lifetime.IsLive ? _lifetime : null,
            Handler,
            () => Log.Log,
            new SessionEnvironments(Gate, Unlocked, Clock, null),
            clock: Clock,
            saver: new SessionSaver(Gate, Unlocked, (_, apply) => Written(apply), Clock, narrate: null),
            changer: new SessionItemChanger(Gate, Unlocked, (_, apply) => Written(apply), Clock, narrate: null),
            values: new SessionValues(Gate, (_, apply) => Written(apply), narrate: null));
    }

    internal static CancellationToken Token => TestContext.Current.CancellationToken;

    internal ManualClock Clock { get; } = new();

    internal WaitingPerson Person { get; } = new();

    internal FakeAgentRules Rules { get; } = new() { Rules = TestRules.Open };

    internal ApproverHandler Handler { get; }

    internal ApprovalGate Gate { get; }

    /// <summary>Run once, between a request's judgement and its card.</summary>
    internal Action? AsItIsAsked { get; set; }

    internal Vault Vault { get; }

    internal OwnerLog Log { get; }

    /// <summary>How many times the vault was written.</summary>
    internal int Writes { get; private set; }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private VaultIdentity Identity => VaultIdentity.Of(_directory, VaultPath);

    public void Dispose()
    {
        Gate.Dispose();
        _lifetime.Dispose();
        Vault.Dispose();
        Log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    internal void Lock() => _lifetime.End();

    /// <summary>Changes the rules as the pages do, through the owner.</summary>
    internal void Change(Func<AgentRules, AgentRules> change) => Assert.True(Handler.TryChangeRules(change, out var problem), problem);

    /// <summary>Sets one answer for all agents, or one.</summary>
    internal void Say(AccessActions actions, AccessRule answer, AccessPlace? place = null, string? agent = null) => Change(rules => rules.SayingIn(Vault, actions, answer, place ?? AccessPlace.Everywhere, agent));

    /// <summary>Hides a project, or one item, from every agent.</summary>
    internal void Hide(AccessPlace place) => Change(rules => rules.Seeing(new SightSentence(AccessStatement.NewId(), Who.AllAgents, InVault(place), Sight.Unlisted)));

    /// <summary>The place of one item, by its title.</summary>
    internal AccessPlace ItemAt(string title) => new() { Item = Vault.ReadEntries().First(entry => entry.Title.Contains(title, StringComparison.Ordinal)).Uuid };

    internal AccessPlace ProjectAt(string project) => LinkedAccess.Read(Vault, Identity, Rules.Rules.Sentences).PlaceNamed(project, "dev") is var place ? new() { Project = place.Stage.Project } : throw new InvalidOperationException();

    internal async Task<CredentialReply> ReadAsync(string entry, string field = "password", string? label = Claude, bool waits = true)
    {
        var session = await AttachAsync(label);
        return await _authority.RequestAsync(new CredentialRequest { Entry = entry, Field = field, Reason = "deploy", Waits = waits, Exposure = ["**"], ClientName = NameOf(label), ClientLabel = label, Vault = VaultPath, Session = session }, ConnectionOf(label), Token);
    }

    internal async Task<SetReply> SetAsync(string entry, params string[] fields)
    {
        var session = await AttachAsync(Claude);
        return await _authority.RequestSetAsync(new SetRequest { Items = [.. fields.Select(field => new SetItem(entry, field))], Reason = "sign in", Exposure = ["**"], ClientName = NameOf(Claude), ClientLabel = Claude, Vault = VaultPath, Session = session }, ConnectionOf(Claude), Token);
    }

    internal async Task<SaveReply> SaveAsync(string project, string key, string? value = Supplied, string? label = Claude, bool waits = true)
    {
        var session = await AttachAsync(label);
        return await _authority.SaveAsync(new SaveRequest { Project = project, Environment = "dev", Key = key, Value = value, Reason = "rotate", Waits = waits, Exposure = ["**"], ClientName = NameOf(label), ClientLabel = label, Vault = VaultPath, Session = session }, ConnectionOf(label), Token);
    }

    internal async Task<SaveReply> SaveItemAsync(string item, string? value = Supplied, string? label = Claude, bool waits = true)
    {
        var session = await AttachAsync(label);
        return await _authority.SaveAsync(new SaveRequest { Item = item, Field = "password", Value = value, Reason = "rotate", Waits = waits, Exposure = ["**"], ClientName = NameOf(label), ClientLabel = label, Vault = VaultPath, Session = session }, ConnectionOf(label), Token);
    }

    internal async Task<ValueReply> ValueAsync(string project, string variable, string? label = Claude, bool waits = true, CancellationToken? call = null, Func<ValueRequest, ValueRequest>? with = null)
    {
        var session = await AttachAsync(label);
        ValueRequest request = new() { Project = project, Stage = "dev", Variable = variable, Reason = "verify", Waits = waits, Exposure = ["**"], ClientName = NameOf(label), ClientLabel = label, Vault = VaultPath, Session = session };
        return await _authority.RequestValueAsync(with is null ? request : with(request), ConnectionOf(label), call ?? Token);
    }

    internal async Task<ItemChangeReply> ChangeItemAsync(string entry, string change = ItemChangeRules.MoveToRecycleBin, string? label = Claude, bool waits = true)
    {
        var session = await AttachAsync(label);
        return await _authority.ChangeItemAsync(new ItemChangeRequest { Entry = entry, Change = change, Reason = "unused", Waits = waits, Exposure = ["**"], ClientName = NameOf(label), ClientLabel = label, Vault = VaultPath, Session = session }, ConnectionOf(label), Token);
    }

    internal async Task<FindReply> FindAsync(string text, ItemKind? kind = null, string? project = null, string? label = Claude)
    {
        var session = await AttachAsync(label);
        return await _authority.FindAsync(new FindRequest(["**"], text, null, kind, null) { Project = project, ClientLabel = label, Vault = VaultPath, Session = session }, ConnectionOf(label), Token);
    }

    /// <summary>What is set now, read against the vault.</summary>
    internal LinkedAccess Linked() => LinkedAccess.Read(Vault, Identity, Rules.Rules.Sentences);

    internal async Task<RunReply> RunAsync(string project, string[]? keys = null, string? label = Claude, bool waits = true, Func<RunRequest, RunRequest>? with = null)
    {
        var session = await AttachAsync(label);
        RunRequest request = new() { Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm", Command = ["npm", "test"], Directory = _directory, Project = project, Keys = keys, Reason = "test", Waits = waits, Exposure = ["**"], ClientName = NameOf(label), ClientLabel = label, Vault = VaultPath, Session = session };
        return await _authority.ReleaseRunAsync(with is null ? request : with(request), ConnectionOf(label), Token);
    }

    /// <summary>Asks to give the agent what its bridge holds, as the bridge does before it answers.</summary>
    internal async Task<HandOverReply> HandOverAsync(string release, string? label = Claude) =>
        await _authority.HandOverAsync(new HandOverRequest(release) { Vault = VaultPath, Session = _session! }, ConnectionOf(label), Token);

    private AccessPlace InVault(AccessPlace place) => place with { Vault = LinkedAccess.Read(Vault, Identity, Rules.Rules.Sentences).Vault };

    private static string NameOf(string? label) => label ?? "a tool";

    private static string ConnectionOf(string? label) => $"conn-{label}";

    private async Task<string> AttachAsync(string? label)
    {
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient(NameOf(label), "1.0", label) }, ConnectionOf(label), Token);
        Assert.True(attached.Attached, attached.Reason);
        return _session = attached.Session!;
    }

    private Vault? Unlocked(SessionLifetime asked) => ReferenceEquals(asked, _lifetime) && asked.IsLive ? Vault : null;

    private AgentSave Written(Func<Vault, bool> apply)
    {
        var written = OwnersWrite.To(Vault, apply);
        Writes++;
        return written;
    }
}

/// <summary>A person whose cards wait for the test, or are answered at once as <see cref="Says"/> has it.</summary>
internal sealed class WaitingPerson : IApprovalChannel
{
    private readonly Channel<WaitingCard> _cards = Channel.CreateUnbounded<WaitingCard>();
    private readonly ConcurrentQueue<CardOutlook> _outlooks = [];
    private int _shown;

    /// <summary>What each card was shown with, in order.</summary>
    internal IReadOnlyCollection<CardOutlook> Outlooks => _outlooks;

    /// <summary>What every card is answered with at once; null has each wait.</summary>
    internal ApprovalAnswer? Says { get; set; }

    /// <summary>How many cards were shown.</summary>
    internal int Shown => Volatile.Read(ref _shown);

    /// <summary>What the last card asked.</summary>
    internal AgentAsk Last => LastQuestion!.Ask;

    internal AgentQuestion? LastQuestion { get; private set; }

    internal Task<WaitingCard> NextAsync() => _cards.Reader.ReadAsync(DecidingOwner.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), DecidingOwner.Token);

    public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
    {
        WaitingCard card = new(question);
        LastQuestion = question;
        _outlooks.Enqueue(CardOutlook.Current!);
        Interlocked.Increment(ref _shown);

        if (Says is { } said)
        {
            card.Answer(said);
        }

        _cards.Writer.TryWrite(card);

        try
        {
            return await card.Answered.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            card.Closed.TrySetResult();
        }
    }
}

/// <summary>A card in front of the person.</summary>
internal sealed class WaitingCard(AgentQuestion question)
{
    internal const string Typed = "SENTINEL-DECIDED-TYPED-51ce";

    internal AgentQuestion Question => question;

    internal TaskCompletionSource<CardAnswer> Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when the card is gone, answered or taken away.</summary>
    internal TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void Answer(ApprovalAnswer answer) => Answered.TrySetResult(CardAnswers.To(answer, question.Ask.IsPick ? question.Ask.Keys[0] : null, Typed));
}
