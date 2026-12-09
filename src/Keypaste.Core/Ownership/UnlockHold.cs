namespace Keypaste.Core.Ownership;

/// <summary>What came of waiting for a locked vault's unlock.</summary>
public enum UnlockHoldOutcome
{
    /// <summary>No app listens locked on the vault, so the requester is refused as with no app open.</summary>
    NoApp = 0,

    /// <summary>The vault was unlocked while the request waited, or the app stopped listening, so the requester takes its normal path.</summary>
    Unlocked = 1,

    /// <summary>Nobody unlocked it in time, the person refused it, or keypaste locked: the app recorded the request's refusal, and the requester is told to ask again once it is unlocked.</summary>
    StayedLocked = 2,

    /// <summary>The app held nothing, as when its list is full: nothing was recorded there, and the requester is refused and told to ask again once it is unlocked.</summary>
    Refused = 3,
}

/// <summary>
/// The requester's side of Waiting to unlock (S-0008b): puts the request on the locked vault's unlock screen and asks every quarter
/// second how it stands, for up to <see cref="WaitingToUnlock.Expiry"/>, so an agent's bridge, <c>keypaste run</c> and the shell hook
/// go on once the person unlocks instead of refusing at once.
/// </summary>
/// <remarks>
/// It never opens the vault or reads a password (SECURITY.md law 11), and every way it can fail ends as no app or as staying locked,
/// both refusals (law 7). Cancelling it ends the wait at once; the row it put up then runs out on the app's clock.
/// </remarks>
public static class UnlockHold
{
    /// <summary>How often a waiting requester asks the app how its wait stands.</summary>
    public static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);

    /// <summary>Waits for the vault the locked app on <paramref name="name"/> listens for to be unlocked.</summary>
    /// <param name="name">The vault's locked app endpoint, from <see cref="LockedAppEndpoint.NameFor"/>.</param>
    /// <param name="kind">Who asks: <see cref="UnlockWaitKind.Agent"/> or <see cref="UnlockWaitKind.Terminal"/>.</param>
    /// <param name="requester">Who asks, as it names itself.</param>
    /// <param name="asked">A short plain description of what it asked.</param>
    /// <param name="clock">The clock the requester's own polls and its outer bound run on.</param>
    /// <param name="held">Told once the app holds the request, before the wait begins, so a terminal can say it waits; or null.</param>
    /// <param name="cancellationToken">Ends the wait at once.</param>
    /// <returns>What came of it.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<(UnlockHoldOutcome Outcome, string Refusal)> WaitAsync(
        string name,
        UnlockWaitKind kind,
        string requester,
        string asked,
        TimeProvider clock,
        Action? held,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(clock);

        var (token, refusal) = await LockedAppEndpoint.WaitAsync(name, kind, requester, asked, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (token is null)
        {
            return refusal.Length > 0 ? (UnlockHoldOutcome.Refused, refusal) : (UnlockHoldOutcome.NoApp, string.Empty);
        }

        held?.Invoke();

        // The app's own expiry decides; this bound only keeps a requester from waiting on an app whose clock stopped.
        var deadline = clock.GetUtcNow() + WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld;

        while (clock.GetUtcNow() < deadline)
        {
            await Task.Delay(Poll, clock, cancellationToken).ConfigureAwait(false);

            switch (await LockedAppEndpoint.StateAsync(name, token, cancellationToken).ConfigureAwait(false))
            {
                case UnlockWaitState.Waiting:
                    continue;
                case UnlockWaitState.Gone:
                    cancellationToken.ThrowIfCancellationRequested();
                    return (UnlockHoldOutcome.StayedLocked, "nobody unlocked the vault in keypaste in time");
                default:
                    cancellationToken.ThrowIfCancellationRequested();
                    return (UnlockHoldOutcome.Unlocked, string.Empty);
            }
        }

        return (UnlockHoldOutcome.StayedLocked, "nobody unlocked the vault in keypaste in time");
    }
}
