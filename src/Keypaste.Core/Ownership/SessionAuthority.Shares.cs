using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Ipc;
using Keypaste.Core.Sharing;

namespace Keypaste.Core.Ownership;

// A terminal's share and share revoke: made and ended on the share service by the app holding the vault, with the record the vault keeps.
public sealed partial class SessionAuthority
{
    /// <summary>What a terminal's share revoke is told when this owner was given no share service.</summary>
    internal const string TakesNoShareRevokes = "this keypaste process does not make or end share links for a terminal";

    /// <summary>Makes the share service a terminal's share and share revoke go through, which saves through the save it is given; null when this owner ends none.</summary>
    public Func<Func<Action, string?>, ShareService>? Shares { get; init; }

    /// <summary>Completes once the last link ended for want of a terminal to hand it to is ended or left; for a test to wait on.</summary>
    internal Task Ending { get; private set; } = Task.CompletedTask;

    /// <inheritdoc/>
    /// <remarks>
    /// A share link made for a terminal that went before its reply was written would stay open with nobody holding it, so it is
    /// recorded as undelivered and ended, as the app ends one made while the terminal stopped waiting. Any other reply hands
    /// over nothing that outlives it.
    /// </remarks>
    public void Undelivered(string connectionId, ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply)
    {
        if (_editor is null
            || Shares is not { } shares
            || !ApproverProtocol.TryDecode(request, out EditRequest? asked)
            || asked.Edit is not CreateShare
            || !ApproverProtocol.TryDecode(reply, out EditReply? answered)
            || answered.Done is not { Handover: not null, Names: [var id, ..] })
        {
            return;
        }

        // Recorded whatever happens next: a lock or a shutdown during the delivery leaves the link open, which the line and the narration say.
        var client = AuditClient.Of($"keypaste {asked.Edit.Verb}", CoreInfo.Version, null);
        _recorder.Recorded(RequestRecords.Edit(client, asked.Edit, AuditDecision.Denied, AuditMethod.Undeliverable, asked.Session, VaultNamed(asked.Vault), created: false));
        Ending = _editor.EndUndeliveredAsync(Live(), shares, id);
    }

    /// <summary>The terminal edits this owner takes, by wire word: none without an editor, and no link made or ended without <see cref="Shares"/>.</summary>
    private IReadOnlyList<string>? TakenEdits() => _editor is null
        ? []
        : [.. ApproverProtocol.EditWords.Where(word => Shares is not null || word is not ("share-create" or "share-revoke"))];
}
