using Keypaste.Core.Ownership;
using Keypaste.Mcp.Tools;

namespace Keypaste.Mcp;

/// <summary>Shows a locked vault that the agent asked for names while another vault answered.</summary>
internal static class LockedApp
{
    /// <summary>Withdraws only locked notices. Each open vault keeps its actual answer for the audit.</summary>
    internal static async Task<VaultAnswer[]> TellAsync(VaultAnswer[] answers, CancellationToken cancellationToken, CancellationToken inputEnded)
    {
        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, inputEnded);

        Task<LockedAppEndpoint.LookupNotice?> NotifyAsync(VaultAnswer answer)
        {
            if (!answer.Listing.LockedInApp || answer.Route.Vault is not { } vault || answer.Route.Names is not ApproverEntryNameSource)
            {
                return Task.FromResult<LockedAppEndpoint.LookupNotice?>(null);
            }

            var client = answer.Route.Connection.Client;
            return LockedAppEndpoint.NotifyLookupAsync(vault.LockedAppName, client?.Label ?? client?.Name ?? "an agent", withdrawn.Token, answer.Route.Connection.CountedAs);
        }

        // A cancellation during the last delivery also withdraws notices already delivered to other vaults.
        var notices = await Task.WhenAll(answers.Select(NotifyAsync)).ConfigureAwait(false);
        return withdrawn.IsCancellationRequested
            ? await Task.WhenAll(answers.Select((answer, index) => WithdrawAsync(answer, notices[index]))).ConfigureAwait(false)
            : answers;
    }

    private static async Task<VaultAnswer> WithdrawAsync(VaultAnswer answer, LockedAppEndpoint.LookupNotice? notice)
    {
        if (!answer.Listing.LockedInApp)
        {
            return answer;
        }

        var (recorded, pending) = notice is null ? default : await notice.CancelAsync(answer.Route.Connection.WithdrawalBound).ConfigureAwait(false);
        var listing = pending
            ? new EntryNameListing(VaultAvailability.Failed, [], ToolText.AuditPending, true) { Recording = true }
            : recorded is false
                ? new EntryNameListing(VaultAvailability.Unrecorded, [], ToolText.AuditUnavailable, true)
                : new EntryNameListing(VaultAvailability.Cancelled, [], ToolText.Cancelled, true) { Recorded = recorded is true || answer.Listing.Recorded };
        return answer with { Listing = listing };
    }
}
