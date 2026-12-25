using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Clients;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;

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
    /// request for its field is, under the same rules, Always allow included. A value nothing holds is refused unasked when its
    /// category is Blocked for this agent or the person denied that name for this agent in this unlock; otherwise the person is
    /// asked, another stage's value first where one is offered, and what they type never goes into the reply. The values the vault
    /// holds under other names that the request likely means are found before anybody is asked, whether or not any matches, and shown
    /// only in the person's prompt: the reply is the same whether or not one was found, unless the person chose one (T-77).
    /// </para>
    /// <para>
    /// Use once is offered only to an agent with a name that may run commands, through a bridge that offers the run tool, and holds
    /// the value for its next run of that project's stage for <see cref="ValueRequestRules.OneUseWindow"/>. Every outcome is recorded before the reply, naming where a value came
    /// from and never the value (SECURITY.md law 3).
    /// </para>
    /// </remarks>
    public async ValueTask<ValueReply> RequestValueAsync(ValueRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var client = AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel);
        var asked = AuditRequest.CurrentOrNew;

        AuditRecord LineOf(ValueReply reply, string? origin, string? seen = null) =>
            NamingItem(
                RequestRecords.Value(client, request.Where, request.Named, seen ?? request.Reason, reply.Decision, reply.Method, reply.Reason, reply.Where, origin, request.Exposure, request.Session, VaultNamed(request.Vault)),
                reply.Item) with
            {
                Request = asked,
                Decided = reply.Decided,
            };

        ValueReply Answer(ValueReply reply, string? seen = null) => reply.Recorded ? reply : _recorder.Recorded(reply, LineOf(reply, null, seen));

        ValueReply Refused(AuditMethod method, string reason) => new(AuditDecision.Denied, method, reason);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return Answer(Refused(refusal.Method, refusal.Reason));
        }

        if (_values is not { } values || _environments is not { } environments)
        {
            return Answer(Refused(AuditMethod.NoSession, _noValues) with { Session = lifetime.Id });
        }

        // A suggestion's line also names the item released by its ID; the request_credential line beside it names the field.
        bool Record(ValueReply reply, string? origin, string? item) => _recorder.Recorded(NamingItem(LineOf(reply, origin), item));

        return await FinishedLaterAsync(
            connectionId,
            ApproverProtocol.Encode(request with { Session = string.Empty, Reason = string.Empty, Waits = true }),
            request.Reason,
            request.Waits,
            DecidedAsync,
            (reason, seen) => Answer(Refused(AuditMethod.TimedOut, reason) with { Session = lifetime.Id }, seen),
            cancellationToken).ConfigureAwait(false);

        async ValueTask<ValueReply> DecidedAsync(CancellationToken stopped)
        {
            async ValueTask<ValueReply> Judge()
            {
                var waiting = lifetime.Waiting;
                using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(stopped, waiting);
                Withdrawals.AddOwner(waiting);

                return await Decided(
                    token => DecideValueAsync(request, connectionId, lifetime, values, environments, Record, waiting, token),
                    lifetime,
                    Refused,
                    waiting,
                    withdrawn.Token).ConfigureAwait(false);
            }

            var decided = await JudgedAsync(
                Requester.Agent(request.ClientLabel, request.ClientName),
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
        string connectionId,
        SessionLifetime lifetime,
        SessionValues values,
        SessionEnvironments environments,
        Func<ValueReply, string?, string?, bool> record,
        CancellationToken waiting,
        CancellationToken cancellationToken)
    {
        static ValueReply Refused(AuditMethod method, string reason) => new(AuditDecision.Denied, method, reason);

        if (ValueRequestRules.Check(request) is { } problem)
        {
            return Refused(AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}");
        }

        if (!EntryExposure.TryCreate(request.Exposure, out var exposure, out _))
        {
            return Refused(AuditMethod.Failed, "this bridge's --expose is not usable");
        }

        if (!_inner.TryRules(out var rules, out var rulesProblem))
        {
            return Refused(AuditMethod.Failed, $"agent rules are not usable: {rulesProblem}");
        }

        if (environments.VaultFor(lifetime) is not { } vault)
        {
            return Refused(AuditMethod.VaultLocked, _lockedReason);
        }

        ValueSurvey survey;
        IReadOnlyList<ValueSuggestion> suggestions;

        // Offered as an approved read of it would be: what this bridge may see, never a type blocked for this agent or released as anything
        // but its value, never a protected stage's item, which is asked every time and never offered elsewhere.
        bool MayOffer(EntryName item, string field)
        {
            var tags = vault.Tags(item) ?? [];
            return !EnvProfileNames.RequiresLiveApproval(tags)
                && EntryExposure.Permits(exposure.Reach(item, tags), field)
                && _inner.Decide(rules, request.ClientLabel, item, field) is { Rule: not AccessRule.Block, Release: ReleaseForm.Value } decided
                && FieldRelease.Reaches(decided.Type);
        }

        try
        {
            survey = request.ForProject
                ? SessionValues.SurveyVariable(vault, request.Project, request.Stage, request.Variable, request.VariableId, exposure)
                : SessionValues.SurveyField(vault, request.Item, request.Field, exposure);
            suggestions = survey.Holding == ValueHolding.Held || (request.ForProject && EnvProfileNames.IsProtected(survey.Stage))
                ? []
                : ExistingValues.Matching(vault, survey.Variable, MayOffer);
        }
        catch (VaultException failure)
        {
            // Only the item the agent named itself, where it can see that path, may be told more than one answers to it (T-4).
            return !request.ForProject && EntryExposure.Permits(exposure.Reach(EntryName.Parse(request.Item), []), request.Field)
                ? Refused(AuditMethod.InvalidRequest, failure.Message)
                : Refused(AuditMethod.OutOfScope, failure.Message);
        }
        catch (ObjectDisposedException)
        {
            return Refused(AuditMethod.VaultLocked, _lockedReason);
        }

        if (survey.Refusal is { } refused)
        {
            return Refused(survey.RefusalMethod, refused);
        }

        if (survey is { Holding: ValueHolding.Held, Holder: { } holder })
        {
            // As a request for that field, under its rules: the reply carries the stored value, and its line is the field's.
            var held = new CredentialRequest
            {
                Entry = TerminalEditPath(holder),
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

            LateAsk.Current = new LateAsk(AskedBy(connectionId), finishes: false, Hashed(ApproverProtocol.Encode(held with { Session = string.Empty, Reason = string.Empty })), request.Reason)
            {
                AgentWaits = request.Waits,
            };
            var released = await RequestThroughAsync(
                held,
                connectionId,
                token => _inner.RequestAsync(held, connectionId, token),
                waits: false,
                cancellationToken).ConfigureAwait(false);

            return new ValueReply(released.Decision, released.Method, released.Reason)
            {
                Outcome = released.Decision == AuditDecision.Granted ? ValueOutcome.Released : ValueOutcome.None,
                Value = released.Decision == AuditDecision.Granted ? released.Value : null,
                Where = released.Entry,
                Recorded = released.Recorded,
            };
        }

        var label = request.ClientLabel;
        var asker = ApprovalGate.Asker(label, connectionId);
        var deniedKey = ValueRequestRules.DeniedKey(asker, request.ForProject ? $"{survey.Project}/{survey.Stage}" : survey.Item, survey.Variable);
        // A value the vault does not hold has no type yet, so it is decided as a Secret, never looser.
        var ruled = rules.Decide(label, null, survey.Variable, FieldType.Secret, request.ForProject ? [survey.Project] : []);
        var plan = ValueRequestRules.Plan(
            !request.ForProject,
            survey.Stage,
            survey.Holding,
            ruled.Rule,
            runs: request.AllowRun && AgentNames.IsNamed(label) && rules.Runs(label),
            values.DeniedAt(deniedKey, lifetime.Id));

        if (plan.Step == ValueStep.Refuse)
        {
            environments.Narrate?.Invoke($"refused {survey.Variable} for {ConnectedClient.Named(label, request.ClientName)} without asking: {plan.Refusal}");
            return Refused(plan.Method, plan.Refusal ?? "refused") with { Decided = plan.Method == AuditMethod.Blocked ? AuditDecider.Of(ruled) : null };
        }

        if (plan.UseOnce != UseOnceOffer.Offered && suggestions.Count == 0 && vault.WriteBlock is { } block)
        {
            return Refused(AuditMethod.Failed, $"{VaultWriteBlocks.Why(block)}, so no value can be saved for it");
        }

        var prompt = ValuePrompt.ForAgent(request.ClientName, label, survey.Project, survey.Stage, survey.Variable, survey.Item, request.Reason) with
        {
            Suggestions = suggestions,
        };

        // A refusal holds this agent's next request for a value back for a minute, whichever name it asks for (T-11).
        var decided = await values.DecideAsync(
            new ValueAsk(prompt, survey, plan, $"value\0{asker}", asker, deniedKey, request.Reason, label),
            lifetime,
            (reply, origin) => record(reply, origin, null),
            waiting,
            cancellationToken).ConfigureAwait(false);

        if (decided.Chosen is { } chosen)
        {
            var asked = new CredentialRequest
            {
                Entry = chosen.Path,
                Field = chosen.Field,
                Reason = request.Reason,
                Exposure = request.Exposure,
                ClientName = request.ClientName,
                ClientVersion = request.ClientVersion,
                ClientLabel = request.ClientLabel,
                Vault = request.Vault,
                Session = request.Session,
            };
            var released = await RequestThroughAsync(
                asked,
                connectionId,
                token => ValueTask.FromResult(_inner.ReleaseChosen(asked, chosen.Item, forAgent: true, token)),
                waits: false,
                cancellationToken).ConfigureAwait(false);
            var used = released.Decision == AuditDecision.Granted
                ? new ValueReply(AuditDecision.Granted, released.Method, "a person chose a value the vault holds under another name, released as its request_credential line says") { Outcome = ValueOutcome.Released, Value = released.Value, Where = released.Entry }
                : new ValueReply(AuditDecision.Denied, released.Method, $"a person chose a value the vault holds under another name, and it was not released: {released.Reason}");

            return record(used with { Value = null }, ValueRequestRules.HeldUnderAnotherName, chosen.Item)
                ? used with { Recorded = true }
                : Refused(AuditMethod.Failed, LoggedWrite.Unrecorded);
        }

        if (decided is { UseOnce: { } typed, Reply.Decision: AuditDecision.Granted } && label is not null)
        {
            values.HoldOneUse(new OneUseBinding(label, survey.Project, survey.Stage, survey.Variable), typed, lifetime.Id);
        }

        return decided.Reply;
    }

    /// <summary>
    /// Lets the requester an Activity line names ask again for a name the person denied in this unlock, as Let it ask again does: an
    /// agent by its name, or every unnamed agent.
    /// </summary>
    /// <param name="session">The unlock the line was written under; a line from another unlock holds nothing back now.</param>
    /// <param name="requester">The line's requester kind, as the line wrote it; never the name a client gave itself.</param>
    /// <param name="requesterLabel">The line's requester label, for an agent with a name; empty otherwise.</param>
    /// <param name="where">The line's project and stage, or item.</param>
    /// <param name="variable">The line's variable or field.</param>
    /// <returns>Whether a denial ended, its line written first; none ends when the line cannot be written.</returns>
    public bool LetAskAgain(string session, string requester, string requesterLabel, string where, string variable)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(requesterLabel);

        if (_values is not { } values || Live() is not { } lifetime || !string.Equals(lifetime.Id, session, StringComparison.Ordinal))
        {
            return false;
        }

        var agent = RequestRecords.AgentRequester;
        var named = requester == agent && AgentNames.IsNamed(requesterLabel);
        var (held, who) = requester switch
        {
            _ when named => (
                (Func<string, bool>)(key => string.Equals(key, ApprovalGate.Asker(requesterLabel, string.Empty), StringComparison.Ordinal)),
                requesterLabel),
            _ when requester == agent => (key => key.StartsWith(ApprovalGate.Asker(null, string.Empty), StringComparison.Ordinal), "an agent without a name"),
            _ => ((Func<string, bool>?)null, string.Empty),
        };

        // A line that names no kind, as lines from before keypaste recorded one, ends nothing.
        if (held is null)
        {
            return false;
        }

        return values.ForgetDenials(
            where,
            variable,
            held,
            () => _recorder.Recorded(RequestRecords.LetAskAgain(who, named ? who : null, where, variable, lifetime.Id, _vault.Key))) > 0;
    }

    private static string TerminalEditPath(EntryName name) => TerminalEdit.PathOf(name);

    /// <summary>A value line naming, by its ID, the item a suggestion released from; unchanged without one.</summary>
    private static AuditRecord NamingItem(AuditRecord line, string? item) => item is null ? line : line with { Args = line.Args with { Item = item } };
}
