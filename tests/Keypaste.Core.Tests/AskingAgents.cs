using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Tests;

/// <summary>Asks a handler as an agent on a connection that the system says nothing of, for a test about anything but who asks.</summary>
internal static class AskingAgents
{
    internal static ValueTask<CredentialReply> RequestAsync(this ApproverHandler handler, CredentialRequest request, string connection, CancellationToken cancellationToken) =>
        handler.RequestAsync(request, new AskingAgent(request.ClientLabel, connection), cancellationToken);

    internal static ValueTask<SetReply> RequestSetAsync(this ApproverHandler handler, SetRequest request, string connection, CancellationToken cancellationToken) =>
        handler.RequestSetAsync(request, new AskingAgent(request.ClientLabel, connection), cancellationToken);

    internal static ValueTask<NamesReply> ListAsync(this ApproverHandler handler, NamesRequest request, string connection, CancellationToken cancellationToken) =>
        handler.ListAsync(request, new AskingAgent(request.ClientLabel, connection), cancellationToken);

    internal static ValueTask<FindReply> FindAsync(this ApproverHandler handler, FindRequest request, string connection, CancellationToken cancellationToken) =>
        handler.FindAsync(request, new AskingAgent(request.ClientLabel, connection), cancellationToken);

    internal static bool TryAccess(this ApproverHandler handler, string? label, IReadOnlyList<string> line, [NotNullWhen(true)] out AgentAccess? access, [NotNullWhen(false)] out CredentialReply? refusal) =>
        handler.TryAccess(new AskingAgent(label, "conn-1"), line, out access, out refusal);
}
