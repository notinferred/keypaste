using Keypaste.Core.Activity;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Clients;

namespace Keypaste.Desktop.Session;

/// <summary>
/// The picture of what agents did with this vault's entries, read again every few seconds: this
/// vault's granted audit lines, the session's release ledger, and what the authority holds now.
/// Never a value.
/// </summary>
/// <remarks>
/// A refresh continues where the last read stopped and drops lines older than <see cref="Horizon"/>.
/// The first read and a change of vault ID need the whole log, so with a <c>post</c> they run on a pool thread.
/// </remarks>
internal sealed class EntryActivitySource : IDisposable
{
    /// <summary>How often the picture is rebuilt.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>How far back audit lines are kept.</summary>
    internal static readonly TimeSpan Horizon = TimeSpan.FromDays(30);

    private readonly AppAuthority _authority;
    private readonly string _auditPath;
    private readonly string _vaultKey;
    private string? _vaultId;
    private readonly TimeProvider _clock;
    private readonly Action<Action>? _post;
    private readonly ITimer _timer;
    private readonly Lock _gate = new();
    private readonly List<AuditEntry> _read = [];
    private AuditPosition _position = AuditPosition.Start;
    private AuditReleases? _released;
    private AuditNames _names = AuditNames.None;
    private bool _reading;
    private bool _disposed;

    /// <param name="authority">What answers agents for this vault.</param>
    /// <param name="auditPath">The audit log.</param>
    /// <param name="vaultKey">The vault's identity key; other vaults' lines are ignored.</param>
    /// <param name="clock">What the interval and the windows are measured on.</param>
    /// <param name="post">Runs an action on the UI thread; null runs it where it is.</param>
    internal EntryActivitySource(
        AppAuthority authority, string auditPath, string vaultKey, TimeProvider clock, Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(auditPath);
        ArgumentNullException.ThrowIfNull(vaultKey);
        ArgumentNullException.ThrowIfNull(clock);

        _authority = authority;
        _auditPath = auditPath;
        _vaultKey = vaultKey;
        _clock = clock;
        _post = post;

        if (post is null)
        {
            Refresh();
            _timer = clock.CreateTimer(_ => Refresh(), null, Interval, Interval);
        }
        else
        {
            _timer = clock.CreateTimer(_ => post(Refresh), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            Refresh();
        }
    }

    /// <summary>Raised after the picture was rebuilt, on the thread <c>post</c> runs on.</summary>
    internal event EventHandler? Changed;

    /// <summary>The latest picture, or null until the log has been read for the current vault ID.</summary>
    internal EntryActivity? Current { get; private set; }

    /// <summary>Reads what was appended, starting again when the vault's ID has changed.</summary>
    internal void Refresh() => Refresh(wholeLogRead: false);

    private void Refresh(bool wholeLogRead)
    {
        lock (_gate)
        {
            if (_disposed || (_reading && !wholeLogRead))
            {
                return;
            }

            _reading = false;
            var now = _clock.GetUtcNow();
            var id = _authority.Session.CurrentUnlock?.Lifetime.RulesWrite.KeptAccessId(_vaultKey);
            var changed = !string.Equals(id, _vaultId, StringComparison.Ordinal);
            if (changed)
            {
                // A move confirmed since the last read can make earlier lines this vault's.
                _vaultId = id;
                _read.Clear();
                _position = AuditPosition.Start;
                _released = null;
                Current = null;
            }

            if (_position == AuditPosition.Start && _post is { } post)
            {
                if (!wholeLogRead || changed)
                {
                    _reading = true;
                    _ = Task.Run(() => ReadFirst(id, post));
                    return;
                }
            }
            else if (AuditReader.TryReadFrom(_auditPath, _position, out var appended, out var next, out _, out _))
            {
                // A replaced file is read from its start again, which numbers its lines from one again.
                if (appended.Count > 0 && appended[0].Line <= _position.Line)
                {
                    _read.Clear();
                    changed = true;
                }

                _position = next;
                var before = _read.Count;
                _read.AddRange(appended.Where(line => Usable(line, id)));
                changed |= _read.Count != before;
            }

            changed |= _read.RemoveAll(entry => entry.At is not { } at || now - at > Horizon) > 0;

            // A rename moves an item's past with it, and a name used again brings none along.
            var names = _authority.NamesNow(_read);
            changed |= !names.IsSameAs(_names);
            _names = names;

            // Cleared before folding again, so a fold that throws is retried next tick instead of a stale one standing in.
            if (changed)
            {
                _released = null;
            }

            _released ??= EntryActivity.Fold([.. _read.Where(line => !_names.IsGone(line)).Select(_names.Now)], _vaultKey, id);

            Current = EntryActivity.Build(_released, _authority.Activity, _authority.Released, now, Reach());
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads the whole log off the thread <c>post</c> runs on, then posts the first picture.</summary>
    private void ReadFirst(string? id, Action<Action> post)
    {
        try
        {
            if (AuditReader.TryReadFrom(_auditPath, AuditPosition.Start, out var appended, out var next, out _, out _))
            {
                var usable = appended.Where(line => Usable(line, id)).ToList();

                lock (_gate)
                {
                    if (!_disposed)
                    {
                        _position = next;
                        _read.AddRange(usable);
                        _released = null;
                    }
                }
            }
        }
        finally
        {
            // Even a failed read must let the next tick try again.
            post(Start);
        }
    }

    /// <summary>Builds the first picture where <c>post</c> runs it, then starts the interval.</summary>
    private void Start()
    {
        Refresh(wholeLogRead: true);

        lock (_gate)
        {
            if (!_disposed && !_reading)
            {
                _timer.Change(Interval, Interval);
            }
        }
    }

    /// <summary>
    /// Whether the picture can use the line: only this vault's granted releases are held, and the lines that say one was stopped, so other vaults' lines, other refusals,
    /// a terminal's edit or lookup, an agent's item change, a merge and a kind change are not kept and walked for a month.
    /// </summary>
    private bool Usable(AuditEntry entry, string? vaultId) =>
        (entry.Granted || StoppedReads.IsStop(entry))
        && entry.BelongsTo(_vaultKey, vaultId, includeUnnamed: true)
        && !string.Equals(entry.Tool, AuditTools.Edit, StringComparison.Ordinal)
        && !string.Equals(entry.Tool, AuditTools.ItemExists, StringComparison.Ordinal)
        && !string.Equals(entry.Tool, AuditTools.ItemChange, StringComparison.Ordinal)
        && !string.Equals(entry.Tool, AuditTools.Merge, StringComparison.Ordinal)
        && !string.Equals(entry.Tool, AuditTools.KindChange, StringComparison.Ordinal);

    /// <summary>
    /// What agents can name here: for each attached bridge, named as a screen names its client, what the person set for it in this vault.
    /// </summary>
    private List<AgentReach> Reach()
    {
        var clients = _authority.Clients;

        if (clients.Count == 0)
        {
            return [];
        }

        var session = _authority.Session;
        using var read = session.Read();

        if (read.Vault is not { } vault || session.ReadAccess(vault) is not { } linked)
        {
            return [];
        }

        var rules = session.ReadAgentRules(vault);
        return [.. clients.Select(client => (Client: client, Access: new AgentAccess(linked, rules, client.Asking, client.Exposure, _clock.GetUtcNow())))
            .Select(agent => new AgentReach(
                ConnectedClient.Named(agent.Client.Label, agent.Client.Name),
                (entry, tags, to) => to is null ? agent.Access.Reach(entry, tags) : agent.Access.ReachOnce(entry, tags, to)))];
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _read.Clear();
            _released = null;
            Current = null;
        }

        _timer.Dispose();
    }
}
