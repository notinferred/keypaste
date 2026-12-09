using Keypaste.Core.Ownership;

namespace Keypaste.Mcp;

/// <summary>
/// Puts a row on the unlock screen of the desktop app open and locked on a vault this bridge serves, so the person sees that an agent
/// asked.
/// </summary>
/// <remarks>
/// Called only where a call is about to be refused because nothing holds the vault, and it changes only what
/// the agent reads: the call is still refused, and recorded as finding nothing holding the vault.
/// </remarks>
internal static class LockedApp
{
    /// <summary>Asks the app listening for a vault this bridge serves, if one is, to list that an agent asked, waiting for nothing.</summary>
    /// <param name="vault">The vault the call was for, which names where the app listens, or null without one.</param>
    /// <param name="client">Who the agent says it is, which names its row, or null.</param>
    /// <param name="asked">What it asked, in a few plain words.</param>
    /// <param name="cancellationToken">The call's token; cancelled first, nothing is asked.</param>
    /// <returns>Whether an app listening for this vault answered. False without a vault.</returns>
    /// <remarks>For a listing or a search, which several vaults answer at once, so a locked one holds up none of the others.</remarks>
    internal static async Task<bool> TellAsync(BridgeVault? vault, Core.Ipc.AttachClient? client, string asked, CancellationToken cancellationToken)
    {
        if (vault is null)
        {
            return false;
        }

        var (token, refusal) = await LockedAppEndpoint.WaitAsync(vault.LockedAppName, UnlockWaitKind.Agent, client?.Label ?? client?.Name ?? "an agent", asked, cancellationToken).ConfigureAwait(false);
        return token is not null || refusal.Length > 0;
    }
}
