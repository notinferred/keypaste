using System.Collections.Concurrent;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Online;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

// A terminal's share and share revoke: made and ended on the share service by the app holding the vault, with the record the vault keeps.
public sealed partial class SessionAuthority
{
    /// <summary>What a terminal's share revoke is told when this owner was given no share service.</summary>
    internal const string TakesNoShareRevokes = "this keypaste process does not make or end share links for a terminal";

    /// <summary>Makes the share service a terminal's share and share revoke go through, which saves through the save it is given; null when this owner ends none.</summary>
    public Func<Func<Action<Vault>, string?>, ShareService>? Shares { get; init; }

    /// <summary>How long a terminal that asked for a receipt has to send it once its link's reply is written, before the link is ended.</summary>
    internal static readonly TimeSpan ReceiptWait = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, PendingReceipt> _receipts = new(StringComparer.Ordinal);

    /// <summary>Completes once the last link ended for want of a terminal to hand it to is ended or left; for a test to wait on.</summary>
    internal Task Ending { get; private set; } = Task.CompletedTask;

    /// <summary>How many links wait for their terminal's receipt.</summary>
    internal int PendingReceipts => _receipts.Count;

    /// <inheritdoc/>
    /// <remarks>
    /// Taken only on the connection the link was handed over on, and only for that link. Not admitted again: the connection and
    /// the link's id already prove the terminal is the one handed the link, and a lock between the Allow and the receipt must
    /// not end a link the terminal holds.
    /// </remarks>
    public ValueTask<ShareReceivedReply> ShareReceivedAsync(ShareReceivedRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        PendingReceipt? pending = null;
        var taken = _receipts.TryGetValue(connectionId, out pending)
            && string.Equals(pending.Id, request.Id, StringComparison.Ordinal)
            && _receipts.TryRemove(new KeyValuePair<string, PendingReceipt>(connectionId, pending));

        if (taken)
        {
            pending!.Timer.Dispose();
        }

        return ValueTask.FromResult(new ShareReceivedReply(taken));
    }

    /// <summary>
    /// Waits for the receipt of a link a reply hands a terminal that said it sends one: none by <see cref="ReceiptWait"/>, or the
    /// connection ending first, ends the link as undelivered. A terminal older than receipts asks for none, and its link counts
    /// as received once the reply is written.
    /// </summary>
    private void AwaitReceipt(string connectionId, EditRequest request, EditReply reply)
    {
        if (request.Edit is not CreateShare { Receipt: true } || reply.Done is not { Handover: not null, Names: [var id, ..] })
        {
            return;
        }

        // A link still waiting on this connection was never confirmed before the next one came, so it is ended as unreceived.
        if (_receipts.TryGetValue(connectionId, out var earlier))
        {
            Unreceived(connectionId, earlier.Id);
        }

        var timer = _clock.CreateTimer(_ => Unreceived(connectionId, id), null, ReceiptWait, Timeout.InfiniteTimeSpan);
        _receipts[connectionId] = new PendingReceipt(request, id, timer);
    }

    /// <summary>Ends the link a connection's receipt never came for.</summary>
    private void Unreceived(string connectionId, string id)
    {
        if (_receipts.TryGetValue(connectionId, out var pending)
            && string.Equals(pending.Id, id, StringComparison.Ordinal)
            && _receipts.TryRemove(new KeyValuePair<string, PendingReceipt>(connectionId, pending)))
        {
            pending.Timer.Dispose();
            EndUnhanded(pending.Asked, id);
        }
    }

    /// <summary>A link handed over on a connection, waiting for its terminal's receipt.</summary>
    private sealed record PendingReceipt(EditRequest Asked, string Id, ITimer Timer);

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

        // A reply that never left takes its wait for a receipt with it.
        if (_receipts.TryRemove(connectionId, out var pending))
        {
            pending.Timer.Dispose();
        }

        EndUnhanded(asked, id);
    }

    /// <summary>Records a link no terminal received as undeliverable and ends it, or says it stays open once the vault is locked.</summary>
    private void EndUnhanded(EditRequest asked, string id)
    {
        if (_editor is null || Shares is not { } shares)
        {
            return;
        }

        // Recorded whatever happens next: a lock or a shutdown during the delivery leaves the link open, which the line and the narration say.
        var client = AuditClient.Of(AuditActor.Terminal, $"keypaste {asked.Edit.Verb}", CoreInfo.Version, null);
        _recorder.Recorded(RequestRecords.Edit(client, asked.Edit, AuditDecision.Denied, AuditMethod.Undeliverable, asked.Session, VaultNamed(asked.Vault), created: false));
        Ending = _editor.EndUndeliveredAsync(Live(), shares, id);
    }

    /// <summary>The terminal edits this owner takes, by wire word: none without an editor, and no link made or ended without <see cref="Shares"/>.</summary>
    private IReadOnlyList<string>? TakenEdits() => _editor is null
        ? []
        : [.. ApproverWire.EditWords.Where(word => Shares is not null || word is not ("share-create" or "share-revoke"))];
}
