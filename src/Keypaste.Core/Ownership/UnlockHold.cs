namespace Keypaste.Core.Ownership;

/// <summary>What came of waiting for a locked vault's unlock.</summary>
public enum UnlockHoldOutcome
{
    /// <summary>No app listens locked on the vault, so the requester is refused as with no app open; the refusal says why nothing was started, when keypaste was uninstalled.</summary>
    NoApp = 0,

    /// <summary>The vault was unlocked while the request waited, or the app stopped listening, so the requester takes its normal path.</summary>
    Unlocked = 1,

    /// <summary>The app recorded the refusal of a held request, including an agent's cancellation.</summary>
    StayedLocked = 2,

    /// <summary>The app held nothing, as when its list is full: nothing was recorded there, and the requester is refused and told to ask again once it is unlocked.</summary>
    Refused = 3,

    /// <summary>keypaste was closed, and the app started for the request failed to start or to listen for the vault in time: the requester is refused with the reason, as with no app (S-0008c).</summary>
    StartFailed = 4,

    /// <summary>The app reported that it could not record the refusal of an agent's wait.</summary>
    Unrecorded = 5,

    /// <summary>The app is still writing the refusal. It retains the request and the bridge denies without claiming a result.</summary>
    Recording = 6,

    /// <summary>An app is there and the requester could not reach it: nothing was asked or started, and whether it has the vault open is unknown.</summary>
    OutOfReach = 7,
}

/// <summary>
/// The requester's side of Waiting to unlock (S-0008b): puts the request on the locked vault's unlock screen and asks every quarter
/// second how it stands, for up to <see cref="WaitingToUnlock.Expiry"/>, so an agent's bridge, <c>keypaste run</c> and the shell hook
/// go on once the person unlocks instead of refusing at once.
/// </summary>
/// <remarks>
/// It never opens the vault or reads a password (SECURITY.md law 11), and every way it can fail ends as no app or as staying locked,
/// both refusals (law 7). An agent cancelling a held request asks the app to end it and confirm its record.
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
    public static Task<(UnlockHoldOutcome Outcome, string Refusal)> WaitAsync(
        string name,
        UnlockWaitKind kind,
        string requester,
        string asked,
        TimeProvider clock,
        Action? held,
        ClosedAppStart? closed,
        CancellationToken cancellationToken) =>
        WaitCoreAsync(name, kind, requester, asked, clock, held, closed, confirmWithdrawal: false, cancellationToken);

    /// <summary>Waits for an agent and confirms whether the app recorded a cancellation before the bridge answers.</summary>
    /// <param name="name">The vault's locked endpoint.</param>
    /// <param name="requester">The name the agent supplied.</param>
    /// <param name="asked">A short description of the request.</param>
    /// <param name="clock">The clock for polls and the outer bound.</param>
    /// <param name="closed">Starts the installed app if none listens, or null.</param>
    /// <param name="cancellationToken">Withdraws the call, including any held wait.</param>
    /// <param name="withdrawal">How long a withdrawn call waits for the app to say what became of its request, or null for <see cref="LockedAppEndpoint.WithdrawalBound"/>.</param>
    /// <returns>The outcome, including the app's confirmation for a withdrawn wait.</returns>
    /// <exception cref="OperationCanceledException">The request was cancelled without an answer from the app.</exception>
    public static Task<(UnlockHoldOutcome Outcome, string Refusal)> WaitForAgentAsync(
        string name, string requester, string asked, TimeProvider clock, ClosedAppStart? closed, CancellationToken cancellationToken, TimeSpan? withdrawal = null) =>
        WaitCoreAsync(name, UnlockWaitKind.Agent, requester, asked, clock, null, closed, confirmWithdrawal: true, cancellationToken, withdrawal);

    private static async Task<(UnlockHoldOutcome Outcome, string Refusal)> WaitCoreAsync(
        string name, UnlockWaitKind kind, string requester, string asked, TimeProvider clock, Action? held,
        ClosedAppStart? closed, bool confirmWithdrawal, CancellationToken cancellationToken, TimeSpan? withdrawal = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(clock);

        cancellationToken.ThrowIfCancellationRequested();
        var reference = confirmWithdrawal ? AgentWaitReceipts.NewReference() : null;
        var sent = false;
        var outOfReach = false;
        Task<(string? Token, string Refusal, string? Receipts)> AskAsync() =>
            LockedAppEndpoint.WaitAsync(name, kind, requester, asked, reference, cancellationToken, confirmWithdrawal ? () => sent = true : null, outOfReach: () => outOfReach = true);

        var (token, refusal, receipts) = await AskAsync().ConfigureAwait(false);

        if (!sent && !outOfReach && token is null && refusal.Length == 0 && closed is not null && !cancellationToken.IsCancellationRequested)
        {
            var (started, reason) = await closed.App.StartAsync([name], $"{kind}:{name}", closed.Vault, cancellationToken).ConfigureAwait(false);

            switch (started)
            {
                case ClosedAppOutcome.Failed:
                    return (UnlockHoldOutcome.StartFailed, reason);
                case ClosedAppOutcome.NotStarted when reason.Length > 0:
                    return (UnlockHoldOutcome.NoApp, reason);
                case ClosedAppOutcome.Appeared:
                    (token, refusal, receipts) = await AskAsync().ConfigureAwait(false);
                    break;
            }
        }

        if (outOfReach && token is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (UnlockHoldOutcome.OutOfReach, string.Empty);
        }

        // A wait that reached the app may already have been withdrawn. Never start or send it a second time.
        if (sent && reference is not null && token is null && refusal.Length == 0)
        {
            return await WithdrawAsync(name, reference, null, byReference: true, withdrawal, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (token is null)
            {
                return refusal.Length > 0 ? (UnlockHoldOutcome.Refused, refusal) : (UnlockHoldOutcome.NoApp, string.Empty);
            }

            held?.Invoke();
            return await PollAsync(name, token, receipts, confirmWithdrawal, clock, withdrawal, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (reference is not null && token is not null && cancellationToken.IsCancellationRequested)
        {
            return await WithdrawAsync(name, token, receipts, byReference: false, withdrawal, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<(UnlockHoldOutcome Outcome, string Refusal)> WithdrawAsync(
        string name, string id, string? receipts, bool byReference, TimeSpan? withdrawal, CancellationToken cancellationToken)
    {
        var (recorded, pending) = await LockedAppEndpoint.CancelAgentAsync(name, id, receipts, byReference, withdrawal).ConfigureAwait(false);
        if (recorded is not null)
        {
            return recorded.Value
                ? (UnlockHoldOutcome.StayedLocked, "the request ended before the vault was unlocked")
                : (UnlockHoldOutcome.Unrecorded, "the app could not record the refusal");
        }

        if (pending)
        {
            return (UnlockHoldOutcome.Recording, "the app has not finished recording the refusal");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return (UnlockHoldOutcome.NoApp, string.Empty);
    }

    private static async Task<(UnlockHoldOutcome Outcome, string Refusal)> PollAsync(string name, string token, string? receipts, bool confirmWithdrawal, TimeProvider clock, TimeSpan? withdrawal, CancellationToken cancellationToken)
    {
        // The app's own expiry decides; this bound only keeps a requester from waiting on an app whose clock stopped.
        var deadline = clock.GetUtcNow() + WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld;

        var unanswered = 0;

        while (clock.GetUtcNow() < deadline)
        {
            await Task.Delay(Poll, clock, cancellationToken).ConfigureAwait(false);

            var (state, recorded) = await LockedAppEndpoint.StateAsync(name, token, receipts, cancellationToken).ConfigureAwait(false);
            switch (state)
            {
                case UnlockWaitState.Waiting:
                    unanswered = 0;
                    continue;
                case UnlockWaitState.Gone:
                    // The bridge may learn of cancellation after this status reaches it.
                    if (confirmWithdrawal && recorded is false)
                    {
                        return (UnlockHoldOutcome.Unrecorded, "the app could not record the refusal");
                    }

                    if (!confirmWithdrawal || recorded is null)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (receipts is not null)
                        {
                            // A stopped listener can release the wait while its vault's owner is already accepting requests.
                            return (Ipc.ApproverEndpoint.MayListen(name) ? UnlockHoldOutcome.NoApp : UnlockHoldOutcome.Unlocked, string.Empty);
                        }
                    }

                    return (UnlockHoldOutcome.StayedLocked, "nobody unlocked the vault in keypaste in time");
                case UnlockWaitState.Unlocked:
                    cancellationToken.ThrowIfCancellationRequested();
                    return (UnlockHoldOutcome.Unlocked, string.Empty);
                default:
                    cancellationToken.ThrowIfCancellationRequested();

                    // An unlock stops the app listening; a check merely unanswered leaves its request held, which then records its own end (law 3).
                    if (!Ipc.ApproverEndpoint.MayListen(receipts ?? name) || ++unanswered >= MostUnanswered)
                    {
                        return (UnlockHoldOutcome.Unlocked, string.Empty);
                    }

                    continue;
            }
        }

        // The bridge's clock cannot confirm an append on the app's clock.
        return confirmWithdrawal
            ? await WithdrawAsync(name, token, receipts, byReference: false, withdrawal, CancellationToken.None).ConfigureAwait(false)
            : (UnlockHoldOutcome.StayedLocked, "nobody unlocked the vault in keypaste in time");
    }
}
