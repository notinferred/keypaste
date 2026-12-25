using System.Diagnostics;
using Keypaste.Core.Home;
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
    // As long as the bridge tries again for an agent's request.
    private static readonly TimeSpan _settleBound = TimeSpan.FromSeconds(2);

    /// <summary>Puts a row on the unlock screen of the app locked on <paramref name="vaultPath"/>, if one is, and returns at once.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="asked">What the terminal asks, in a few plain words.</param>
    /// <param name="context">The terminal.</param>
    /// <param name="outOfReach">Told when an app is there and this process could not reach it.</param>
    /// <param name="cancellationToken">Ends the exchange.</param>
    /// <returns>Whether an app locked on the vault holds the row.</returns>
    internal static async Task<bool> TellAsync(string vaultPath, string asked, CliContext context, Action outOfReach, CancellationToken cancellationToken)
    {
        var (token, _) = await LockedAppEndpoint.WaitAsync(NameFor(vaultPath, context), UnlockWaitKind.Terminal, "terminal", asked, cancellationToken, outOfReach);
        return token is not null;
    }

    /// <summary>Whether the app takes connections for <paramref name="vaultPath"/> while locked on it.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="context">The terminal.</param>
    /// <param name="cancellationToken">Ends the attempt.</param>
    internal static ValueTask<bool> AppAnswersAsync(string vaultPath, CliContext context, CancellationToken cancellationToken) =>
        VaultConnection.LockedAppAnswersAsync(KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)), vaultPath, cancellationToken);

    /// <summary>
    /// Waits for an app that has just answered as locked, and may still be saving, to take requests to wait or to let the vault go.
    /// </summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="context">The terminal.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>False when it still has the vault and takes no requests once <see cref="_settleBound"/> has passed.</returns>
    internal static async Task<bool> SettledAsync(string vaultPath, CliContext context, CancellationToken cancellationToken)
    {
        var asked = Stopwatch.GetTimestamp();

        while (VaultClaim.AppMayHold(Home(context), vaultPath) && !await AppAnswersAsync(vaultPath, context, cancellationToken))
        {
            if (Stopwatch.GetElapsedTime(asked) >= _settleBound)
            {
                return false;
            }

            await Task.Delay(50, cancellationToken);
        }

        return true;
    }

    /// <summary>Ends an unlock of <paramref name="vaultPath"/> under way in the app, for <c>keypaste lock</c>.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="context">The terminal.</param>
    /// <param name="outOfReach">Told when an app is there and this process could not reach it.</param>
    /// <param name="cancellationToken">Ends the exchange.</param>
    /// <returns>As <see cref="LockedAppEndpoint.LockAsync"/> says.</returns>
    internal static Task<bool?> EndUnlockAsync(string vaultPath, CliContext context, Action outOfReach, CancellationToken cancellationToken) =>
        LockedAppEndpoint.LockAsync(NameFor(vaultPath, context), cancellationToken, outOfReach);

    /// <summary>
    /// Starts the app installed with this <c>keypaste</c>, when keypaste is closed and a terminal is attached, and returns at once, so the
    /// shell hook's prompt never waits; the next prompt puts its row on the unlock screen the app opens at.
    /// </summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="context">The terminal.</param>
    /// <returns>Whether the app was started, or a start was under way.</returns>
    internal static bool StartApp(string vaultPath, CliContext context)
    {
        if (!context.Prompt.IsInteractive || context.ClosedApp(Home(context)) is not { } closed)
        {
            return false;
        }

        var (outcome, reason) = closed.StartWithoutWaiting($"{UnlockWaitKind.Terminal}:{NameFor(vaultPath, context)}", vaultPath);

        if (reason.Length > 0)
        {
            context.Stderr.WriteLine($"keypaste: {reason}");
        }

        return outcome == ClosedAppOutcome.Started;
    }

    /// <summary>Waits for the app locked on <paramref name="vaultPath"/>, if one is, to have it unlocked.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="asked">What the command asks, in a few plain words, such as <c>run npm test</c>.</param>
    /// <param name="waits">What the command prints to say it waits, once the app holds the request.</param>
    /// <remarks>With keypaste closed and a terminal attached, the app installed with this <c>keypaste</c> is started for the wait (S-0008c); piped input starts nothing.</remarks>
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
                var (outcome, refusal) = await UnlockHold.WaitAsync(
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
                    context.Prompt.IsInteractive && context.ClosedApp(Home(context)) is { } closed ? new ClosedAppStart(closed, vaultPath) : null,
                    interrupted.Token);

                // An app that takes the connection and never answers is there, so the command must not go on as with keypaste closed.
                if (outcome == UnlockHoldOutcome.NoApp && await AppAnswersAsync(vaultPath, context, interrupted.Token))
                {
                    return (UnlockHoldOutcome.OutOfReach, string.Empty);
                }

                // Why nothing was started, as when keypaste was uninstalled; the command then goes on as with keypaste closed.
                if (outcome == UnlockHoldOutcome.NoApp && refusal.Length > 0)
                {
                    context.Stderr.WriteLine($"keypaste: {refusal}");
                }

                return (outcome, refusal);
            }
            catch (OperationCanceledException)
            {
                return (UnlockHoldOutcome.StayedLocked, "the wait for the unlock was stopped");
            }
        }
    }

    private static string NameFor(string vaultPath, CliContext context) =>
        LockedAppEndpoint.NameFor(VaultIdentity.Of(Home(context), vaultPath));

    private static string Home(CliContext context) => KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
}
