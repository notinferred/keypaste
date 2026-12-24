namespace Keypaste.Core.Ownership;

/// <summary>
/// Shells approved for one unlock, bound to the names, items and protection shown, any folder link and the verified file text if present.
/// </summary>
/// <remarks>
/// Held in the owner's memory alone, never in the vault or on disk. The lock that ends the unlock forgets every grant, and a
/// grant asked about under any other unlock is not there.
/// </remarks>
internal sealed class ShellGrants
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Key, Held> _grants = [];
    private SessionLifetime? _unlock;

    /// <summary>How many grants the current unlock holds.</summary>
    internal int Count
    {
        get
        {
            lock (_gate)
            {
                return _grants.Count;
            }
        }
    }

    /// <summary>Keeps what the person allowed one shell to load, until <paramref name="lifetime"/> ends.</summary>
    /// <param name="lifetime">The unlock the person answered under.</param>
    /// <param name="shell">The shell allowed.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="directory">The folder the person was shown.</param>
    /// <param name="shown">What the person was shown.</param>
    /// <param name="vault">The identity key of the vault the stage was released from.</param>
    /// <param name="file">A digest of the folder link and any verified file, or null for an unlinked request.</param>
    /// <param name="loaded">What the values loaded were, so a later prompt can tell they changed; null when they could not be read.</param>
    internal void Grant(SessionLifetime lifetime, ShellBinding shell, string project, string stage, string directory, EnvPreview shown, string vault, string? file, LoadedValues? loaded)
    {
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (_gate)
        {
            if (!Serves(lifetime))
            {
                return;
            }

            _grants[new Key(shell.Pid, shell.Started, shell.Terminal, project, stage, directory, file)] = new Held(shown, vault, loaded);
        }
    }

    /// <summary>What the person allowed this shell to load, or null when it holds no grant under <paramref name="lifetime"/>.</summary>
    /// <param name="lifetime">The unlock asking.</param>
    /// <param name="shell">The shell.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="directory">The folder.</param>
    /// <param name="file">A digest of the folder link and any verified file. A changed literal needs another grant.</param>
    /// <returns>What the person was shown and what was loaded, or null.</returns>
    internal Held? Of(SessionLifetime lifetime, ShellBinding shell, string project, string stage, string directory, string? file = null)
    {
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (_gate)
        {
            return ReferenceEquals(_unlock, lifetime) && lifetime.IsLive
                && _grants.TryGetValue(new Key(shell.Pid, shell.Started, shell.Terminal, project, stage, directory, file), out var grant)
                    ? grant
                    : null;
        }
    }

    /// <summary>Forgets every shell's grant to load one stage or any of a project's, as renaming or removing the stage and renaming or deleting the project do, so a shell asks again.</summary>
    /// <param name="gone">The stage or the project, by its old name.</param>
    /// <returns>How many grants ended.</returns>
    internal int End(ShellGrantScope gone)
    {
        lock (_gate)
        {
            var ended = _grants.Where(grant => gone.Covers(grant.Value.Vault, grant.Key.Project, grant.Key.Stage)).Select(grant => grant.Key).ToList();
            ended.ForEach(key => _grants.Remove(key));
            return ended.Count;
        }
    }

    /// <summary>Starts holding grants for <paramref name="lifetime"/>, forgetting any other unlock's, and forgets them all as it ends.</summary>
    private bool Serves(SessionLifetime lifetime)
    {
        if (ReferenceEquals(_unlock, lifetime))
        {
            return lifetime.IsLive;
        }

        _grants.Clear();
        _unlock = null;

        if (!lifetime.IsLive)
        {
            return false;
        }

        _unlock = lifetime;
        lifetime.Ended.Register(() => Forget(lifetime));
        return lifetime.IsLive;
    }

    private void Forget(SessionLifetime lifetime)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_unlock, lifetime))
            {
                _grants.Clear();
                _unlock = null;
            }
        }
    }

    /// <summary>One shell's grant.</summary>
    /// <param name="Shown">The names, items and protection the person was shown.</param>
    /// <param name="Vault">The identity key of the vault the stage was released from.</param>
    /// <param name="Loaded">What the values loaded were, or null when that is not known.</param>
    internal sealed record Held(EnvPreview Shown, string Vault, LoadedValues? Loaded);

    private readonly record struct Key(int Pid, long Started, long? Terminal, string Project, string Stage, string Directory, string? File);
}
