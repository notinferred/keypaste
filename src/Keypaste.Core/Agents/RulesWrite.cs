using System.Runtime.CompilerServices;

namespace Keypaste.Core.Agents;

/// <summary>
/// What one unlock knows the agent rules have kept, whichever open copy of the vault it holds.
/// From before the vault counts a change until the file holds it, a reader gets the rules last kept.
/// </summary>
public sealed class RulesWrite
{
    // A move can be confirmed while the old path is still open. Nothing here keeps an unlock alive.
    private static readonly ConditionalWeakTable<RulesWrite, Lock> _unlocks = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string?> _ids = new(StringComparer.Ordinal);
    private WeakReference<Vault>? _reopened;
    private string? _root;
    private volatile Kept? _kept;
    private int _ended;

    /// <summary>A move can overtake even the first read, before it has found an ID.</summary>
    internal int Reading(string key)
    {
        lock (_gate)
        {
            if (_ids.TryAdd(key, null))
            {
                _unlocks.TryAdd(this, _gate);
            }

            return Ended;
        }
    }

    /// <summary>Withdraws the earlier path's ID before another vault can write a line with it.</summary>
    internal static void MovedFrom(string key)
    {
        foreach (var (unlock, gate) in _unlocks)
        {
            lock (gate)
            {
                if (unlock._ids.Remove(key))
                {
                    Interlocked.Increment(ref unlock._ended);
                }
            }
        }
    }

    /// <summary>The ID the rules keep for the current file, available through the last line written at lock.</summary>
    /// <param name="vaultKey">The path key in the home that keeps the rules.</param>
    /// <returns>The kept ID, or null while the rules have none or the file may be a copy.</returns>
    public string? KeptAccessId(string vaultKey)
    {
        lock (_gate)
        {
            return _ids.GetValueOrDefault(vaultKey);
        }
    }

    /// <summary>A reload can put a different file at the same path. Only the copy the owner accepts counts.</summary>
    /// <param name="vault">The file now open under this unlock.</param>
    public void Reopened(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var root = vault.RootGroupHex;
        lock (_gate)
        {
            // Readers can still hold the replaced copy. The log must not keep the open one alive after lock.
            _reopened = new(vault);
            if (!string.Equals(_root, root, StringComparison.Ordinal))
            {
                _root = root;
                _ids.Clear();
            }
        }
    }

    /// <summary>Remembers what a sealed write kept, or what a read found if no write superseded it.</summary>
    internal void Remember(Vault vault, string key, AccessSentences? kept, int? readAt = null)
    {
        string root;
        try
        {
            root = vault.RootGroupHex;
        }
        catch (ObjectDisposedException)
        {
            // A read left behind by a reload or a lock cannot speak for the current file.
            return;
        }

        var id = kept is null ? null : AccessMap.KnownAt(kept, key, root)?.Id;
        lock (_gate)
        {
            if (_reopened is not null && (!_reopened.TryGetTarget(out var current) || !ReferenceEquals(current, vault)))
            {
                return;
            }

            if (readAt is not null && (_kept is not null || Ended != readAt))
            {
                return;
            }

            _root ??= root;
            if (string.Equals(_root, root, StringComparison.Ordinal))
            {
                _ids[key] = id;
            }
        }
    }

    /// <summary>How many changes have ended, so a reader knows one ended while it read.</summary>
    internal int Ended => Volatile.Read(ref _ended);

    /// <summary>The rules last kept in a file while a change to it is under way, otherwise null.</summary>
    /// <param name="path">The rules file.</param>
    internal Kept? KeptFor(string path) => _kept is { } kept && string.Equals(kept.Path, path, StringComparison.Ordinal) ? kept : null;

    /// <summary>Starts a change. The caller holds the file's lock.</summary>
    internal void Start(Kept kept) => _kept = kept;

    /// <summary>Ends it, kept or not.</summary>
    internal void End()
    {
        // Counted first, so a reader that finds no change under way also finds that one ended.
        Interlocked.Increment(ref _ended);
        _kept = null;
    }

    /// <summary>The rules a reader gets while a change is under way.</summary>
    /// <param name="Path">The rules file.</param>
    /// <param name="Rules">The rules that held as the change started.</param>
    /// <param name="Ignored">Why the file was ignored then, or null.</param>
    internal sealed record Kept(string Path, AgentRules Rules, string? Ignored);
}
