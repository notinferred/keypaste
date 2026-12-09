using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;

namespace Keypaste.Cli;

/// <summary>
/// A terminal's request to a vault the keypaste app has open and locked (S-0008b): it joins Waiting to unlock on the app's unlock
/// screen, as <c>terminal</c>; <c>keypaste run</c> waits up to 45 seconds for the person to unlock it there, Ctrl+C ending the wait,
/// and the shell hook returns at once, so the prompt never waits.
/// </summary>
/// <remarks>Nothing here opens the vault or reads a password: the password is typed only into keypaste's own window (THREATS.md T-7).</remarks>
internal static class LockedVault
{
    /// <summary>Puts a row on the unlock screen of the app locked on <paramref name="vaultPath"/>, if one is, and returns at once.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="asked">What the terminal asks, in a few plain words.</param>
    /// <param name="context">The terminal.</param>
    /// <param name="cancellationToken">Ends the exchange.</param>
    /// <returns>Whether an app locked on the vault holds the row.</returns>
    internal static async Task<bool> TellAsync(string vaultPath, string asked, CliContext context, CancellationToken cancellationToken)
    {
        var (token, _) = await LockedAppEndpoint.WaitAsync(NameFor(vaultPath, context), UnlockWaitKind.Terminal, "terminal", asked, cancellationToken);
        return token is not null;
    }

    /// <summary>Waits for the app locked on <paramref name="vaultPath"/>, if one is, to have it unlocked.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="asked">What the command asks, in a few plain words, such as <c>run npm test</c>.</param>
    /// <param name="waits">What the command prints to say it waits, once the app holds the request.</param>
    /// <param name="context">The terminal.</param>
    /// <param name="cancellationToken">Ends the wait, as the command's own bound does.</param>
    /// <returns>What came of it, with the app's or keypaste's words for a refusal.</returns>
    internal static async Task<(UnlockHoldOutcome Outcome, string Refusal)> WaitAsync(string vaultPath, string asked, string waits, CliContext context, CancellationToken cancellationToken)
    {
        var name = NameFor(vaultPath, context);
        using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        using (context.OnInterrupt(interrupted.Cancel))
        {
            try
            {
                return await UnlockHold.WaitAsync(
                    name,
                    UnlockWaitKind.Terminal,
                    "terminal",
                    asked,
                    context.Clock,
                    () =>
                    {
                        context.Stderr.WriteLine(waits);
                        context.Stderr.Flush();
                    },
                    null,
                    interrupted.Token);
            }
            catch (OperationCanceledException)
            {
                return (UnlockHoldOutcome.StayedLocked, "the wait for the unlock was stopped");
            }
        }
    }

    private static string NameFor(string vaultPath, CliContext context) =>
        LockedAppEndpoint.NameFor(VaultIdentity.Of(KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)), vaultPath));
}
