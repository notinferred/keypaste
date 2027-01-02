using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

// A value asked for by what it is for: a held one released as a request for its field, a missing one typed by the person in
// keypaste's prompt, never sent back to an agent.
public sealed partial class SessionAuthority
{
    private const string _noValues = "the keypaste app with this vault open does not ask for values";

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// The order is the security property. Admitted; the request's shape; this computer's rules and what the bridge may see; then
    /// the vault read for what holds the value, before anybody is asked. A held value is asked for, released and recorded exactly as a
    /// request for its field is, under the same rules. A value nothing holds is asked for as a save the person types
    /// is (<see cref="SessionSaver"/>), another stage's value offered on the same card, and what they type never goes into the reply.
    /// </para>
    /// <para>
    /// Every outcome is recorded before the reply, naming where a value came from and never the value (docs/security-model.md law 3).
    /// </para>
    /// </remarks>
    public async ValueTask<ValueReply> RequestValueAsync(ValueRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var client = AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel);
        var asked = AuditRequest.CurrentOrNew;

        AuditRecord LineOf(ValueReply told, string? origin, string? seen = null)
        {
            var reply = Unfound.AsLogged(told);
            return NamingItem(
                RequestRecords.Value(client, request.Where, request.Named, seen ?? request.Reason, reply.Decision, reply.Method, reply.Reason, reply.Where, origin, request.Exposure, request.Session, VaultNamed(request.Vault)),
                reply.Item) with
            {
                Request = asked,
                Decided = reply.Decided,
            };
        }

        ValueReply Answer(ValueReply reply, string? seen = null) => reply.Recorded ? reply : _recorder.Recorded(reply, LineOf(reply, null, seen));

        ValueReply Refused(AuditMethod method, string reason) => new(AuditDecision.Denied, method, reason);

        if (!TryAdmitAgent(request.Vault, request.Session, connectionId, request.ClientLabel, out var lifetime, out var asker, out var refusal))
        {
            return Answer(Refused(refusal.Method, refusal.Reason));
        }

        if (_saver is not { } saver || _environments is not { } environments)
        {
            return Answer(Refused(AuditMethod.NoSession, _noValues) with { Session = lifetime.Id });
        }

        bool Record(ValueReply reply, string? origin) => _recorder.Recorded(LineOf(reply, origin));

        var finished = await FinishedLaterAsync(
            asker,
            ApproverProtocol.Encode(request with { Session = string.Empty, Reason = string.Empty, ClientName = null, ClientVersion = null, ClientLabel = null, Waits = true }),
            request.Reason,
            request.Waits,
            DecidedAsync,
            reply => reply.Decision == AuditDecision.Granted,
            (reason, seen) => Answer(Refused(AuditMethod.TimedOut, reason) with { Session = lifetime.Id }, seen),
            cancellationToken).ConfigureAwait(false);

        return finished.Decision == AuditDecision.Denied && ToldInstead(asker, request.Exposure, finished.Method) is { } told
            ? Refused(NothingGiven.Method, told) with { Session = finished.Session, Recorded = finished.Recorded }
            : finished;

        async ValueTask<ValueReply> DecidedAsync(CancellationToken stopped)
        {
            async ValueTask<ValueReply> Judge()
            {
                var waiting = lifetime.Waiting;
                using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(stopped, waiting);
                Withdrawals.AddOwner(waiting);

                return await Decided(
                    token => PastSwitchesAsync(
                        new SwitchesNeeded(asker, request.Exposure, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason)),
                        () => DecideValueAsync(request, asker, lifetime, saver, environments, Record, waiting, token),
                        reply => Lacked(!request.ForProject, reply.Method, reply.Logged),
                        Refused,
                        token),
                    lifetime,
                    Refused,
                    waiting,
                    withdrawn.Token).ConfigureAwait(false);
            }

            var decided = await JudgedAsync(
                AgentOn(asker, request.ClientName),
                lifetime,
                Refused,
                reply => reply is { Method: AuditMethod.VaultChanged, Recorded: false },
                Judge,
                stopped).ConfigureAwait(false);

            // A held value's release went through the request for its field, which recorded it and carries the value.
            return decided.Outcome == ValueOutcome.Released ? decided with { Session = request.Session } : Answer(decided with { Session = lifetime.Id });
        }
    }

    private async ValueTask<ValueReply> DecideValueAsync(
        ValueRequest request,
        AskingAgent asker,
        SessionLifetime lifetime,
        SessionSaver saver,
        SessionEnvironments environments,
        Func<ValueReply, string?, bool> record,
        CancellationToken waiting,
        CancellationToken cancellationToken)
    {
        static ValueReply Refused(AuditMethod method, string reason) => new(AuditDecision.Denied, method, reason);

        if (ValueRequestRules.Check(request) is { } problem)
        {
            return Refused(AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}");
        }

        var unread = await _inner.AccessAsync(asker, request.Exposure, cancellationToken).ConfigureAwait(false);

        if (unread.Access is not { } access)
        {
            return Refused(unread.Refusal!.Method, unread.Refusal.Reason);
        }

        if (environments.VaultFor(lifetime) is not { } vault)
        {
            return Refused(AuditMethod.VaultLocked, _lockedReason);
        }

        ValueSurvey survey;

        try
        {
            survey = request.ForProject
                ? SessionValues.SurveyVariable(vault, request.Project, request.Stage, request.Variable, request.VariableId, access)
                : SessionValues.SurveyField(vault, request.Item, request.Field, access);
        }
        catch (VaultException failure)
        {
            // Only the item the agent named itself, where it can see that path, may be told more than one answers to it (T-4).
            return !request.ForProject && access.Permits(EntryName.Parse(request.Item), [], request.Field)
                ? Refused(AuditMethod.InvalidRequest, failure.Message)
                : Unfound.Value(Unfound.Missing(failure.Message));
        }
        catch (ObjectDisposedException)
        {
            return Refused(AuditMethod.VaultLocked, _lockedReason);
        }

        if (survey.Refusal is { } refused)
        {
            return Refused(survey.RefusalMethod, refused) with { Logged = survey.Logged };
        }

        if (survey.Holder is { } holder)
        {
            // As a request for that field, under its rules: the reply carries the stored value, and its line is the field's.
            var held = new CredentialRequest
            {
                Entry = TerminalEdit.PathOf(holder),
                Field = survey.HolderField,
                Reason = request.Reason,
                Exposure = request.Exposure,
                ClientName = request.ClientName,
                ClientVersion = request.ClientVersion,
                ClientLabel = request.ClientLabel,
                Vault = request.Vault,
                Session = request.Session,
            };
            // Its agent's call is over, so the value would wait in memory for a request that may never come.
            if (LateAsk.Current is { Finishes: true, Question: not null })
            {
                return Refused(AuditMethod.VaultChanged, "it was given a value meanwhile; ask for it again");
            }

            // Each repeat is then a request for the field itself, whose value goes to one of them.
            if (LateAsk.Current is { } asking)
            {
                _finishing.TryRemove(FinishingKey(asking), out var passedOn);
                passedOn?.PassOn();
            }

            LateAsk.Current = Late(asker, finishes: false, ApproverProtocol.Encode(held with { Session = string.Empty, Reason = string.Empty, ClientName = null, ClientVersion = null, ClientLabel = null }), request.Reason, request.Waits);
            var released = await RequestThroughAsync(
                held,
                asker.ConnectionId,
                (by, token) => ReadAsync(held, by, token),
                waits: false,
                cancellationToken).ConfigureAwait(false);

            return new ValueReply(released.Decision, released.Method, released.Reason)
            {
                Outcome = released.Decision == AuditDecision.Granted ? ValueOutcome.Released : ValueOutcome.None,
                Value = released.Decision == AuditDecision.Granted ? released.Value : null,
                Where = released.Entry,
                Recorded = released.Recorded,
                Release = released.Release,
                HandOver = released.HandOver,
            };
        }

        return Of(await saver.DecideAsync(
            new SaveRequest
            {
                Item = survey.Item,
                Field = survey.ForField ? survey.Variable : string.Empty,
                Project = survey.Project,
                Environment = survey.Stage,
                Key = survey.ForField ? string.Empty : survey.Variable,
                Reason = request.Reason,
                Exposure = request.Exposure,
                ClientName = request.ClientName,
                ClientVersion = request.ClientVersion,
                ClientLabel = request.ClientLabel,
            },
            asker,
            lifetime,
            _inner,
            made => record(Of(made), made.Reused ? ValueRequestRules.FromAnotherStage : ValueRequestRules.TypedByThePerson),
            waiting,
            cancellationToken,
            SessionValues.OtherOf(vault, survey, _clock)).ConfigureAwait(false));

        static ValueReply Of(SaveReply saved) => new(saved.Decision, saved.Method, saved.Reason)
        {
            Outcome = saved.Decision != AuditDecision.Granted ? ValueOutcome.None : saved.Reused ? ValueOutcome.Reused : ValueOutcome.Saved,
            Where = saved.Decision == AuditDecision.Granted ? saved.Where : null,
            Reference = saved.Reference,
            Item = saved.Item,
            Decided = saved.Decided,
            Recorded = saved.Recorded,
        };
    }

    /// <summary>An answer's line naming, by its ID, the item it is about; unchanged without one.</summary>
    private static AuditRecord NamingItem(AuditRecord line, string? item) => item is null ? line : line with { Args = line.Args with { Item = item } };
}
