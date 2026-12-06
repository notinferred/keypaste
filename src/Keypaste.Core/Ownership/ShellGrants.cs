namespace Keypaste.Core.Ownership;

/// <summary>
/// The shells a person allowed to load a stage, each with the names, items and protection they were shown, and for a folder's file a
/// digest of its text, for one unlock only.
/// </summary>
/// <remarks>
/// Held in the owner's memory alone, never in the vault or on disk. The lock that ends the unlock forgets every grant, and a
/// grant asked about under any other unlock is not there.
/// </remarks>
internal sealed class ShellGrants
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Key, EnvPreview> _grants = [];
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
    /// <param name="file">A digest of the folder's verified file the person was shown, or null for a set no file names.</param>
    internal void Grant(SessionLifetime lifetime, ShellBinding shell, string project, string stage, string directory, EnvPreview shown, string? file = null)
    {
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (_gate)
        {
            if (!Serves(lifetime))
            {
                return;
            }

            _grants[new Key(shell.Pid, shell.Started, shell.Terminal, project, stage, directory, file)] = shown;
        }
    }

    /// <summary>What the person allowed this shell to load, or null when it holds no grant under <paramref name="lifetime"/>.</summary>
    /// <param name="lifetime">The unlock asking.</param>
    /// <param name="shell">The shell.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="directory">The folder.</param>
    /// <param name="file">A digest of the folder's verified file, or null for a set no file names: another file's text, a literal's value included, is another grant.</param>
    /// <returns>The names, items and protection the person was shown, or null.</returns>
    internal EnvPreview? Of(SessionLifetime lifetime, ShellBinding shell, string project, string stage, string directory, string? file = null)
    {
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (_gate)
        {
            return ReferenceEquals(_unlock, lifetime) && lifetime.IsLive
                && _grants.TryGetValue(new Key(shell.Pid, shell.Started, shell.Terminal, project, stage, directory, file), out var shown)
                    ? shown
                    : null;
        }
    }

    /// <summary>Forgets every shell's grant to load one stage, as renaming the stage does: a shell asks again for the stage by its new name.</summary>
    /// <param name="project">The environment.</param>
    /// <param name="stage">The stage's old name.</param>
    /// <returns>How many grants ended.</returns>
    internal int End(string project, string stage)
    {
        lock (_gate)
        {
            var ended = _grants.Keys.Where(key => string.Equals(key.Project, project, StringComparison.Ordinal) && string.Equals(key.Stage, stage, StringComparison.Ordinal)).ToList();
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

    private readonly record struct Key(int Pid, long Started, long? Terminal, string Project, string Stage, string Directory, string? File);
}
