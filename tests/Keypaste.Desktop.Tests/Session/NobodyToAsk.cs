using Keypaste.Core.Approval;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>A channel with nobody behind it, for tests about serving the vault rather than asking a person.</summary>
internal sealed class NobodyToAsk : IApprovalChannel
{
    public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new CardAnswer(ApprovalAnswer.NoChannel));
}
