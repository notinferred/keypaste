using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What putting one deleted item back did, in words.</summary>
/// <param name="Said">Where it is back, or null when it isn't.</param>
/// <param name="Problem">Why it isn't, or null.</param>
/// <param name="IsStale">Whether the vault answered, so a list of what Trash holds is read again; false where nothing could be saved.</param>
internal sealed record TrashRestore(string? Said, string? Problem, bool IsStale)
{
    /// <summary>Puts one deleted item back where it was, and says what came of it.</summary>
    internal static async Task<TrashRestore> RunAsync(AppVaultSession session, TrashRow row)
    {
        var write = await session.WriteAsync(
            vault => vault.RestoreRecycled(row.Id),
            outcome => outcome is RestoreOutcome.Restored or RestoreOutcome.RestoredToRoot,
            DroppedEdit.Of(session.Identity, row.DisplayTitle)).ConfigureAwait(true);

        if (write.Problem("restore this again") is { } problem)
        {
            return new TrashRestore(null, problem, IsStale: false);
        }

        return write.Value switch
        {
            RestoreOutcome.Restored => new($"{row.DisplayNameBesideFolder} is back in {row.Where}.", null, IsStale: true),
            RestoreOutcome.RestoredToRoot => new(UseText.RestoredWithoutFolder([row.DisplayName]), null, IsStale: true),
            RestoreOutcome.DestinationOccupied => new(null, $"Something else is called {row.DisplayTitle} in {row.Where} now, so this cannot go back under its own name. Rename or delete that one first.", IsStale: true),
            _ => new(null, $"{row.DisplayName} is not in the Trash any more. Check the list.", IsStale: true),
        };
    }
}
