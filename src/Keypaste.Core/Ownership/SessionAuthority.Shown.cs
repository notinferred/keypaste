using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// Which items of a search's reply the agent was given, told by a bridge that searched several vaults at once.
public sealed partial class SessionAuthority
{
    private readonly SentSearches _sent = new();

    /// <inheritdoc/>
    /// <remarks>Its line carries the search's request ID, and the items by the UUIDs this owner keeps for the handles it sent. A refusal is a line of its own.</remarks>
    public ValueTask<ShownReply> ShownAsync(ShownRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        ValueTask<ShownReply> Refused(AuditMethod method, string reason, string? session = null)
        {
            var client = _attached.TryGetValue(connectionId, out var attachment) && attachment.Client is { } attached
                ? AuditClient.Of(AuditActor.Agent, attached.Name, attached.Version, attached.Label)
                : AuditClient.UnnamedAgent;

            _recorder.Recorded(RequestRecords.Finding(client, new AccessQuery(), AuditDecision.Denied, method, reason, [], session, VaultNamed(request.Vault)));
            return ValueTask.FromResult(new ShownReply(false, reason));
        }

        if (!TryAdmit(request.Vault, request.Session, connectionId, out _, out var refusal))
        {
            return Refused(refusal.Method, refusal.Reason);
        }

        if (!_sent.TryTake(request.Request, request.Session, PipeCaller.Current?.Pid, out var search))
        {
            return Refused(AuditMethod.InvalidRequest, "the bridge named a search this vault's owner is not waiting to hear about", request.Session);
        }

        if (!request.Handles.All(search.Items.ContainsKey))
        {
            return Refused(AuditMethod.InvalidRequest, "the bridge said its answer names an item that search did not send it", request.Session);
        }

        var record = RequestRecords.Answered(search.Line, [.. request.Handles.Select(handle => search.Items[handle]).Distinct(StringComparer.Ordinal)]);
        return ValueTask.FromResult(_recorder.Recorded(record) ? new ShownReply(true, string.Empty) : new ShownReply(false, "the audit log could not be written"));
    }

    /// <summary>Keeps a recorded search until its bridge says which of the items its answer names.</summary>
    private void Await(FindReply reply, AuditRecord line)
    {
        if (reply is not { Recorded: true, Request: { } request, Found.Count: > 0 })
        {
            return;
        }

        var items = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var name in reply.Found.SelectMany(item => item.SentLinks.Select(link => link.Name).Prepend(item.Entry.Listing.Name)))
        {
            if (name.Uuid is { } uuid)
            {
                items[EntryHandle.For(name)] = uuid;
            }
        }

        _sent.Add(new SentSearch(request, reply.Session, PipeCaller.Current?.Pid, line, items));
    }
}
