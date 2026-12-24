using Keypaste.Core.Ipc;

namespace Keypaste.Core.Ownership;

/// <summary>Connects to the app with a vault open, telling one that can't be reached from none.</summary>
public static class VaultConnection
{
    /// <summary>
    /// Connects as <see cref="ApproverClient.ConnectAsync"/> does, and where nothing answers asks the vault's claim, so an app that has it
    /// open and isn't listening here counts as out of reach too.
    /// </summary>
    /// <param name="pipeName">From <see cref="ApproverEndpoint.Resolve"/>.</param>
    /// <param name="home">keypaste's home directory, or null to ask no claim.</param>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="timeout">How long to wait for the app to answer the door.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <returns>A connected client; or null, with whether an app this process could not reach may have the vault open.</returns>
    public static async ValueTask<(ApproverClient? Client, bool OutOfReach)> ConnectAsync(
        string pipeName,
        string? home,
        string vaultPath,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var (client, outOfReach) = await ApproverClient.ConnectAsync(pipeName, timeout, cancellationToken).ConfigureAwait(false);
        return (client, client is null && (outOfReach || (home is not null && VaultClaim.AppIsOutOfReach(home, vaultPath))));
    }
}
