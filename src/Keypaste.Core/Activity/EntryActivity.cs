using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;

namespace Keypaste.Core.Activity;

/// <summary>How recently an entry left the vault.</summary>
public enum EntryUseState
{
    /// <summary>Not in use and not used within <see cref="EntryActivity.RecentWindow"/>.</summary>
    Idle = 0,

    /// <summary>Released within <see cref="EntryActivity.RecentWindow"/>.</summary>
    Recent = 1,

    /// <summary>A waiting request names it.</summary>
    InUse = 2,
}

/// <summary>An entry's state and when it was last released.</summary>
/// <param name="State">Its state.</param>
/// <param name="LastUsed">When it was last released, or null when never as far as keypaste knows.</param>
/// <remarks><see cref="EntryActivity.Use"/> counts the person's browser fills too; <see cref="EntryAgentAccess.Use"/> counts agents alone.</remarks>
public sealed record EntryUse(EntryUseState State, DateTimeOffset? LastUsed);

/// <summary>One client that received an entry.</summary>
/// <param name="Client">Its label, else its name; a token as <c>&lt;name&gt; · token</c>.</param>
/// <param name="LastAt">When it last received it.</param>
/// <param name="Releases">How many releases keypaste knows of.</param>
/// <param name="How">How it last received it.</param>
public sealed record ClientAccess(string Client, DateTimeOffset LastAt, int Releases, string How);

/// <summary>Everything the Agents card says about one entry: names and times, never a value.</summary>
/// <param name="Use">Its state and its last release to an agent.</param>
/// <param name="Clients">Who received it, newest first.</param>
/// <param name="Waiting">Whether a waiting request names it.</param>
public sealed record EntryAgentAccess(EntryUse Use, IReadOnlyList<ClientAccess> Clients, bool Waiting);

/// <summary>What one attached agent can name without having asked yet.</summary>
/// <param name="Agent">How a screen names it: its label, else its name.</param>
/// <param name="Reach">How much of an entry it can name, given the entry's own tags, where the entry is or, when one is given, at a new place.</param>
public sealed record AgentReach(string Agent, Func<EntryName, IReadOnlyList<string>, NewPlace?, ExposureReach> Reach);

/// <summary>How much of an entry one attached agent sees before and after a move or rename.</summary>
/// <param name="Agent">How a screen names the agent.</param>
/// <param name="Before">What it reaches now: the whole entry, only its project values, or nothing.</param>
/// <param name="After">What it would reach at the new name.</param>
public sealed record AgentSightChange(string Agent, ExposureReach Before, ExposureReach After)
{
    /// <summary>Whether the agent would see more of the entry.</summary>
    public bool Widens => After > Before;
}

/// <summary>Which attached agents a move or rename changes the sight of an entry for, and how.</summary>
/// <param name="Agents">Each agent whose reach of the entry changes, in ordinal order.</param>
public sealed record SightChange(IReadOnlyList<AgentSightChange> Agents)
{
    /// <summary>Whether no agent's sight of it changes.</summary>
    public bool IsNone => Agents.Count == 0;
}

/// <summary>Who last changed an entry outside this app's own pane, as the audit log records it: an agent, by its name, a terminal, or another program whose save was merged.</summary>
/// <param name="At">When.</param>
/// <param name="By">Who: an agent's name, or null for a terminal or another program.</param>
/// <param name="Way">How the change came.</param>
public sealed record EntryChange(DateTimeOffset At, string? By, EntryChangeWay Way);

/// <summary>How an entry was changed outside this app's own pane.</summary>
public enum EntryChangeWay
{
    /// <summary>An agent's request to change it, or to save a value into it, that the person allowed.</summary>
    Agent,

    /// <summary><c>keypaste</c> in a terminal.</summary>
    Terminal,

    /// <summary>Another program's save, merged with this copy's changes.</summary>
    Merge,
}

/// <summary>Who received each entry by name and by UUID, and when the person's browser last filled it, folded from granted audit lines alone.</summary>
/// <remarks>Never changed once <see cref="EntryActivity.Fold"/> returns it, so one fold serves every refresh until new lines are read.</remarks>
public sealed class AuditReleases
{
    internal Dictionary<string, Dictionary<string, ClientAccess>> ByName { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, Dictionary<string, ClientAccess>> ByItem { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, DateTimeOffset> FilledByName { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, DateTimeOffset> FilledByItem { get; } = new(StringComparer.Ordinal);

    /// <summary>When a line about several items, such as a run's, last released each, by its UUID.</summary>
    internal Dictionary<string, DateTimeOffset> SharedByItem { get; } = new(StringComparer.Ordinal);

    /// <summary>When an agent was last released each field of an entry it asked for one field of, by the entry's name.</summary>
    internal Dictionary<string, Dictionary<string, DateTimeOffset>> FieldsByName { get; } = new(StringComparer.Ordinal);

    /// <summary>The last change to each entry the log records, by the entry's name.</summary>
    internal Dictionary<string, EntryChange> ChangesByName { get; } = new(StringComparer.Ordinal);

    /// <summary>When an item, by its UUID as hex, was last released or filled in, or null for never.</summary>
    internal DateTimeOffset? LastUseOf(string item) => new[]
    {
        ByItem.TryGetValue(item, out var clients) ? clients.Values.Max(access => (DateTimeOffset?)access.LastAt) : null,
        FilledByItem.TryGetValue(item, out var filled) ? filled : null,
        SharedByItem.TryGetValue(item, out var shared) ? shared : null,
    }.Max();
}

/// <summary>
/// Which entries are used and which agents received them, from what is already recorded: this vault's
/// granted audit lines, the owner's release ledger for this session and its waiting prompts.
/// </summary>
/// <remarks>
/// <para>
/// An entry's last use counts every release, the person's browser fills included and their own commands left out; its Agents card counts
/// only what agents received, because a browser pairing's lines are the person's own.
/// </para>
/// <para>
/// A line written before lines named their vault counts for whichever vault is open, a stated limit.
/// Every source names an entry the way prompts and audit lines do, so <see cref="KeyOf"/> is the one key.
/// </para>
/// </remarks>
public sealed class EntryActivity
{
    /// <summary>How long after its last release an entry reads as recent.</summary>
    public static readonly TimeSpan RecentWindow = TimeSpan.FromHours(2);

    private readonly DateTimeOffset _now;
    private readonly Dictionary<string, Dictionary<string, ClientAccess>> _released = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, ClientAccess>> _releasedItems = new(StringComparer.Ordinal);
    private readonly HashSet<string> _waitingItems = new(StringComparer.Ordinal);
    private readonly AuditReleases _folded;
    private readonly ApproverActivity _live;
    private readonly IReadOnlyList<AgentReach> _reach;

    private EntryActivity(AuditReleases folded, ApproverActivity live, IReadOnlyList<AgentReach> reach, DateTimeOffset now)
    {
        _folded = folded;
        _live = live;
        _reach = reach;
        _now = now;
    }

    /// <summary>Builds the picture from everything recorded.</summary>
    /// <param name="audit">Audit entries read so far.</param>
    /// <param name="vaultKey">The open vault's identity key.</param>
    /// <param name="live">What the owner holds now.</param>
    /// <param name="session">What the owner released this session.</param>
    /// <param name="now">The time the recent window is measured from.</param>
    /// <param name="reach">What each attached agent can name without having asked yet.</param>
    /// <param name="vaultId">The ID kept for this vault in the agent rules, or null while there is none.</param>
    /// <returns>The picture.</returns>
    public static EntryActivity Build(
        IReadOnlyList<AuditEntry> audit,
        string vaultKey,
        ApproverActivity live,
        IReadOnlyList<ReleaseSeen> session,
        DateTimeOffset now,
        IReadOnlyList<AgentReach>? reach = null,
        string? vaultId = null) =>
        Build(Fold(audit, vaultKey, vaultId), live, session, now, reach);

    /// <summary>Folds this vault's granted audit lines into who received each entry and when the person's browser filled it, which a refresh that read no new line can reuse.</summary>
    /// <param name="audit">Audit entries read so far.</param>
    /// <param name="vaultKey">The open vault's identity key.</param>
    /// <param name="vaultId">The ID kept for this vault in the agent rules, or null while there is none.</param>
    /// <returns>What the lines released.</returns>
    public static AuditReleases Fold(IReadOnlyList<AuditEntry> audit, string vaultKey, string? vaultId = null)
    {
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(vaultKey);

        var folded = new AuditReleases();
        bool Here(AuditEntry line) => line.BelongsTo(vaultKey, vaultId, includeUnnamed: true);
        var stopped = StoppedReads.In(audit.Where(Here));

        foreach (var entry in audit)
        {
            if (!entry.Granted || entry.At is not { } at || !Here(entry))
            {
                continue;
            }

            FoldChange(folded, entry, at);

            // A listing, a search, a terminal's edit or lookup, an agent's item change, a merge, a kind change and a rule's change or end name items but release nothing, so none is a use. A command's own read is the person's, not an agent's.
            if (stopped.Contains(entry.Request)
                || string.Equals(entry.Tool, AuditTools.List, StringComparison.Ordinal)
                || string.Equals(entry.Tool, AuditTools.Find, StringComparison.Ordinal)
                || string.Equals(entry.Tool, AuditTools.Edit, StringComparison.Ordinal)
                || string.Equals(entry.Tool, AuditTools.ItemExists, StringComparison.Ordinal)
                || string.Equals(entry.Tool, AuditTools.ItemChange, StringComparison.Ordinal)
                || string.Equals(entry.Tool, AuditTools.Merge, StringComparison.Ordinal)
                || string.Equals(entry.Tool, AuditTools.KindChange, StringComparison.Ordinal)
                || string.Equals(entry.Tool, AuditTools.AccessChange, StringComparison.Ordinal)
                || entry is { Tool: AuditTools.Credential, Actor: AuditActor.Terminal })
            {
                continue;
            }

            IReadOnlyList<string> named = entry.Entries.Count > 0 ? entry.Entries : entry.Entry.Length > 0 ? [entry.Entry] : [];

            // A browser's fill is the person's own use of the item, never an agent's access to it.
            if (entry.ByBrowser)
            {
                foreach (var each in named)
                {
                    Filled(folded.FilledByName, Key(each), at);
                }

                if (entry.Item.Length > 0)
                {
                    Filled(folded.FilledByItem, entry.Item, at);
                }

                continue;
            }

            var client = TokenAuditReason.TryName(entry.Reason, out var token)
                ? $"{token} · token"
                : entry.Client.Length > 0 ? entry.Client : "an unnamed agent";
            var how = string.Equals(entry.Tool, "run", StringComparison.Ordinal) && entry.Method != "token" ? "run" : entry.Method;

            foreach (var each in named)
            {
                Released(folded.ByName, Key(each), client, how, at, counted: true);
            }

            // A request for one field of one entry names the field the agent was released.
            if (named.Count == 1 && entry.Field.Length > 0)
            {
                if (!folded.FieldsByName.TryGetValue(Key(named[0]), out var fields))
                {
                    fields = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
                    folded.FieldsByName[Key(named[0])] = fields;
                }

                fields[entry.Field] = fields.TryGetValue(entry.Field, out var known) && known > at ? known : at;
            }

            if (entry.Item.Length > 0)
            {
                Released(folded.ByItem, entry.Item, client, how, at, counted: true);
            }

            foreach (var each in entry.Items)
            {
                Filled(folded.SharedByItem, each, at);
            }
        }

        return folded;
    }

    /// <summary>Builds the picture from audit lines already folded and what this session and the owner hold now.</summary>
    /// <param name="released">What the audit lines released, from <see cref="Fold"/>, which this leaves as it was.</param>
    /// <param name="live">What the owner holds now.</param>
    /// <param name="session">What the owner released this session.</param>
    /// <param name="now">The time the recent window is measured from.</param>
    /// <param name="reach">What each attached agent can name without having asked yet.</param>
    /// <returns>The picture.</returns>
    public static EntryActivity Build(
        AuditReleases released,
        ApproverActivity live,
        IReadOnlyList<ReleaseSeen> session,
        DateTimeOffset now,
        IReadOnlyList<AgentReach>? reach = null)
    {
        ArgumentNullException.ThrowIfNull(released);
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(session);

        var activity = new EntryActivity(released, live, reach ?? [], now);

        // Copied, because the session's releases below change counts and times the fold is reused for.
        CopyInto(activity._released, released.ByName);
        CopyInto(activity._releasedItems, released.ByItem);

        // Every other release the ledger holds is also an audit line: it moves the time, not the count.
        foreach (var seen in session)
        {
            Released(activity._released, Key(seen.Entry), seen.Client, seen.How, seen.At, counted: seen.How == "run --session");

            if (seen.Item is { } item)
            {
                Released(activity._releasedItems, item, seen.Client, seen.How, seen.At, counted: false);
            }
        }

        foreach (var waiting in live.Waiting)
        {
            activity._waitingItems.UnionWith(waiting.Ask.Keys.Select(key => key.Item).OfType<string>());
        }

        return activity;
    }

    /// <summary>An entry as every prompt and audit line names it.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>Its display path, capped as an audit line caps it.</returns>
    public static string KeyOf(EntryName entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return Key(EntryName.Shown(entry));
    }

    /// <summary>An entry's state and last use, by an agent or by the person's browser.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="byItem">
    /// Whether to read only what names the entry's own UUID, for an item another shares its name with, whose name alone
    /// cannot say which of them an agent received.
    /// </param>
    /// <returns>In use, recent or idle.</returns>
    public EntryUse Use(EntryName entry, bool byItem = false)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var (released, waiting) = Recorded(entry, byItem);

        return UseOf(new[] { LastRelease(released), LastFill(entry, byItem) }.Max(), waiting);
    }

    /// <summary>
    /// Whether agents can see an entry: an attached agent's reach covers it,
    /// or it has been released or is waiting on a person.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="tags">The entry's own tags, which a <c>tag:</c> pattern reads.</param>
    /// <param name="byItem">Whether to read only what names the entry's own UUID, as <see cref="Use"/> does.</param>
    /// <returns>Whether the Agents card belongs on its pane.</returns>
    public bool AgentsCanSee(EntryName entry, IReadOnlyList<string> tags, bool byItem = false)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(tags);

        if (_reach.Any(agent => agent.Reach(entry, tags, null) != ExposureReach.None))
        {
            return true;
        }

        var access = Access(entry, byItem);
        return access.Clients.Count > 0 || access.Waiting;
    }

    /// <summary>The attached agents that can name an entry without having asked yet.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="tags">The entry's own tags, which a <c>tag:</c> pattern reads.</param>
    /// <returns>Each such agent's name once, in ordinal order; empty when none can.</returns>
    public IReadOnlyList<string> Seeing(EntryName entry, IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(tags);

        return [.. _reach
            .Where(agent => agent.Reach(entry, tags, null) != ExposureReach.None)
            .Select(agent => agent.Agent)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// How much of an entry each attached agent would see at another place: what is set for a folder holds for what is in it, and a pattern kept
    /// from an earlier keypaste matches names, so a move can widen or narrow what an agent sees, from the whole entry to only its project values
    /// or nothing, and back; a rename can through a pattern alone.
    /// </summary>
    /// <param name="from">Its name now.</param>
    /// <param name="to">Where it would be.</param>
    /// <param name="tags">Its own tags, which it keeps.</param>
    /// <returns>Each agent whose reach would change, with its reach before and after, in ordinal order.</returns>
    public SightChange SeeingOnce(EntryName from, NewPlace to, IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(tags);

        var before = ReachByAgent(from, tags, null);
        var after = ReachByAgent(from, tags, to);

        return new SightChange(
        [
            .. before.Keys.Union(after.Keys, StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(agent => new AgentSightChange(agent, before.GetValueOrDefault(agent), after.GetValueOrDefault(agent)))
                .Where(change => change.Before != change.After),
        ]);
    }

    /// <summary>The most of an entry each attached agent reaches, by any of its exposures, leaving out those that reach nothing.</summary>
    private Dictionary<string, ExposureReach> ReachByAgent(EntryName entry, IReadOnlyList<string> tags, NewPlace? to)
    {
        Dictionary<string, ExposureReach> reach = new(StringComparer.Ordinal);

        foreach (var agent in _reach)
        {
            var level = agent.Reach(entry, tags, to);

            if (level > reach.GetValueOrDefault(agent.Agent))
            {
                reach[agent.Agent] = level;
            }
        }

        return reach;
    }

    /// <summary>What the Agents card shows for an entry.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="byItem">Whether to read only what names the entry's own UUID, as <see cref="Use"/> does.</param>
    /// <returns>Its use, its clients newest first and whether a request waits on it.</returns>
    public EntryAgentAccess Access(EntryName entry, bool byItem = false)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var (released, waiting) = Recorded(entry, byItem);

        IReadOnlyList<ClientAccess> clients = released is { } byClient
            ? [.. byClient.Values.OrderByDescending(access => access.LastAt).ThenBy(access => access.Client, StringComparer.Ordinal)]
            : [];

        return new EntryAgentAccess(UseOf(LastRelease(released), waiting), clients, waiting);
    }

    /// <summary>The last change the log records to an entry: an agent's, a terminal's or a merge's, or null when it records none.</summary>
    /// <param name="entry">The entry, by its name.</param>
    /// <returns>When and by whom.</returns>
    public EntryChange? LastChange(EntryName entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return _folded.ChangesByName.GetValueOrDefault(KeyOf(entry));
    }

    // A granted line that changed items: an agent's change or save, a terminal's edit, or a merge.
    private static void FoldChange(AuditReleases folded, AuditEntry entry, DateTimeOffset at)
    {
        EntryChange? change = entry.Tool switch
        {
            AuditTools.ItemChange or AuditTools.Save or AuditTools.Set => new EntryChange(at, entry.Label.Length > 0 ? entry.Label : entry.Client, EntryChangeWay.Agent),
            AuditTools.Edit => new EntryChange(at, null, EntryChangeWay.Terminal),
            AuditTools.Merge => new EntryChange(at, null, EntryChangeWay.Merge),
            _ => null,
        };

        if (change is null)
        {
            return;
        }

        foreach (var each in entry.Entries.Count > 0 ? entry.Entries : entry.Entry.Length > 0 ? [entry.Entry] : [])
        {
            if (!folded.ChangesByName.TryGetValue(Key(each), out var known) || known.At <= at)
            {
                folded.ChangesByName[Key(each)] = change;
            }
        }
    }

    /// <summary>The fields of an entry an agent was released within <see cref="RecentWindow"/>, by name, as its pane marks them.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The fields' names, never a value; none for an entry no agent asked one field of lately.</returns>
    public IReadOnlyList<string> RecentFields(EntryName entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return _folded.FieldsByName.TryGetValue(KeyOf(entry), out var fields)
            ? [.. fields.Where(field => _now - field.Value <= RecentWindow).Select(field => field.Key).Order(StringComparer.Ordinal)]
            : [];
    }

    private static DateTimeOffset? LastRelease(Dictionary<string, ClientAccess>? released) =>
        released is { } clients ? clients.Values.Max(access => access.LastAt) : null;

    private EntryUse UseOf(DateTimeOffset? last, bool waiting)
    {
        var state = waiting
            ? EntryUseState.InUse
            : last is { } at && _now - at <= RecentWindow ? EntryUseState.Recent : EntryUseState.Idle;

        return new EntryUse(state, last);
    }

    /// <summary>What is recorded of an entry, by its name or by its UUID, and whether a waiting request is about it, which its UUID alone tells.</summary>
    private (Dictionary<string, ClientAccess>? Released, bool Waiting) Recorded(EntryName entry, bool byItem)
    {
        if (byItem)
        {
            return entry.Uuid is { } item
                ? (_releasedItems.GetValueOrDefault(item), _waitingItems.Contains(item))
                : (null, false);
        }

        return (_released.GetValueOrDefault(KeyOf(entry)), false);
    }

    /// <summary>When the person's browser last filled an entry, by its name or by its UUID, or null.</summary>
    private DateTimeOffset? LastFill(EntryName entry, bool byItem)
    {
        if (byItem)
        {
            return entry.Uuid is { } item && _folded.FilledByItem.TryGetValue(item, out var byUuid) ? byUuid : null;
        }

        return _folded.FilledByName.TryGetValue(KeyOf(entry), out var byName) ? byName : null;
    }

    private static void CopyInto(Dictionary<string, Dictionary<string, ClientAccess>> target, Dictionary<string, Dictionary<string, ClientAccess>> folded)
    {
        foreach (var (key, byClient) in folded)
        {
            target[key] = new Dictionary<string, ClientAccess>(byClient, StringComparer.Ordinal);
        }
    }

    private static void Released(Dictionary<string, Dictionary<string, ClientAccess>> released, string key, string client, string how, DateTimeOffset at, bool counted)
    {
        if (!released.TryGetValue(key, out var byClient))
        {
            byClient = new Dictionary<string, ClientAccess>(StringComparer.Ordinal);
            released[key] = byClient;
        }

        byClient[client] = byClient.TryGetValue(client, out var known)
            ? known with
            {
                Releases = known.Releases + (counted ? 1 : 0),
                LastAt = at > known.LastAt ? at : known.LastAt,
                How = at > known.LastAt ? how : known.How,
            }
            : new ClientAccess(client, at, 1, how);
    }

    private static void Filled(Dictionary<string, DateTimeOffset> filled, string key, DateTimeOffset at)
    {
        if (!filled.TryGetValue(key, out var known) || at > known)
        {
            filled[key] = at;
        }
    }

    private static string Key(string shown) =>
        EntryNameSanitizer.SanitizePath(shown, maximumLength: AuditArgs.EntryLength).Text;
}
