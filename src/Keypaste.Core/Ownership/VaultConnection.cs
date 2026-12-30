using Keypaste.Core.Home;
using Keypaste.Messages.Ipc;

namespace Keypaste.Core.Ownership;

/// <summary>Connects to the app with a vault open, telling one that can't be reached from none.</summary>
public static class VaultConnection
{
    /// <summary>
    /// Connects as <see cref="ApproverClient.ConnectAsync"/> does, and where nothing answers asks the vault's claim, so an app that has it
    /// open and isn't listening here counts as out of reach too. One that is locked on it, or still unlocking it, listens for it and is within reach.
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
        return (client, client is null && (outOfReach
            || (home is not null && VaultClaim.AppMayHold(home, vaultPath) && !await LockedAppAnswersAsync(home, vaultPath, cancellationToken).ConfigureAwait(false))));
    }

    /// <summary>Whether an app locked on a vault, or still unlocking it, takes connections for it.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <returns>False where nothing listens, a socket a crashed app left included, or the app can't be reached.</returns>
    public static async ValueTask<bool> LockedAppAnswersAsync(string home, string vaultPath, CancellationToken cancellationToken)
    {
        var (answers, _) = await AnswersAsync(LockedAppEndpoint.NameFor(VaultIdentity.Of(home, vaultPath)), cancellationToken).ConfigureAwait(false);
        return answers;
    }

    /// <summary>Whether an app takes connections on one of its locked vaults' endpoints, asked once.</summary>
    /// <param name="name">The endpoint.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <returns>Whether it does, false for a socket a crashed app left; and whether an app is there that this process can't reach.</returns>
    public static async ValueTask<(bool Answers, bool OutOfReach)> AnswersAsync(string name, CancellationToken cancellationToken)
    {
        // A Windows pipe ends with its app, so one that is there is listened on, and a connect would only take an instance from a request.
        if (OperatingSystem.IsWindows() || !ApproverEndpoint.MayListen(name))
        {
            return (ApproverEndpoint.MayListen(name), false);
        }

        // One try: a listening socket takes the connection at once, and a dead one refuses it.
        var (connected, outOfReach) = await ApproverClient.ConnectPipeAsync(name, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        await using var pipe = connected;
        return (pipe is not null, outOfReach);
    }
}
