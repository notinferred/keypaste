using Keypaste.Access;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Clients;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Messages.Requests;

namespace Keypaste.Desktop.Session;

/// <summary>What the screens for agents read and change in one open vault: its rules as they decide, the agents connected in it, and what those did.</summary>
/// <remarks>
/// It is read again every <see cref="Interval"/> and after each change, and <see cref="Changed"/> is raised only when something shown did.
/// An agent is listed once the person connected it in this vault, for one they didn't has nothing here to set.
/// </remarks>
internal sealed class VaultAgents : IAgentAccess, IDisposable
{
    /// <summary>How often it is read again.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private readonly AppAuthority _authority;
    private readonly string _auditPath;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly ITimer _timer;
    private readonly List<AuditEntry> _lines = [];
    private (string? Key, string? Id) _vault;
    private AuditPosition _position = AuditPosition.Start;
    private IReadOnlyList<McpToolFinding> _tools = [];
    private VaultContents _contents = VaultContents.None;
    private LinkedAccess? _current;
    private IReadOnlyList<object> _shown = [];
    private bool _disposed;

    /// <param name="authority">What answers agents in the vault, which is open.</param>
    /// <param name="auditPath">The audit log.</param>
    /// <param name="clock">Tells the time.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    internal VaultAgents(AppAuthority authority, string auditPath, TimeProvider clock, Action<Action> post)
    {
        (_authority, _auditPath, _clock, _post) = (authority, auditPath, clock, post);
        _authority.RulesChanged += OnRulesChanged;
        Read();
        _timer = clock.CreateTimer(_ => post(Refresh), null, Interval, Interval);
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public LinkedAccess Current => _current ?? throw new InvalidOperationException("the vault locked before its agents were read");

    /// <summary>Whether there is a vault to show, open and answered for.</summary>
    internal bool IsReadable => _current is not null;

    /// <inheritdoc/>
    public IReadOnlyList<AskedPlace> Places => _contents.Places;

    /// <inheritdoc/>
    public IReadOnlyList<ConnectedAgent> Agents { get; private set; } = [];

    /// <inheritdoc/>
    public string RulesProblem { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public AgentsRefusal? Refusal { get; private set; }

    /// <inheritdoc/>
    public MovedVault? Moved { get; private set; }

    /// <inheritdoc/>
    public IReadOnlyList<string> NotConnectedHere { get; private set; } = [];

    /// <inheritdoc/>
    public bool HasUnnamed => _lines.Exists(line => line.Actor == AuditActor.Agent && !AgentNames.IsNamed(line.Label));

    /// <inheritdoc/>
    public VaultHoldings Holds => new(
        Path.GetFileNameWithoutExtension(_authority.Session.VaultPath) ?? string.Empty,
        [.. _contents.Places.DistinctBy(place => place.ProjectId, StringComparer.Ordinal).Select(place => new HeldPlace(place.ProjectId, place.Project))],
        [.. _contents.Folders.Select(folder => new HeldPlace(folder.Id, folder.Name) { Around = folder.Within })],
        [
            .. _contents.Items.Select(item => new HeldItem(item.Id, item.Name.Title, EntryKinds.Icon(EntryKinds.Of(item.Kind)))
            {
                IsName = item.Projects.Count > 0 && EnvConvention.IsValidKey(item.Name.Title, out _),
                Folders = item.Folders,
                Projects = item.Projects,
            }),
        ]);

    /// <inheritdoc/>
    public VaultContents Contents => _contents;

    /// <inheritdoc/>
    public int KeysNotSecret => _contents.KeysNotSecret;

    /// <inheritdoc/>
    public string? WhyNotKept => _authority.Session.Unlocked?.WriteBlock is { } block ? Sentence(RulesChangeReply.NotChanged(VaultWriteBlocks.Why(block))) : null;

    /// <summary>The tools found on this computer and what their own settings start for keypaste.</summary>
    internal IReadOnlyList<McpToolFinding> Tools
    {
        get => _tools;
        set
        {
            _tools = value;
            Refresh();
        }
    }

    /// <inheritdoc/>
    public LinkedAccess Read(AccessSentences sentences) => Linked(sentences) ?? ((IAccessReader)Current).Read(sentences);

    /// <inheritdoc/>
    public IReadOnlyList<AgentDeed> Today(string? agent)
    {
        var now = _clock.GetLocalNow();
        var stopped = StoppedReads.In(_lines);
        return
        [
            .. _lines
                .Where(line => !stopped.Contains(line.Request) && line.Actor == AuditActor.Agent && line.At is { } at && at.ToOffset(now.Offset).Date == now.Date && (agent is null || string.Equals(line.Label, agent, StringComparison.Ordinal)))
                .SelectMany(line => DeedOf(line) is { } deed && !(deed == Deed.Unanswered && (MayBeWaiting(line) || IsAnsweredLater(line))) ? NamesOf(line).Select(name => (Deed: deed, Name: name, At: line.At!.Value)) : [])
                .GroupBy(deed => (deed.Deed, deed.Name))
                .Select(same => new AgentDeed([new Word(WordsOf(same.Key.Deed, same.Count())), new Word(ShownName.Of(same.Key.Name), IsName: true)], same.Max(deed => deed.At)))
                .OrderByDescending(deed => deed.At),
        ];
    }

    /// <inheritdoc/>
    public ValueTask<string?> SaveAsync(Func<LinkedAccess, AccessSentences> change, AgentStanding? shown = null) => new(Save(AgentNames.Any, change, connects: false, shown));

    /// <inheritdoc/>
    public ValueTask<string?> LetAnyProgramAsync(string agent, bool isAny)
    {
        var reply = _authority.LetAnyProgram(agent, isAny);
        Refresh();
        return new(reply.Changed ? null : Sentence(reply.Reason));
    }

    /// <inheritdoc/>
    public bool CanCheckMaker(string agent) => ToolMaker.CheckedHere(agent) is not null;

    /// <inheritdoc/>
    public ValueTask<string?> ConnectAsync(string agent, Func<LinkedAccess, AccessSentences?> change) => new(Save(agent, change, connects: true));

    /// <inheritdoc/>
    public ValueTask<string?> SettleMoveAsync(bool isMoved)
    {
        var reply = _authority.SettleMove(isMoved);
        Refresh();
        return new(reply.Changed ? null : Sentence(reply.Reason));
    }

    /// <inheritdoc/>
    public ValueTask<string?> DisconnectAsync(string agent)
    {
        // This computer's ID for it ends it in every vault, a locked one's at its next unlock; this vault's own rules only follow, so one that can't be written changes nothing about it.
        if (!AgentConnections.In(_authority.Session.Home).TryDisconnect(agent, out var problem))
        {
            return new(problem);
        }

        _ = _authority.ChangeRules(agent, rules => rules.Disconnecting(agent));
        Refresh();
        return new((string?)null);
    }

    /// <summary>Reads everything again and says so where something shown changed.</summary>
    internal void Refresh()
    {
        if (!_disposed && Read())
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _disposed = true;
        _authority.RulesChanged -= OnRulesChanged;
        _timer.Dispose();
    }

    private void OnRulesChanged(object? sender, EventArgs e) => _post(Refresh);

    private string? Save(string agent, Func<LinkedAccess, AccessSentences?> change, bool connects, AgentStanding? shown = null)
    {
        string? refusal = null;
        var reply = _authority.ChangeRules(agent, rules =>
        {
            if (Linked(rules.Sentences) is not { } linked)
            {
                refusal = Strings.VaultIsLocked;
                return rules;
            }

            if (linked.MayBe.Count > 0)
            {
                refusal = Strings.SayWhichVaultFirst;
                return rules;
            }

            if (change(linked) is not { } sentences)
            {
                refusal = Strings.WhatItWouldGetHasChanged;
                return rules;
            }

            // Read as it is saved, since a tool can start again after the page last looked.
            if (shown is not null && _authority.StandingOf(shown.Agent)?.NextRun != shown.NextRun
                && sentences.Access.Any(sentence => sentence.Answer == AccessRule.Allow && !linked.Sentences.Access.Any(kept => kept.Id == sentence.Id)))
            {
                refusal = Strings.NotChangedToolStartedAgain;
                return rules;
            }

            // Written together, so it is never connected without what was chosen for it.
            var changed = rules with { Sentences = sentences };
            return connects ? changed.ConnectingTool(agent, ToolMaker.CheckedHere(agent)?.Token) : changed;
        });

        Refresh();
        return refusal ?? (reply.Changed ? null : Sentence(reply.Reason));
    }

    private static string Sentence(string said) => $"{char.ToUpperInvariant(said[0])}{said[1..]}";

    private LinkedAccess? Linked(AccessSentences sentences) => _authority.Session.Identity is { } identity ? Linked(sentences, identity) : null;

    private LinkedAccess? Linked(AccessSentences sentences, VaultIdentity identity) =>
        _authority.Session.Read<LinkedAccess?>(vault => LinkedAccess.Read(vault, identity, sentences), null);

    // Whether anything a screen shows is another than at the last read.
    private bool Read()
    {
        // Taken once, since a lock can land between any two steps below.
        var unlock = _authority.Session.CurrentUnlock;
        var isRead = _authority.TryRules(out var held, out var ignored);
        var rules = isRead ? held! : AgentRules.Defaults;

        if (unlock is not { Identity: var identity, Lifetime: var lifetime } || Linked(rules.Sentences, identity) is not { } linked)
        {
            return false;
        }

        RulesProblem = !isRead ? $"{Strings.KeypasteCantReadItsAgentSettings} {SealedAgentRules.WayOut}."
            : ignored is { } why ? IgnoredNote(rules, why)
            : string.Empty;

        Refusal = _authority.Status is AuthorityStatus.NotServing stopped ? new AgentsRefusal(IsLog: false, stopped.Reason)
            : _authority.LastAuditFailure is { } failure ? new AgentsRefusal(IsLog: true, failure)
            : null;
        Moved = isRead && ignored == SealedAgentRules.MayBeCopyText ? MovedHere() : null;

        var vaultId = lifetime.RulesWrite.KeptAccessId(identity.Key);
        ReadLines(identity.Key, vaultId);
        _contents = _authority.Session.Read(VaultContents.Read, VaultContents.None);
        _current = linked;
        Agents =
        [
            .. McpClientCards.Build(_authority.Clients, _lines, identity.Key, rules, _tools, _clock.GetUtcNow(), vaultId)
                .Where(card => rules.Agents.Any(known => string.Equals(known.Name, card.Label, StringComparison.Ordinal)))
                .Select(ConnectedAgent.From)
                .OfType<ConnectedAgent>()
                .Select(agent => agent with { Standing = _authority.StandingOf(agent.Name) })
                .OrderBy(agent => agent.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(agent => agent.Name, StringComparer.Ordinal),
        ];

        NotConnectedHere = [.. _tools.Where(finding => ReachesHere(finding) && !rules.Agents.Any(known => string.Equals(known.Name, finding.Tool.Id, StringComparison.Ordinal))).Select(finding => finding.Tool.Id)];

        IReadOnlyList<object> shown =
        [
            .. linked.Sentences.Access, .. linked.Sentences.Seen, .. linked.Sentences.Reading, .. linked.Sentences.Together, .. linked.MayBe,
            RulesProblem, Refusal ?? (object)string.Empty, Moved ?? (object)string.Empty, .. Agents, .. NotConnectedHere, .. _contents.Places, _contents.Items.Count, _contents.Folders.Count, _contents.KeysNotSecret, _vault, _position.Line,
        ];
        (var before, _shown) = (_shown, shown);
        return !before.SequenceEqual(shown);
    }

    private static string IgnoredNote(AgentRules rules, string why)
    {
        var keepsNevers = why is SealedAgentRules.NewerText or SealedAgentRules.MayBeCopyText
            || rules.Sentences.Access.Any(sentence => sentence is { IsDefault: false, Answer: AccessRule.Block })
            || rules.Sentences.Seen.Any(sentence => sentence is { IsDefault: false, Sight: Sight.Never });
        var isConnected = rules.Agents.Count > 0;

        return string.Join(' ', new[]
        {
            !isConnected ? Strings.KeypasteIgnoresAndConnectsNone : keepsNevers ? Strings.KeypasteIgnoresItsAgentSettings : Strings.KeypasteIgnoresAndAsksAboutEverything,
            $"{Sentence(why)}.",
            keepsNevers ? string.Empty : Strings.NeversInItAreGone,
            $"{SealedAgentRules.WayOut}.",
            isConnected ? string.Empty : Strings.ThenConnectYourToolsAgain,
        }.Where(said => said.Length > 0));
    }

    // The rules name the earlier path by its key alone, which only a path keypaste still lists can be matched with.
    private MovedVault MovedHere()
    {
        var (now, home, from) = (_authority.Session.VaultPath!, _authority.Session.Home, _authority.MovedFrom);

        if (Moved is { } known && known.Now == now)
        {
            return known;
        }

        var before = from is null ? null : RecentVaults.Load(KeypasteHome.RecentPath(home)).Select(recent => recent.Path)
            .FirstOrDefault(path => string.Equals(VaultIdentity.Of(home, path).Key, from, StringComparison.Ordinal));
        return new MovedVault(Path.GetFileNameWithoutExtension(now), before, now);
    }

    // Whether what a tool starts asks under the tool's own name and reaches this vault, so connecting it here is all that is missing.
    private bool ReachesHere(McpToolFinding finding) =>
        finding is { Presence.State: McpToolState.Connected, Reading.Launch: { } launch }
        && string.Equals(launch.Label, finding.Tool.Id, StringComparison.Ordinal)
        && McpVaultReach.Of(launch.Arguments, ChosenVault.Read(_authority.Session.Home)).Includes(_authority.Session.VaultPath);

    private void ReadLines(string key, string? id)
    {
        // Confirming a move can bring back lines we passed over at the first read.
        if (_vault != (key, id))
        {
            _vault = (key, id);
            _lines.Clear();
            _position = AuditPosition.Start;
        }

        if (!AuditReader.TryReadFrom(_auditPath, _position, out var added, out var next, out _, out _))
        {
            return;
        }

        // A replaced log is read from its start again.
        if (next.Line < _position.Line || (added.Count > 0 && added[0].Line <= _position.Line))
        {
            _lines.Clear();
        }

        var now = _clock.GetUtcNow();
        _position = next;
        _lines.AddRange(added.Where(line => line.BelongsTo(key, id)));
        _lines.RemoveAll(line => line.At is not { } at || now - at > McpClientCards.SeenWindow);
    }

    private enum Deed
    {
        Command,
        Read,
        Saved,
        Changed,
        Denied,
        Refused,
        Unanswered,
    }

    // What only a rule says, or a no the person gave a moment before. Anything else that gave nothing, such as a failure, nobody refused.
    private static readonly string[] _refusals = ["blocked", "out-of-scope", "exposure", "name-denied", "inject-only", "run-off", "protected", "not-connected", "cooldown"];

    private static readonly string[] _unanswered = ["timed-out", "cancelled", "busy", "no-approver"];

    private static Deed? RefusalOf(AuditEntry line) => line.Method == "prompt" ? Deed.Denied : _refusals.Contains(line.Method) ? Deed.Refused : _unanswered.Contains(line.Method) ? Deed.Unanswered : null;

    // The request waits an hour for the person, unless the vault locks first.
    private bool MayBeWaiting(AuditEntry line) => line.Method == "timed-out"
        && line.Session.Length > 0 && string.Equals(line.Session, _authority.Session.Lifetime?.Id, StringComparison.Ordinal)
        && line.At + OpenQuestion.KeptFor > _clock.GetUtcNow();

    private bool IsAnsweredLater(AuditEntry line) => _lines.Exists(later => later.Line > line.Line && later.At <= line.At + OpenQuestion.KeptFor
        && RefusalOf(later) != Deed.Unanswered && later.Label == line.Label && later.Tool == line.Tool && NamesOf(later).SequenceEqual(NamesOf(line), StringComparer.Ordinal));

    private static Deed? DeedOf(AuditEntry line) => line.Tool switch
    {
        AuditTools.List or AuditTools.Find or AuditTools.Summary or AuditTools.WaitForUnlock => null,
        _ when !line.Granted => RefusalOf(line),
        AuditTools.Run => Deed.Command,
        AuditTools.Save => Deed.Saved,
        AuditTools.ItemChange => Deed.Changed,
        AuditTools.Credential or AuditTools.Set or AuditTools.Value => Deed.Read,
        _ => null,
    };

    private static IEnumerable<string> NamesOf(AuditEntry line) =>
        line.Entries.Count > 0 ? line.Entries.Select(entry => EntryName.Parse(entry).Title).Distinct(StringComparer.Ordinal)
        : line.Field.Length > 0 && line.Field != SaveRequestRules.Password ? [line.Field]
        : line.Entry.Length > 0 ? [EntryName.Parse(line.Entry).Title]
        : [];

    private static string WordsOf(Deed deed, int times) => deed switch
    {
        Deed.Command => UseText.CommandsUsed(times),
        Deed.Saved => Strings.SavedDeed,
        Deed.Changed => Strings.ChangedDeed,
        Deed.Denied => Strings.DeniedDeed,
        Deed.Refused => Strings.RefusedDeed,
        Deed.Unanswered => Strings.NotAnsweredDeed,
        _ => Strings.ReadDeed,
    } + " ";
}
