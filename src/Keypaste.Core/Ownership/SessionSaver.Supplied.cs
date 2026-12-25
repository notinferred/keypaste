using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// A value the agent supplies: shown to the person masked, saved only where they choose, marked as supplied by that agent, never sent back.
public sealed partial class SessionSaver
{
    // The most other items of a stage the picker lists beside the stage's own, so the prompt keeps its height.
    private const int _maximumOtherTargets = 5;

    /// <summary>
    /// Puts a value the agent supplied to the person and, when they save it, writes it where they chose, records on the field that the
    /// agent supplied it, and writes its line before the vault is saved.
    /// </summary>
    /// <remarks>
    /// Where the person lets the agent save without asking, it goes to the place the request names. A value that is there is never replaced
    /// by that: one that appeared since is asked about (THREATS.md T-79).
    /// </remarks>
    private async ValueTask<SaveReply> DecideSuppliedAsync(
        SaveRequest request,
        string connectionId,
        SessionLifetime lifetime,
        ApproverHandler decider,
        Func<SaveReply, bool> record,
        Vault vault,
        SaveCheck check,
        EntryName holder,
        AgentAccess sight,
        DecidedRule decided,
        EditScene scene,
        CancellationToken waiting,
        CancellationToken cancellationToken)
    {
        var value = request.Value!;
        var targets = Targets(request, vault, check, holder, sight);
        var prompt = SuppliedValuePrompt.For(request.ClientName, request.ClientLabel, request.Named, request.Project, request.Environment, request.Reason, value, [.. targets.Select(target => target.Shown)]);
        var where = request.ForProject ? request.Where : TerminalEdit.PathOf(holder);
        var isAsked = decided.Rule != AccessRule.Allow || check.Replaces;
        var said = !isAsked
            ? new SuppliedAnswer(ApprovalAnswer.ApprovedOnce, 0, false)
            : await _gate.AskAsync($"save\0{where}\0{request.Named}", prompt, cancellationToken, ApprovalGate.Asker(request.ClientLabel, connectionId)).ConfigureAwait(false);

        SaveReply Ended(SaveReply reply, string? problem)
        {
            var item = said.Target is { } at && targets[at] is var picked && (picked.Member is not null || !request.ForProject) ? picked.Shown.Title : null;
            _ended?.Invoke(new SaveEnd(prompt.Identity.Agent, prompt.Field, item ?? prompt.Place, problem, !lifetime.IsLive, item is null && prompt.ForProject));
            return reply;
        }

        if (!lifetime.IsLive || waiting.IsCancellationRequested)
        {
            return said.Answer == ApprovalAnswer.ApprovedOnce ? Ended(Withdrawn(lifetime), SaveEnd.Withdrawn(lifetime, waiting)) : Withdrawn(lifetime);
        }

        if (said is not { Answer: ApprovalAnswer.ApprovedOnce, Target: { } index })
        {
            var why = said.Answer switch
            {
                ApprovalAnswer.Denied => "a person did not save the value the agent supplied",
                ApprovalAnswer.Cooldown => "the same request was refused a moment ago",
                ApprovalAnswer.TimedOut => "nobody answered inside the window",
                ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
                ApprovalAnswer.Cancelled => "the agent gave up before anybody answered",
                ApprovalAnswer.NoChannel => "there was nowhere to show a person the value",
                _ => "asking a person went wrong",
            };

            _narrate?.Invoke($"saved nothing at {where} for {prompt.Client}: {why}");
            return Refused(said.Answer.ToAuditMethod(), why);
        }

        if (cancellationToken.IsCancellationRequested || !lifetime.TryCommitAfter(waiting))
        {
            return Ended(Withdrawn(lifetime), SaveEnd.Withdrawn(lifetime, waiting));
        }

        var chosen = targets[index];
        string? refusal = null;
        var isOutdated = false;
        var made = isAsked
            ? new SaveReply(AuditDecision.Granted, AuditMethod.Prompt, "a person saved the value the agent supplied, marked as supplied by it; it was not sent back") { Replaced = chosen.Shown.Replaces }
            : new SaveReply(AuditDecision.Granted, AuditMethod.Allowed, $"saved without asking, marked as supplied by the agent: the person {SettingWords.Decided(decided)}") { Decided = AuditDecider.Of(decided) };

        var written = LoggedWrite.Run(
            _write,
            lifetime,
            open =>
            {
                try
                {
                    // The person chose that item because the stage held the variable nowhere.
                    if (chosen.Member is not null && EnvResolution.SourcesOf(open, request.Project, request.Environment).Any(source => string.Equals(source.Key, request.Key, StringComparison.Ordinal)))
                    {
                        refusal = "it was given a value while they were asked";
                        return false;
                    }

                    // Nobody was asked about replacing a value, so one that is there by now is asked about.
                    if (isOutdated = ValueSaves.HasChangedSince(open, request, check, scene) || (!isAsked && ValueSaves.Check(open, request, scene).Replaces))
                    {
                        return false;
                    }

                    var result = chosen.Member is { } member
                        ? TerminalEdits.Apply(open, new EnvSetKey(request.Project, request.Environment, request.Key, TerminalEdit.PathOf(member), NewSecret.Of(value)), scene, shown: null)
                        : ValueSaves.Apply(open, request, check, value, scene);

                    if (result.Refusal is { } refused)
                    {
                        refusal = SessionEditor.Said(refused);
                        return false;
                    }

                    var saved = chosen.Member ?? holder;
                    open.MarkSuppliedBy(saved, request.Named, new TypedMark(AgentNames.IsNamed(request.ClientLabel) ? request.ClientLabel : string.Empty, prompt.Client, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)));
                    made = made with
                    {
                        Where = TerminalEdit.PathOf(saved),
                        Item = open.EntryUuid(saved),
                        Reference = request.ForProject ? SessionValues.ReferenceOf(open, request.Project, request.Key, TerminalEdit.PathOf(saved)) : null,
                    };
                    return true;
                }
                catch (VaultException failure)
                {
                    refusal = failure.Message;
                    return false;
                }
            },
            () => record(made));

        if (isOutdated)
        {
            return await DecideAsync(request, connectionId, lifetime, decider, record, waiting, cancellationToken).ConfigureAwait(false);
        }

        if (refusal is not null || written.Late)
        {
            var changed = refusal ?? "the vault changed while they were asked";
            return Ended(Refused(AuditMethod.VaultChanged, isAsked ? $"a person chose to save the value, and then: {changed}" : $"it wasn't saved: {refusal ?? "the vault changed"}"), refusal ?? "the vault changed while you were asked");
        }

        if (written.Unrecorded)
        {
            _narrate?.Invoke($"saved nothing at {where}: {LoggedWrite.Unrecorded}");
            return Ended(Refused(AuditMethod.Failed, LoggedWrite.Unrecorded), LoggedWrite.Unrecorded);
        }

        if (!written.Made)
        {
            _narrate?.Invoke($"saved nothing at {where}: {written.SaveReason}");
            var chose = isAsked ? "a person chose to save the value" : "the value was to be saved without asking";
            var after = written.Recorded ? $"{chose}, and it was recorded and then not saved, so it was not made" : $"{chose}, and the vault was not saved";
            return Ended(Refused(written.SaveMethod, $"{after}: {written.SaveReason}"), written.SaveReason);
        }

        _narrate?.Invoke($"saved {prompt.Field} from {prompt.Client} at {made.Where}, marked as supplied by it");
        return Ended(made with { Recorded = true }, null);
    }

    /// <summary>
    /// Where the value may go: the place the request names first, as a save there is checked, then, for a project's variable the stage
    /// holds nowhere yet, the stage's other items the agent can see that have no field of that name.
    /// </summary>
    private static List<(SuppliedTarget Shown, EntryName? Member)> Targets(SaveRequest request, Vault vault, SaveCheck check, EntryName holder, AgentAccess sight)
    {
        List<(SuppliedTarget Shown, EntryName? Member)> targets =
        [
            (new SuppliedTarget(
                check.Creates && request.ForProject ? string.Empty : TerminalEdit.PathOf(holder),
                EntryNameSanitizer.Sanitize(holder.Title).Text,
                holder.ShownFolder(),
                check.Creates,
                check.Replaces,
                check.Replaces ? ValueChanges.Of(vault, holder, request.Named) : string.Empty), null),
        ];

        if (!request.ForProject || check.Replaces || !EnvConvention.IsEnvNamedField(request.Key))
        {
            return targets;
        }

        var members = ProjectCatalog.Read(vault).Find(request.Project, request.Environment)?.Members ?? [];
        var shared = SessionValues.SharedNames(vault);

        foreach (var member in members)
        {
            if (targets.Count > _maximumOtherTargets
                || member == holder
                || shared.Contains(member)
                || ReservedGroups.IsReserved(member.GroupPath)
                || vault.Fields(member)?.Any(field => string.Equals(field.Name, request.Key, StringComparison.Ordinal)) != false
                || !sight.Permits(member, vault.Tags(member) ?? [], request.Key))
            {
                continue;
            }

            targets.Add((new SuppliedTarget(TerminalEdit.PathOf(member), EntryNameSanitizer.Sanitize(member.Title).Text, member.ShownFolder(), Creates: false, Replaces: false), member));
        }

        return targets;
    }
}
