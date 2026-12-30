namespace Keypaste.Core.Agents;

/// <summary>
/// The change to the agent rules under way in one unlock, whichever open copy of the vault the unlock holds: from before the open vault counts the change until its file holds it, a reader in
/// this process gets the rules last kept, never a count and a file that do not belong together.
/// </summary>
public sealed class RulesWrite
{
    private volatile Kept? _kept;
    private int _ended;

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
