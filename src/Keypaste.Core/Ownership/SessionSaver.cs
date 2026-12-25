using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// Puts an agent's request to save a value to the person, who enters the value, and saves it at the place the agent named
/// in the owner's own unlocked vault, under the owner's claim, marked as typed for that agent. The agent learns only whether it was saved.
/// </summary>
/// <remarks>
/// The place is checked before anyone is asked, and only where the agent's bridge can see it, and checked again before it is
/// written, so a vault that changed meanwhile saves nothing. A refused request holds the same place back for a
/// minute (THREATS.md T-11); a value is written only while the unlock it was asked under is live, its line is written before the
/// vault is saved, and one whose line or save fails is taken back out of the open vault.
/// </remarks>
public sealed partial class SessionSaver
{
    private readonly ApprovalGate _gate;
    private readonly Func<SessionLifetime, Vault?> _unlockedFor;
    private readonly Func<SessionLifetime, Func<Vault, bool>, AgentSave> _write;
    private readonly TimeProvider _clock;
    private readonly Action<string>? _narrate;
    private readonly Action<SaveEnd>? _ended;

    internal SessionSaver(
        ApprovalGate gate,
        Func<SessionLifetime, Vault?> unlockedFor,
        Func<SessionLifetime, Func<Vault, bool>, AgentSave> write,
        TimeProvider clock,
        Action<string>? narrate,
        Action<SaveEnd>? ended = null)
    {
        _gate = gate;
        _unlockedFor = unlockedFor;
        _write = write;
        _clock = clock;
        _narrate = narrate;
        _ended = ended;
    }

    /// <summary>Decides one request: checks the place, asks the person for the value, then writes and saves it.</summary>
    /// <param name="request">The request, already admitted to <paramref name="lifetime"/>.</param>
    /// <param name="connectionId">The connection it came on, which an unlabelled agent waits its turn as.</param>
    /// <param name="lifetime">The unlock it was asked under.</param>
    /// <param name="record">Writes the line of a save about to be made, answering whether it was written.</param>
    /// <param name="waiting">The lifetime's <see cref="SessionLifetime.Waiting"/> as the request began.</param>
    /// <param name="decider">Says what the agent may do, read again each time.</param>
    /// <param name="cancellationToken">Withdraws the question when the agent stops waiting, the vault is locked or it is reloaded.</param>
    /// <returns>Whether it was saved, and whether its line is already written.</returns>
    internal async ValueTask<SaveReply> DecideAsync(
        SaveRequest request,
        string connectionId,
        SessionLifetime lifetime,
        ApproverHandler decider,
        Func<SaveReply, bool> record,
        CancellationToken waiting,
        CancellationToken cancellationToken)
    {
        if (SaveRequestRules.Check(request) is { } problem)
        {
            return Refused(AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}");
        }

        if (_unlockedFor(lifetime) is not { } vault)
        {
            return Refused(AuditMethod.VaultLocked, "no vault is unlocked");
        }

        if (vault.WriteBlock is { } block)
        {
            return Refused(AuditMethod.Failed, $"{VaultWriteBlocks.Why(block)}, so nothing is saved");
        }

        switch (vault.SaveState().Status)
        {
            case VaultSaveStatus.ChangedOnDisk:
                return Refused(AuditMethod.VaultChanged, "another program changed the vault since it was opened here, so nothing is saved until it is reloaded");
            case VaultSaveStatus.Unsaved:
                return Refused(AuditMethod.VaultChanged, "the vault holds a change that is not saved yet");
            case VaultSaveStatus.Unreadable:
                return Refused(AuditMethod.Failed, "the vault's file could not be read to compare");
        }

        if (!decider.TryAccess(request.ClientLabel, request.Exposure, out var access, out var unread))
        {
            return Refused(unread.Method, unread.Reason);
        }

        var scene = new EditScene(_clock.GetUtcNow());
        SaveCheck check;

        try
        {
            check = ValueSaves.Check(vault, request, scene);
        }
        catch (VaultException failure)
        {
            return Unsavable(failure.Message);
        }

        if (check.Refusal is { } refusal)
        {
            return check.IsOfTheRequest ? Refused(AuditMethod.InvalidRequest, SessionEditor.Said(refusal)) : Unsavable(SessionEditor.Said(refusal));
        }

        // Why the vault can't take it names what is there, so an agent that can't see all of that is told nothing of it (T-4).
        SaveReply Unsavable(string why) => Refused(SeesPlace(vault, request, access) ? AuditMethod.InvalidRequest : AuditMethod.OutOfScope, why);

        // The same check a request for the value would meet, on the item that will hold it, so an agent cannot plant a value
        // where it could not see one, nor learn by asking that a place it cannot see exists.
        if (check.Holder is not { } holder || !access.Permits(holder, check.HolderTags, request.Named))
        {
            return Refused(AuditMethod.OutOfScope, "the place is outside what this agent can see");
        }

        if (check.Creates && SaveRequestRules.NameRefusal(holder) is { } named)
        {
            return Refused(AuditMethod.InvalidRequest, named);
        }

        // Whether it replaces a value is what the vault holds, whatever the agent says or leaves out.
        var decided = decider.Decide(
            access,
            request.Supplied ? AskedFor.Save : check.Replaces ? AskedFor.Replace : AskedFor.Add,
            check.Creates ? holder with { Uuid = null } : holder,
            RequestSubject.OfField(request.Named),
            request.ForProject ? access.Linked.PlaceNamed(request.Project, request.Environment) : null,
            check.Replaces);

        if (decided.Rule == AccessRule.Block)
        {
            return Refused(AuditMethod.Blocked, ApproverHandler.Blocked(decided)) with { Decided = AuditDecider.Of(decided) };
        }

        var where = request.ForProject ? request.Where : TerminalEdit.PathOf(holder);

        if (request.Supplied)
        {
            return await DecideSuppliedAsync(request, connectionId, lifetime, decider, record, vault, check, holder, access, decided, scene, waiting, cancellationToken).ConfigureAwait(false);
        }
        var prompt = SavePrompt.For(request.ClientName, request.ClientLabel, where, request.Named, request.Reason) with
        {
            ForProject = request.ForProject,
            Creates = check.Creates,
            Replaces = check.Replaces,
            Changed = check.Replaces ? ValueChanges.Of(vault, holder, request.Named) : string.Empty,
        };
        var said = await _gate.AskSavingAsync($"save\0{where}\0{request.Named}", prompt, cancellationToken, ApprovalGate.Asker(request.ClientLabel, connectionId)).ConfigureAwait(false);

        SaveReply Ended(SaveReply reply, string? problem)
        {
            _ended?.Invoke(new SaveEnd(prompt.Identity.Agent, prompt.Field, prompt.Place, problem, !lifetime.IsLive, prompt.ForProject));
            return reply;
        }

        if (!lifetime.IsLive || waiting.IsCancellationRequested)
        {
            return said.Answer == ApprovalAnswer.ApprovedOnce ? Ended(Withdrawn(lifetime), SaveEnd.Withdrawn(lifetime, waiting)) : Withdrawn(lifetime);
        }

        if (said is not { Answer: ApprovalAnswer.ApprovedOnce, Value: { Length: > 0 } value })
        {
            var why = said.Answer switch
            {
                ApprovalAnswer.Denied => "a person did not save a value there",
                ApprovalAnswer.Cooldown => "the same request was refused a moment ago",
                ApprovalAnswer.TimedOut => "nobody answered inside the window",
                ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
                ApprovalAnswer.Cancelled => "the agent gave up before anybody answered",
                ApprovalAnswer.NoChannel => "there was nowhere to ask a person to enter a value",
                _ => "asking a person went wrong",
            };

            _narrate?.Invoke($"saved nothing at {prompt.Where} for {prompt.Client}: {why}");
            return Refused(said.Answer.ToAuditMethod(), why);
        }

        if (cancellationToken.IsCancellationRequested || !lifetime.TryCommitAfter(waiting))
        {
            return Ended(Withdrawn(lifetime), SaveEnd.Withdrawn(lifetime, waiting));
        }

        EditResult? result = null;
        var isOutdated = false;
        string? unmarked = null;
        var made = new SaveReply(AuditDecision.Granted, AuditMethod.Prompt, "a person entered a value and the vault holds it; the agent was not given it") { Where = where, Replaced = check.Replaces };
        var written = LoggedWrite.Run(
            _write,
            lifetime,
            open =>
            {
                if (isOutdated = ValueSaves.HasChangedSince(open, request, check, scene))
                {
                    return false;
                }

                if ((result = ValueSaves.Apply(open, request, check, value, scene)).Done is null)
                {
                    return false;
                }

                // Unmarked, the value would be released to the agent unasked under a rule, so it is not written at all (T-77).
                try
                {
                    open.MarkTypedFor(holder, request.Named, new TypedMark(AgentNames.IsNamed(request.ClientLabel) ? request.ClientLabel : string.Empty, prompt.Client, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)));
                    made = made with { Item = open.EntryUuid(holder) };
                    return true;
                }
                catch (VaultException failure)
                {
                    unmarked = failure.Message;
                    return false;
                }
            },
            () => record(made));

        if (isOutdated)
        {
            return await DecideAsync(request, connectionId, lifetime, decider, record, waiting, cancellationToken).ConfigureAwait(false);
        }

        if (written.Late && result?.Refusal is { } late)
        {
            return Ended(Refused(AuditMethod.VaultChanged, $"a person entered a value, and then: {SessionEditor.Said(late)}"), SessionEditor.Said(late));
        }

        if (unmarked is not null)
        {
            return Ended(Refused(AuditMethod.VaultChanged, $"a person entered a value, and then it could not be marked as typed for this agent, so it was not saved: {unmarked}"), unmarked);
        }

        if (written.Unrecorded)
        {
            _narrate?.Invoke($"saved nothing at {prompt.Where}: {LoggedWrite.Unrecorded}");
            return Ended(Refused(AuditMethod.Failed, LoggedWrite.Unrecorded), LoggedWrite.Unrecorded);
        }

        if (!written.Made)
        {
            _narrate?.Invoke($"saved nothing at {prompt.Where}: {written.SaveReason}");
            var after = written.Recorded ? "a person entered a value, and it was recorded and then not saved, so it was not made" : "a person entered a value, and the vault was not saved";
            return Ended(Refused(written.SaveMethod, $"{after}: {written.SaveReason}"), written.SaveReason);
        }

        _narrate?.Invoke($"saved {prompt.Field} at {prompt.Where} for {prompt.Client}; the agent was not given it");
        return Ended(made with { Recorded = true }, null);
    }

    /// <summary>Whether the agent can see every item a save at the request's place could concern: the ones holding the variable, or the item named.</summary>
    private static bool SeesPlace(Vault vault, SaveRequest request, AgentAccess sight)
    {
        List<EntryName> places = request.ForProject
            ? [.. EnvResolution.SourcesOf(vault, request.Project, request.Environment).Where(source => string.Equals(source.Key, request.Key, StringComparison.OrdinalIgnoreCase)).Select(source => source.Entry)]
            : [EntryName.Parse(request.Item)];

        if (places.Count == 0)
        {
            places.Add(new EnvStore(vault).NewItemFor(request.Project, request.Key));
        }

        // A path several items share says no one item's tags, so only the path itself can put it within reach.
        var shared = SessionValues.SharedNames(vault);
        return places.TrueForAll(place => sight.Permits(place, shared.Contains(place) ? [] : vault.Tags(place) ?? [], request.Named));
    }

    private static SaveReply Withdrawn(SessionLifetime lifetime) =>
        lifetime.IsLive
            ? Refused(AuditMethod.VaultChanged, $"{lifetime.WithdrawnBecause} before this was saved")
            : Refused(AuditMethod.VaultLocked, Agents.AgentSave.LockedFirst.Reason);

    private static SaveReply Refused(AuditMethod method, string reason) => new(AuditDecision.Denied, method, reason);
}
