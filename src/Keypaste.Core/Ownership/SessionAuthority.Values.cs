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

        // Finding what holds it and asking for that are one call of the agent's, whose tool counts one time for both.
        var call = CallOf(asker);
        var found = await FinishedLaterAsync(
            asker,
            ApproverProtocol.Encode(request with { Session = string.Empty, Reason = string.Empty, ClientName = null, ClientVersion = null, ClientLabel = null, Waits = true }),
            request.Reason,
            request.Waits,
            DecidedAsync,
            (reason, seen) => new ValueFound(Answer(Refused(AuditMethod.TimedOut, reason) with { Session = lifetime.Id }, seen)),
            cancellationToken,
            call).ConfigureAwait(false);

        // Each call that learns what holds it asks for that field itself, so its value goes to one of them and waits in memory for none.
        var finished = found.Reply ?? await HeldAsync(found.Held!.Value).ConfigureAwait(false);

        return finished.Decision == AuditDecision.Denied && ToldInstead(asker, request.Exposure, finished.Method) is { } told
            ? Refused(NothingGiven.Method, told) with { Session = finished.Session, Recorded = finished.Recorded }
            : finished;

        // As a request for that field, under its rules: the reply carries the stored value, and its line is the field's.
        async ValueTask<ValueReply> HeldAsync((string Entry, string Field) held)
        {
            var released = await RequestInCallAsync(
                new CredentialRequest
                {
                    Entry = held.Entry,
                    Field = held.Field,
                    Reason = request.Reason,
                    Waits = request.Waits,
                    Exposure = request.Exposure,
                    ClientName = request.ClientName,
                    ClientVersion = request.ClientVersion,
                    ClientLabel = request.ClientLabel,
                    Vault = request.Vault,
                    Session = request.Session,
                },
                connectionId,
                call,
                cancellationToken).ConfigureAwait(false);

            return new ValueReply(released.Decision, released.Method, released.Reason)
            {
                Outcome = released.Decision == AuditDecision.Granted ? ValueOutcome.Released : ValueOutcome.None,
                Value = released.Decision == AuditDecision.Granted ? released.Value : null,
                Where = released.Entry,
                Recorded = released.Recorded,
                Release = released.Release,
                HandOver = released.HandOver,
                Session = lifetime.Id,
            };
        }

        async ValueTask<ValueFound> DecidedAsync(CancellationToken stopped)
        {
            ValueFound NotFound(AuditMethod method, string reason) => new(Refused(method, reason));

            async ValueTask<ValueFound> Judge()
            {
                var waiting = lifetime.Waiting;
                using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(stopped, waiting);
                Withdrawals.AddOwner(waiting);

                return await Decided(
                    token => PastSwitchesAsync(
                        new SwitchesNeeded(asker, request.Exposure, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason)),
                        () => DecideValueAsync(request, asker, lifetime, saver, environments, Record, waiting, token),
                        found => found.Reply is { } reply ? Lacked(!request.ForProject, reply.Method, reply.Logged) : [],
                        NotFound,
                        token),
                    lifetime,
                    NotFound,
                    waiting,
                    withdrawn.Token).ConfigureAwait(false);
            }

            var decided = await JudgedAsync(
                AgentOn(asker, request.ClientName),
                lifetime,
                NotFound,
                found => found.Reply is { Method: AuditMethod.VaultChanged, Recorded: false },
                Judge,
                stopped).ConfigureAwait(false);

            return decided.Reply is { } reply ? new ValueFound(Answer(reply with { Session = lifetime.Id })) : decided;
        }
    }

    /// <summary>What a request for a value came to, or the field that holds the value, which is asked for as any field is.</summary>
    /// <param name="Reply">The reply, or null where something holds it.</param>
    /// <param name="Held">What holds it, by path and field.</param>
    private sealed record ValueFound(ValueReply? Reply, (string Entry, string Field)? Held = null);

    private async ValueTask<ValueFound> DecideValueAsync(
        ValueRequest request,
        AskingAgent asker,
        SessionLifetime lifetime,
        SessionSaver saver,
        SessionEnvironments environments,
        Func<ValueReply, string?, bool> record,
        CancellationToken waiting,
        CancellationToken cancellationToken)
    {
        static ValueFound Refused(AuditMethod method, string reason, LoggedAs? logged = null) => new(new ValueReply(AuditDecision.Denied, method, reason) { Logged = logged });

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
                : new ValueFound(Unfound.Value(Unfound.Missing(failure.Message)));
        }
        catch (ObjectDisposedException)
        {
            return Refused(AuditMethod.VaultLocked, _lockedReason);
        }

        if (survey.Refusal is { } refused)
        {
            return Refused(survey.RefusalMethod, refused, survey.Logged);
        }

        if (survey.Holder is { } holder)
        {
            return new ValueFound(null, (TerminalEdit.PathOf(holder), survey.HolderField));
        }

        return new ValueFound(Of(await saver.DecideAsync(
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
            SessionValues.OtherOf(vault, survey, _clock)).ConfigureAwait(false)));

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
