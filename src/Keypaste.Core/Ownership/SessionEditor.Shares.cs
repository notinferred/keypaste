using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Ipc;
using Keypaste.Core.Sharing;

namespace Keypaste.Core.Ownership;

// A terminal's share revoke: asked as an edit is, then ended on the share service with the record this vault keeps, and forgotten through the owner's save.
public sealed partial class SessionEditor
{
    /// <summary>Decides a terminal's <c>share revoke &lt;id&gt;</c>: checks it, asks the person, records it, then ends the link and saves.</summary>
    /// <param name="request">The revoke, already admitted to <paramref name="lifetime"/>.</param>
    /// <param name="lifetime">The unlock it was asked under.</param>
    /// <param name="shares">Makes the share service that saves through the save it is given.</param>
    /// <param name="record">Writes the line of a revoke about to be made, answering whether it was written.</param>
    /// <param name="waiting">The lifetime's <see cref="SessionLifetime.Waiting"/> as the request began.</param>
    /// <param name="cancellationToken">Withdraws the question when the terminal stops waiting, the vault is locked or it is reloaded.</param>
    /// <returns>What became of it, and whether its line is already written.</returns>
    /// <remarks>The line is written before the service is asked, so a link is never ended without one; a link the service did not end is answered as not made.</remarks>
    internal async ValueTask<EditReply> RevokeShareAsync(
        EditRequest request,
        SessionLifetime lifetime,
        Func<Func<Action, string?>, ShareService> shares,
        Func<EditReply, bool> record,
        CancellationToken waiting,
        CancellationToken cancellationToken)
    {
        var revoke = (RevokeShare)request.Edit;

        if (!revoke.TryValidate(out var invalid))
        {
            return Refused(AuditMethod.InvalidRequest, invalid, EditRefusalKind.Invalid);
        }

        if (_unlockedFor(lifetime) is not { } vault)
        {
            return Refused(AuditMethod.VaultLocked, "the vault is locked");
        }

        if (Unsaveable(vault) is { } unsaveable)
        {
            return unsaveable;
        }

        var check = TerminalEdits.Check(vault, revoke, new EditScene(_clock.GetUtcNow()));

        if (check.Refusal is { } refusal)
        {
            return Refused(AuditMethod.InvalidRequest, Said(refusal), refusal.Kind);
        }

        var (allowed, method, why) = await ConfirmAsync(TerminalEditPrompt.For(revoke, check.Preview!), cancellationToken).ConfigureAwait(false);

        if (!lifetime.IsLive || waiting.IsCancellationRequested)
        {
            return Withdrawn(lifetime);
        }

        if (!allowed)
        {
            return Refused(method, why);
        }

        if (!lifetime.TryCommitAfter(waiting))
        {
            return Withdrawn(lifetime);
        }

        if (!record(new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it")))
        {
            return Refused(AuditMethod.Failed, LoggedWrite.Unrecorded);
        }

        var service = shares(change =>
        {
            try
            {
                var saved = _write(lifetime, _ =>
                {
                    change();
                    return true;
                });
                return saved.Holds ? null : saved.Reason;
            }
            catch (VaultException failed)
            {
                return failed.Message;
            }
        });

        var outcome = await service.RevokeAsync(vault, revoke.Id, CancellationToken.None).ConfigureAwait(false);

        if (!outcome.Ok)
        {
            _narrate?.Invoke($"did not end share {revoke.Id}: {outcome.Message}");
            return Refused(AuditMethod.Failed, outcome.Failure == ShareFailure.None ? outcome.Message : $"{outcome.Message}; the link still opens");
        }

        var ended = outcome.Info!;
        _narrate?.Invoke($"ended share {ended.Id} for keypaste {revoke.Verb}");

        var done = new EditDone(EditAction.RevokeShare, EditOutcome.ShareRevoked, ended.What) { Names = [ended.Id] };
        _edited?.Invoke(done);

        return new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it, and the link no longer opens") { Done = done, Recorded = true };
    }

    /// <summary>Why the vault can't take a terminal's change now, before anyone is asked, or null when it can.</summary>
    private static EditReply? Unsaveable(Vault vault) => vault.SaveState().Status switch
    {
        VaultSaveStatus.ChangedOnDisk => Refused(AuditMethod.VaultChanged, "another program changed the vault since it was opened here; reload it there first, then try again"),
        VaultSaveStatus.Unsaved => Refused(AuditMethod.VaultChanged, "the vault holds a change that is not saved yet; try again once it is"),
        VaultSaveStatus.Unreadable => Refused(AuditMethod.Failed, "the vault's file could not be read to compare"),
        _ => null,
    };
}
