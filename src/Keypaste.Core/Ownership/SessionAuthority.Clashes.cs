using System.Globalization;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;

namespace Keypaste.Core.Ownership;

// A run whose set has a variable on two items with different values: the person picks which one answers, and the pick is kept.
public sealed partial class SessionAuthority
{
    /// <summary>
    /// Asks the person, for each variable a set has on two items with different values, which item answers for it in that stage, one
    /// at a time, each pick kept in the project's record and its line written first. Only the person picks: the requester waits.
    /// </summary>
    /// <param name="clashes">What the set has on more than one item.</param>
    /// <param name="requester">An agent's run, a run, or the hook.</param>
    /// <param name="identity">Who the requester line names.</param>
    /// <param name="reason">The agent's words for its run, or empty.</param>
    /// <param name="command">The run's command, or empty.</param>
    /// <param name="cooldownKey">What a refusal holds back for a minute.</param>
    /// <param name="asker">The agent whose run waits its turn, or null.</param>
    /// <param name="client">Who a line names as asking.</param>
    /// <param name="lifetime">The unlock asked under.</param>
    /// <param name="vault">The vault the set comes from.</param>
    /// <param name="writes">Whether that vault is this owner's, so a pick may be kept in it.</param>
    /// <param name="cancellationToken">Withdraws the questions.</param>
    /// <returns>Null once every pick is kept; otherwise how and why the set is refused.</returns>
    private async ValueTask<(AuditMethod Method, string Reason)?> AskClashesAsync(
        IReadOnlyList<EnvClash> clashes,
        ValueRequester requester,
        RequesterIdentity identity,
        string reason,
        string command,
        string cooldownKey,
        string? asker,
        AuditClient client,
        SessionLifetime lifetime,
        Vault vault,
        bool writes,
        CancellationToken cancellationToken)
    {
        if (_values is not { } values)
        {
            return (AuditMethod.NoSession, _noValues);
        }

        var named = string.Join(", ", clashes.Select(clash => clash.Key).Distinct(StringComparer.Ordinal));

        if (!writes)
        {
            return (AuditMethod.InvalidRequest, $"{named} {EnvResolution.OnSeveralItems} with different values in a vault another keypaste holds; pick one there");
        }

        if (vault.WriteBlock is { } block)
        {
            return (AuditMethod.Failed, $"{named} {EnvResolution.OnSeveralItems} with different values, and no pick can be kept: {VaultWriteBlocks.Why(block)}");
        }

        if (clashes.Count > SessionValues.MaximumAskedPerRequest)
        {
            return (AuditMethod.InvalidRequest, string.Create(
                CultureInfo.InvariantCulture,
                $"{clashes.Count} variables are each on more than one item with different values, more than the {SessionValues.MaximumAskedPerRequest} keypaste asks about at once: {named}"));
        }

        foreach (var clash in clashes.DistinctBy(clash => (clash.Project, clash.Stage, clash.Key)))
        {
            AuditPlace where = new(clash.Project, clash.Stage);

            if (SessionValues.OptionsOf(vault, clash) is not { } options)
            {
                return (AuditMethod.VaultChanged, $"{clash.Key}: the items holding it changed while keypaste read them");
            }

            var prompt = ClashPrompt.For(requester, identity, clash.Project, clash.Stage, clash.Key, options, reason, command) with
            {
                Preselected = ClashPrompt.ChosenToStart(options, _clock.GetUtcNow()),
            };

            bool Record(AuditDecision decision, AuditMethod method, string said, string? item) =>
                _recorder.Recorded(RequestRecords.Pick(client, where, clash.Key, decision, method, said, item, lifetime.Id, _vault.Key));

            if (await values.PickAsync(prompt, clash, cooldownKey, asker, lifetime, Record, cancellationToken).ConfigureAwait(false) is { } refused)
            {
                return refused;
            }
        }

        return null;
    }
}
