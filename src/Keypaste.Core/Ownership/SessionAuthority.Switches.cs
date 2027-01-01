using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

// What a request needs of the agent's Scope, told from the request alone, so the question about a switch that is off is the same whatever the vault holds.
public sealed partial class SessionAuthority
{
    /// <summary>Decides a request once the person has said whether the switches it needs stay off, and again when they turned one on.</summary>
    /// <param name="request">Who asks, and whether it reads values, which is asked about first.</param>
    /// <param name="decide">Decides it.</param>
    /// <param name="lacked">The switches one of which could have hidden what a refusal says isn't there; none for any other reply.</param>
    /// <param name="refused">The reply that nobody has answered.</param>
    /// <param name="cancellationToken">Cancelled when nobody waits for the request any more.</param>
    private async ValueTask<T> PastSwitchesAsync<T>(SwitchesNeeded request, Func<ValueTask<T>> decide, Func<T, IReadOnlyList<ScopeKind>> lacked, Func<AuditMethod, string, T> refused, CancellationToken cancellationToken)
    {
        while (true)
        {
            var asOf = _inner.Changes;

            if (request.ReadsValues)
            {
                var reading = await _inner.PastSwitchesAsync(request.Asker, request.Line, [ScopeKind.ReadValues], request.Requester, cancellationToken).ConfigureAwait(false);

                if (reading.Refusal is { } unanswered)
                {
                    return refused(unanswered.Method, unanswered.Reason);
                }
            }

            var decided = await decide().ConfigureAwait(false);

            if (lacked(decided) is not { Count: > 0 } switches || (request.ReadsValues && !_inner.IsReading(request.Asker, request.Line)))
            {
                return decided;
            }

            var outside = await _inner.PastSwitchesAsync(request.Asker, request.Line, switches, request.Requester, cancellationToken).ConfigureAwait(false);

            if (outside.Refusal is { } unsaid)
            {
                return refused(unsaid.Method, unsaid.Reason);
            }

            if (!outside.IsJudgedAgain && _inner.Changes == asOf)
            {
                return decided;
            }
        }
    }

    private static IReadOnlyList<ScopeKind> Lacked(bool isOutsideProjects, AuditMethod told, LoggedAs? log) => isOutsideProjects && told == NothingGiven.Method && log is not null ? ApproverHandler.OutsideSwitches : [];

    // A project's key is found by its project, which has no switch nobody has touched: every project is on until the person chooses.
    private static bool IsOutsideProjects(string entry) => !(KpReferences.TryParse(entry, out var parsed, out _) && parsed is EnvReference);

    private ValueTask<CredentialReply> ReadAsync(CredentialRequest request, AskingAgent asker, CancellationToken cancellationToken) => PastSwitchesAsync(
        new SwitchesNeeded(asker, request.Exposure, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason))
        {
            ReadsValues = CredentialRequestRules.Check(request.Entry, request.Field, request.Attachment, request.Reason) is null,
        },
        () => _inner.RequestAsync(request, asker, cancellationToken),
        reply => reply.LacksField ? [ScopeKind.PrivateKeys] : Lacked(IsOutsideProjects(request.Entry), reply.Method, reply.Logged),
        CredentialRefused,
        cancellationToken);

    private void OnSwitchesKeptOff(object? sender, SwitchesKeptOff kept)
    {
        var recorded = _recorder.Recorded(RequestRecords.AccessChange(
            AuditClient.Of(AuditActor.Person, "keypaste", CoreInfo.Version, null),
            kept.Agent,
            string.Empty,
            kept.Problem is null ? AuditDecision.Granted : AuditDecision.Denied,
            kept.Problem is null ? AuditMethod.RulesChanged : AuditMethod.Failed,
            RequestRecords.KeepsOff + string.Join(", ", kept.Switches.Select(SettingWords.Scope)) + (kept.Problem is { } problem ? $", which was not kept: {problem}" : string.Empty),
            Live()?.Id,
            _vault.Key));

        if (!recorded && kept.Problem is null)
        {
            RulesChangeUnrecorded?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>What a request needs of an agent's Scope.</summary>
    /// <param name="Asker">Who asks.</param>
    /// <param name="Line">The patterns its setup line gives the bridge.</param>
    /// <param name="Requester">Who asks, in its own words.</param>
    private sealed record SwitchesNeeded(AskingAgent Asker, IReadOnlyList<string> Line, Approval.Requester Requester)
    {
        /// <summary>Whether it puts a value into the conversation, which nothing it names gets around.</summary>
        internal bool ReadsValues { get; init; }
    }
}
