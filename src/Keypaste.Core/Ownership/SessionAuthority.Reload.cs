using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// While another program's save waits to be reloaded, a request waits in the line a locked vault's requests wait in, and is then
// judged against the reloaded vault as if it had just come.
public sealed partial class SessionAuthority
{
    private const string _terminalRequester = "terminal";

    // The open copy the last merge with another program's save was refused for, so a wait for its reload that runs out can say so.
    private volatile Vault? _unmerged;

    /// <summary>The line requests wait in while the vault waits to be reloaded; an owner shares the one its locked vaults' requests wait in.</summary>
    public WaitingToUnlock Line { get; init; }

    /// <summary>Who waits for a reload: the kind and the name its place in the line is counted under.</summary>
    private readonly record struct Requester(UnlockWaitKind Kind, string Name)
    {
        internal static Requester Terminal => new(UnlockWaitKind.Terminal, _terminalRequester);

        internal static Requester Agent(string? label, string? name) => new(UnlockWaitKind.Agent, ConnectedClient.Named(label, name));
    }

    /// <summary>
    /// Judges a request once no other program's save waits to be reloaded, and again after a reload that came while it was judged.
    /// </summary>
    /// <param name="requester">Who asked.</param>
    /// <param name="lifetime">The unlock it was admitted to.</param>
    /// <param name="refused">The refusal of a request whose wait ended without a reload.</param>
    /// <param name="outdated">Whether a judgement refused the request, unrecorded, because the open copy differs from its file.</param>
    /// <param name="judge">Judges it from the start, reading the rules, the names and the vault as they are then.</param>
    /// <param name="cancellationToken">Cancelled when nobody waits for the answer.</param>
    /// <param name="source">What reads the vault the request is about, or null for this owner's.</param>
    /// <remarks>
    /// Nothing read or decided before the reload is kept, so an Always allow releases nothing from the copy it replaced. A person who
    /// was asked was shown that copy, so a request that reached one is not judged twice. Every wait of one request shares one
    /// <see cref="WaitingToUnlock.Expiry"/>, so a file saved again and again holds nothing longer.
    /// </remarks>
    private async ValueTask<T> JudgedAsync<T>(
        Requester requester,
        SessionLifetime lifetime,
        Func<AuditMethod, string, T> refused,
        Func<T, bool> outdated,
        Func<ValueTask<T>> judge,
        CancellationToken cancellationToken,
        Func<Vault?>? source = null)
    {
        var until = _clock.GetUtcNow() + WaitingToUnlock.Expiry;
        var told = LinePlaces.Told;

        while (true)
        {
            var read = source ?? (() => _environments?.VaultFor(lifetime));

            if (await HoldAsync(requester, lifetime, read, until, cancellationToken).ConfigureAwait(false) is { } ended)
            {
                return refused(ended.Method, ended.Reason);
            }

            var waiting = lifetime.Waiting;
            var asked = false;

            // The line of cards tells a request its place as it joins, so a place told means a person is being asked.
            LinePlaces.Told = place =>
            {
                asked = true;
                told?.Invoke(place);
            };

            T judged;

            try
            {
                judged = await judge().ConfigureAwait(false);
            }
            finally
            {
                LinePlaces.Told = told;
            }

            if (asked || !outdated(judged) || !lifetime.IsLive || (lifetime.TryCommitAfter(waiting) && AwaitsReload(read) != true))
            {
                return judged;
            }
        }
    }

    /// <summary>Holds a request in the line while the vault it is about waits to be reloaded; null once it may be judged, else how its wait ended.</summary>
    private async ValueTask<(AuditMethod Method, string Reason)?> HoldAsync(
        Requester requester, SessionLifetime lifetime, Func<Vault?> read, DateTimeOffset until, CancellationToken cancellationToken)
    {
        // With no log to record it in, the judgement refuses it at once.
        if (AwaitsReload(read) != true || !_recorder.Opens)
        {
            return null;
        }

        if (Line.TryAddForReload(requester.Kind, requester.Name, _vault, until, out var full) is not { Reload.Task: { } ended } held)
        {
            return (AuditMethod.Busy, full);
        }

        // Its peer then waits for it as for a card on screen, which is longer than this wait.
        LinePlaces.Told?.Invoke(0);
        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Ended);
        var end = UnlockWaitEnd.Withdrawn;

        try
        {
            while (!withdrawn.IsCancellationRequested && !ended.IsCompleted && AwaitsReload(read) != false)
            {
                await Task.WhenAny(ended, Task.Delay(UnlockHold.Poll, _clock, withdrawn.Token)).ConfigureAwait(false);
            }

            end = !lifetime.IsLive ? UnlockWaitEnd.Locked
                : withdrawn.IsCancellationRequested ? UnlockWaitEnd.Cancelled
                : UnlockWaitEnd.Reloaded;
        }
        finally
        {
            Line.EndForReload(held, end);
        }

        return await ended.ConfigureAwait(false) switch
        {
            UnlockWaitEnd.Reloaded => null,
            UnlockWaitEnd.Expired => (AuditMethod.VaultChanged, _unmerged is { } unmerged && ReferenceEquals(read(), unmerged)
                ? "another program saved the vault, keypaste could not merge that save, and nobody reloaded it in time"
                : "another program saved the vault, and nobody reloaded it in keypaste in time"),
            UnlockWaitEnd.Locked => (AuditMethod.VaultLocked, lifetime.EndedByQuit || Line.IsClosing
                ? "keypaste closed before the vault was reloaded"
                : "the vault was locked before it was reloaded"),
            _ => (AuditMethod.Cancelled, "the request was withdrawn before the vault was reloaded"),
        };
    }

    /// <summary>Whether another program's save to a vault's file waits to be reloaded; false with no vault open, null when it cannot be told.</summary>
    private static bool? AwaitsReload(Func<Vault?> read)
    {
        try
        {
            return read() is { } vault ? vault.AwaitsReload() : false;
        }
        catch (ObjectDisposedException)
        {
            // The copy was replaced or locked away between handing it over and reading it.
            return null;
        }
    }

    /// <summary>What reads the vault a folder's file names its project in, which may be another unlocked here; null for this owner's.</summary>
    private Func<Vault?>? SourceOf(byte[]? sealedFile, SessionLifetime admitted) =>
        sealedFile is not null
        && _environments is { Folders: { } folders } environments
        && environments.VaultFor(admitted) is { } asked
        && Projects.SealedEnvFile.TryRead(sealedFile, out var file, out _) == Projects.SealedEnvFileRead.Read
        && Holders(environments, admitted, asked, folders, file!.ProjectId) is [var holder]
            ? holder.Read
            : null;

    /// <summary>A browser's request that waits for a reload: what it does, the pairing it names, the page it is for and the item it names, or empty.</summary>
    private sealed record BrowserWait(BrowserAct Act, string? Pairing, string? Url, string Uuid = "");

    /// <summary>What a write from a page does, as its line names it.</summary>
    private static BrowserAct ActOf(BrowserWrite write) => write switch
    {
        BrowserWrite.Update => BrowserAct.Update,
        BrowserWrite.Draft => BrowserAct.Draft,
        BrowserWrite.Discard => BrowserAct.Discard,
        BrowserWrite.Undo => BrowserAct.Undo,
        _ => BrowserAct.Save,
    };

    /// <summary>Records a browser's request whose wait for a reload ended without one, naming the page it was for.</summary>
    private void RecordUnreloaded(BrowserIdentity browser, BrowserWait wait, AuditMethod method, string reason, SessionLifetime lifetime)
    {
        var said = wait.Url is { } url && LoginLookup.TryRead(url, null, httpAuthentication: false, out var lookup, out _) ? $"{reason}, on {lookup.Page}" : reason;
        _recorder.Recorded(RequestRecords.Browser(browser, wait.Pairing, wait.Act, AuditDecision.Denied, method, said, lifetime.Id, _vault.Key));
    }
}
