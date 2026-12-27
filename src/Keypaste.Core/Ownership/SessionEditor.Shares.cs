using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// A terminal's share and share revoke: asked as an edit is, then made on the share service, saving the vault's record through the owner's save.
public sealed partial class SessionEditor
{
    /// <summary>Decides a terminal's <c>share &lt;item&gt;</c> or <c>share revoke &lt;id&gt;</c>: checks it, asks the person, records it, then asks the share service and saves.</summary>
    /// <param name="request">The share or revoke, already admitted to <paramref name="lifetime"/>.</param>
    /// <param name="lifetime">The unlock it was asked under.</param>
    /// <param name="shares">Makes the share service that saves through the save it is given.</param>
    /// <param name="record">Writes the line of a request about to be made, answering whether it was written.</param>
    /// <param name="waiting">The lifetime's <see cref="SessionLifetime.Waiting"/> as the request began.</param>
    /// <param name="terminal">Cancelled once the terminal stops waiting, and by nothing else, so a link made as the vault is reloaded still reaches it.</param>
    /// <param name="cancellationToken">Withdraws the question when the terminal stops waiting, the vault is locked or it is reloaded.</param>
    /// <returns>What became of it, and whether its line is already written; a link made carries its link and any generated passphrase back.</returns>
    /// <remarks>The line is written before the service is asked, so no link is made or ended without one; one the service did not make or end is answered as not made.</remarks>
    internal async ValueTask<EditReply> ShareAsync(
        EditRequest request,
        SessionLifetime lifetime,
        Func<Func<Action<Vault>, string?>, ShareService> shares,
        Func<EditReply, bool> record,
        CancellationToken waiting,
        CancellationToken terminal,
        CancellationToken cancellationToken)
    {
        var edit = request.Edit;

        if (!edit.TryValidate(out var invalid) || !edit.IsComplete)
        {
            return Refused(AuditMethod.InvalidRequest, invalid.Length > 0 ? invalid : "the request is missing a value it needs", EditRefusalKind.Invalid);
        }

        if (_unlockedFor(lifetime) is not { } vault)
        {
            return Refused(AuditMethod.VaultLocked, "the vault is locked");
        }

        // A link is ended whether or not the vault can forget it.
        if ((edit is RevokeShare ? Differing(vault) : Unsaveable(vault)) is { } unsaveable)
        {
            return unsaveable;
        }

        var asking = new Asking(this, edit, lifetime);
        var (allowed, method, why) = await ConfirmAsync(edit.Subject, asking.Prompt, "make the change in the keypaste app", cancellationToken).ConfigureAwait(false);

        if (!lifetime.IsLive || waiting.IsCancellationRequested)
        {
            return Withdrawn(lifetime);
        }

        if (!allowed)
        {
            return Refused(method, why);
        }

        if (asking.Told() is { } told)
        {
            return told;
        }

        if (!lifetime.TryCommitAfter(waiting))
        {
            return Withdrawn(lifetime);
        }

        if (!TerminalEdits.IsAsShown(vault, edit, asking.Scene, asking.Preview!))
        {
            return Refused(AuditMethod.VaultChanged, $"a person allowed it, and then: {TerminalEdits.ChangedWhileAsked}", EditRefusalKind.Conflict);
        }

        if (!record(new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it")))
        {
            return Refused(AuditMethod.Failed, LoggedWrite.Unrecorded);
        }

        // By their permanent IDs from here on, whatever is renamed meanwhile.
        var reply = edit is CreateShare create
            ? await CreateAsync(lifetime, shares, vault, create, asking.Preview!.Entry!, terminal).ConfigureAwait(false)
            : await RevokeAsync(ServiceFor(lifetime, shares), vault, new RevokeShare(asking.Preview!.Items[0])).ConfigureAwait(false);

        if (reply.Done is { } done)
        {
            _narrate?.Invoke($"{(done.Action == EditAction.CreateShare ? "made" : "ended")} share {done.Names[0]} for keypaste {edit.Verb}");
            _edited?.Invoke(done);
        }

        return reply;
    }

    /// <summary>Ends a link the app made whose reply never reached its terminal, so nobody holds a link nobody was handed.</summary>
    /// <param name="lifetime">The unlock the link was made under, or null once it ended.</param>
    /// <param name="shares">Makes the share service that saves through the save it is given.</param>
    /// <param name="id">The link's id.</param>
    /// <returns>Whether the link no longer opens.</returns>
    internal async Task<bool> EndUndeliveredAsync(SessionLifetime? lifetime, Func<Func<Action<Vault>, string?>, ShareService> shares, string id)
    {
        if (lifetime is null || _unlockedFor(lifetime) is not { } vault)
        {
            _narrate?.Invoke($"share {id}'s link never reached its terminal and stays open, since the vault was locked before it could be ended; end it in Security › Shared links");
            return false;
        }

        var ended = await ServiceFor(lifetime, shares).RevokeAsync(vault, id, CancellationToken.None).ConfigureAwait(false);
        _narrate?.Invoke(ended.Ok
            ? $"ended share {id}: its link never reached the terminal that asked for it"
            : $"share {id}'s link never reached its terminal and stays open, since it could not be ended ({ended.Message}); end it in Security › Shared links");
        return ended.Ok;
    }

    /// <summary>The share service for one unlock, saving through the owner's save.</summary>
    private ShareService ServiceFor(SessionLifetime lifetime, Func<Func<Action<Vault>, string?>, ShareService> shares) => shares(change =>
    {
        try
        {
            var saved = _write(lifetime, vault =>
            {
                change(vault);
                return true;
            });
            return saved.Holds ? null : saved.Reason;
        }
        catch (VaultException failed)
        {
            return failed.Message;
        }
    });

    private async Task<EditReply> RevokeAsync(ShareService service, Vault vault, RevokeShare revoke)
    {
        var outcome = await service.RevokeAsync(vault, revoke.Id, CancellationToken.None).ConfigureAwait(false);

        if (!outcome.Ok)
        {
            _narrate?.Invoke($"did not end share {revoke.Id}: {outcome.Message}");
            return Refused(AuditMethod.Failed, outcome.Failure == ShareFailure.None ? outcome.Message : $"{outcome.Message}; the link still opens");
        }

        var ended = outcome.Info!;

        return new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it, and the link no longer opens")
        {
            Done = new EditDone(EditAction.RevokeShare, EditOutcome.ShareRevoked, ended.What) { Names = [ended.Id] },
            Recorded = true,
        };
    }

    private async Task<EditReply> CreateAsync(
        SessionLifetime lifetime, Func<Func<Action<Vault>, string?>, ShareService> shares, Vault vault, CreateShare create, EntryName item, CancellationToken terminal)
    {
        using var passphrase = create.Seal switch
        {
            ShareSeal.Generated => ShareService.GeneratePassphrase(),
            ShareSeal.Typed => Buffered(create.Passphrase!),
            _ => null,
        };

        var service = ServiceFor(lifetime, shares);
        var outcome = await service.CreateAsync(vault, new ShareRequest(item, ShareContents.OfWord(create.Field), create.Ttl, create.Views, passphrase, create.Recipient), CancellationToken.None)
            .ConfigureAwait(false);

        if (!outcome.Ok)
        {
            _narrate?.Invoke($"did not make a share link: {outcome.Message}");

            // Needing an account is the terminal's to fix, as when the CLI makes the link itself.
            return Refused(AuditMethod.Failed, outcome.Message, outcome.Failure == ShareFailure.AccountRequired ? EditRefusalKind.Invalid : null);
        }

        var info = outcome.Info!;

        // A locked vault hands out nothing more, as the window neither shows nor copies a link made then.
        if (!lifetime.IsLive)
        {
            var opens = await service.WithdrawAsync(info.Id, outcome.RevokeToken!).ConfigureAwait(false);
            _narrate?.Invoke(opens is null
                ? $"ended share {info.Id}: the vault was locked before its link reached the terminal"
                : $"share {info.Id}'s link never reached its terminal and stays open, since it could not be ended ({opens}); end it in Security › Shared links");
            return Refused(AuditMethod.VaultLocked, opens is null
                ? "the vault was locked before the link reached the terminal, so the link was ended"
                : $"the vault was locked before the link reached the terminal, and the link could not be ended ({opens}); end it in Security › Shared links");
        }

        // A terminal that stopped waiting while the link was made would never be handed it, so it is ended rather than left open.
        if (terminal.IsCancellationRequested)
        {
            return Refused(AuditMethod.Cancelled, await EndUndeliveredAsync(lifetime, shares, info.Id).ConfigureAwait(false)
                ? "the terminal stopped waiting before the link reached it, so the link was ended"
                : "the terminal stopped waiting before the link reached it, and the link could not be ended; end it in Security › Shared links");
        }

        var generated = create.Seal == ShareSeal.Generated ? new string(passphrase!.Value) : null;

        return new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it, and the link was made")
        {
            Done = new EditDone(EditAction.CreateShare, EditOutcome.ShareCreated, info.What)
            {
                Names = [info.Id],
                Handover = new ShareHandover(outcome.Link!, generated, info.Expires, info.Item) { RevokeToken = outcome.RevokeToken },
            },
            Recorded = true,
        };
    }

    private static SecretBuffer Buffered(string text)
    {
        var buffer = new SecretBuffer();
        buffer.Append(text);
        return buffer;
    }

    /// <summary>Why the vault can't take a terminal's change now, before anyone is asked, or null when it can.</summary>
    private static EditReply? Unsaveable(Vault vault) => vault.WriteBlock is { } block ? Refused(AuditMethod.Failed, $"{VaultWriteBlocks.Why(block)}, so nothing was changed") : Differing(vault);

    private static EditReply? Differing(Vault vault) => vault.SaveState().Status switch
    {
        VaultSaveStatus.ChangedOnDisk => Refused(AuditMethod.VaultChanged, "another program changed the vault since it was opened here; reload it there first, then try again"),
        VaultSaveStatus.Unsaved => Refused(AuditMethod.VaultChanged, "the vault holds a change that is not saved yet; try again once it is"),
        VaultSaveStatus.Unreadable => Refused(AuditMethod.Failed, "the vault's file could not be read to compare"),
        _ => null,
    };
}
