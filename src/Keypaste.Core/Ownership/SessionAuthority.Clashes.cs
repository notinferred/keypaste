using System.Globalization;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// A run whose set has a variable on two items with different values: the person picks which one answers, and the pick is kept.
public sealed partial class SessionAuthority
{
    /// <summary>
    /// Asks the person, for each variable a set has on two items with different values, which item answers for it in that stage, one
    /// at a time, each pick kept in the project's record and its line written first. Only the person picks: the requester waits.
    /// </summary>
    /// <param name="clashes">What the set has on more than one item.</param>
    /// <param name="request">The agent's run.</param>
    /// <param name="access">What decides.</param>
    /// <param name="cooldownKey">What a refusal holds back for a minute.</param>
    /// <param name="asker">The agent whose run waits its turn, or null.</param>
    /// <param name="client">Who a line names as asking.</param>
    /// <param name="lifetime">The unlock asked under.</param>
    /// <param name="vault">The vault the set comes from.</param>
    /// <param name="cancellationToken">Withdraws the questions.</param>
    /// <returns>Null once every pick is kept; otherwise how and why the set is refused.</returns>
    private async ValueTask<(AuditMethod Method, string Reason)?> AskClashesAsync(
        IReadOnlyList<EnvClash> clashes,
        RunRequest request,
        AgentAccess access,
        string cooldownKey,
        string? asker,
        AuditClient client,
        SessionLifetime lifetime,
        Vault vault,
        CancellationToken cancellationToken)
    {
        if (_values is not { } values)
        {
            return (AuditMethod.NoSession, _noValues);
        }

        var named = string.Join(", ", clashes.Select(clash => clash.Key).Distinct(StringComparer.Ordinal));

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

            var place = access.Linked.PlaceNamed(clash.Project, clash.Stage);
            List<AskedKey> keys =
            [
                .. clash.Holders.Select(holder => holder.Source).Select(source =>
                {
                    var (item, field) = (source.Item is { } id ? source.Entry with { Uuid = id } : source.Entry, RequestSubject.Parse(source.Field));
                    var decided = field.IsAttachment ? _inner.Decide(access, AskedFor.Command, item, field, place) : _inner.DecideVariable(access, item, source.Field, place);
                    return _inner.KeysOf(access, item, field, decided, place, clash.Key)[0];
                }),
            ];

            // The pick is kept in the project's record, for every run; what an agent may do with it is asked apart.
            var question = _inner.Question(access, AskedFor.Pick, keys, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason)) with { CanKeep = false };

            bool Record(AuditDecision decision, AuditMethod method, string said, string? item) =>
                _recorder.Recorded(RequestRecords.Pick(client, where, clash.Key, decision, method, said, item, lifetime.Id, _vault.Key));

            if (await values.PickAsync(question, clash, cooldownKey, asker, lifetime, Record, cancellationToken).ConfigureAwait(false) is { } refused)
            {
                return refused;
            }
        }

        return null;
    }
}
