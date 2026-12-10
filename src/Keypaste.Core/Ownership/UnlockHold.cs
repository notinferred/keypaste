namespace Keypaste.Core.Ownership;

/// <summary>What came of waiting for a locked vault's unlock.</summary>
public enum UnlockHoldOutcome
{
    /// <summary>No app listens locked on the vault, so the requester is refused as with no app open; the refusal says why nothing was started, when keypaste was uninstalled.</summary>
    NoApp = 0,

    /// <summary>The vault was unlocked while the request waited, or the app stopped listening, so the requester takes its normal path.</summary>
    Unlocked = 1,

    /// <summary>Nobody unlocked it in time, the person refused it, or keypaste locked: the app recorded the request's refusal, and the requester is told to ask again once it is unlocked.</summary>
    StayedLocked = 2,

    /// <summary>The app held nothing, as when its list is full: nothing was recorded there, and the requester is refused and told to ask again once it is unlocked.</summary>
    Refused = 3,

    /// <summary>keypaste was closed, and the app started for the request failed to start or to listen for the vault in time: the requester is refused with the reason, as with no app (S-0008c).</summary>
    StartFailed = 4,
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

    /// <summary>
    /// How many status checks in a row may go unanswered, while the endpoint is still there, before the app counts as having stopped
    /// listening: a busy or slowed app can cut one short at its one-second bound on a line, and three in a row is an app that answers nobody.
    /// </summary>
    internal const int MostUnanswered = 3;

    /// <summary>Waits for the vault the locked app on <paramref name="name"/> listens for to be unlocked.</summary>
    /// <param name="name">The vault's locked app endpoint, from <see cref="LockedAppEndpoint.NameFor"/>.</param>
    /// <param name="kind">Who asks: <see cref="UnlockWaitKind.Agent"/> or <see cref="UnlockWaitKind.Terminal"/>.</param>
    /// <param name="requester">Who asks, as it names itself.</param>
    /// <param name="asked">A short plain description of what it asked.</param>
    /// <param name="clock">The clock the requester's own polls and its outer bound run on.</param>
    /// <param name="held">Told once the app holds the request, before the wait begins, so a terminal can say it waits; or null.</param>
    /// <param name="closed">Starts the app installed with the requester at the request's vault when none listens, so the request waits on its unlock; or null to start nothing.</param>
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
        ClosedAppStart? closed,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(clock);

        var (token, refusal) = await LockedAppEndpoint.WaitAsync(name, kind, requester, asked, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (token is null && refusal.Length == 0 && closed is not null)
        {
            var (started, reason) = await closed.App.StartAsync([name], $"{kind}:{name}", closed.Vault, cancellationToken).ConfigureAwait(false);

            switch (started)
            {
                case ClosedAppOutcome.Failed:
                    return (UnlockHoldOutcome.StartFailed, reason);
                case ClosedAppOutcome.NotStarted when reason.Length > 0:
                    return (UnlockHoldOutcome.NoApp, reason);
                case ClosedAppOutcome.Appeared:
                    (token, refusal) = await LockedAppEndpoint.WaitAsync(name, kind, requester, asked, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    break;
            }
        }

        if (token is null)
        {
            return refusal.Length > 0 ? (UnlockHoldOutcome.Refused, refusal) : (UnlockHoldOutcome.NoApp, string.Empty);
        }

        held?.Invoke();

        // The app's own expiry decides; this bound only keeps a requester from waiting on an app whose clock stopped.
        var deadline = clock.GetUtcNow() + WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld;

        var unanswered = 0;

        while (clock.GetUtcNow() < deadline)
        {
            await Task.Delay(Poll, clock, cancellationToken).ConfigureAwait(false);

            switch (await LockedAppEndpoint.StateAsync(name, token, cancellationToken).ConfigureAwait(false))
            {
                case UnlockWaitState.Waiting:
                    unanswered = 0;
                    continue;
                case UnlockWaitState.Gone:
                    cancellationToken.ThrowIfCancellationRequested();
                    return (UnlockHoldOutcome.StayedLocked, "nobody unlocked the vault in keypaste in time");
                case UnlockWaitState.Unlocked:
                    cancellationToken.ThrowIfCancellationRequested();
                    return (UnlockHoldOutcome.Unlocked, string.Empty);
                default:
                    cancellationToken.ThrowIfCancellationRequested();

                    // An unlock stops the app listening; a check merely unanswered leaves its request held, which then records its own end (law 3).
                    if (!Ipc.ApproverEndpoint.MayListen(name) || ++unanswered >= MostUnanswered)
                    {
                        return (UnlockHoldOutcome.Unlocked, string.Empty);
                    }

                    continue;
            }
        }

        return (UnlockHoldOutcome.StayedLocked, "nobody unlocked the vault in keypaste in time");
    }
}
