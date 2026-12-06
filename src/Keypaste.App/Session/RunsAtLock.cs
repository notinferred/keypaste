using Keypaste.Core.Audit;
using Keypaste.Core.Launch;
using Keypaste.Core.Ownership;

namespace Keypaste.App.Session;

/// <summary>What Stop programs at lock does as a vault locks: stops each listed program whose values came from a vault no longer unlocked here.</summary>
/// <remarks>
/// It runs on the locking thread and asks nothing, since a lock never waits on a question; the person reads what stopped afterwards.
/// A vault another still-unlocked vault shares nothing with keeps its own programs: a lock of one vault alone stops only that vault's.
/// </remarks>
internal static class RunsAtLock
{
    /// <summary>Stops every listed program whose vault is not among <paramref name="unlocked"/>.</summary>
    /// <param name="running">The app's list.</param>
    /// <param name="home">keypaste's home as the environment names it, or null for the default.</param>
    /// <param name="unlocked">The files of the vaults still unlocked in the app.</param>
    /// <returns>What was stopped.</returns>
    internal static IReadOnlyList<StoppedProgram> Stop(RunningPrograms running, string? home, IEnumerable<string> unlocked)
    {
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(unlocked);

        var resolved = KeypasteHome.Resolve(home);
        var open = unlocked.Select(path => VaultIdentity.Of(resolved, path)).ToList();

        return running.StopWhere(program => !open.Any(vault => vault.Names(program.Vault)));
    }
}
