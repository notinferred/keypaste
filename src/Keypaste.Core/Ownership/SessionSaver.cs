using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Clients;
using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// Saves a value at the place an agent named, in the owner's own unlocked vault and under the owner's claim: one the person types for it,
/// marked as typed for that agent, or one the agent sends, marked as supplied by it. The agent learns only whether it was saved.
/// </summary>
/// <remarks>
/// The place is checked before anyone is asked, and only where the agent's bridge can see it, and checked again before it is
/// written, so a vault that changed meanwhile saves nothing. A refused request holds the same place back for a
/// minute (THREATS.md T-11). Where the person lets the agent save without asking, a value that is there is still never replaced by that: it
/// is asked about, one that appeared meanwhile too (THREATS.md T-79). A value is written only while the unlock it was asked under is live, its line is written before the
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
    /// <param name="asker">Who asks.</param>
    /// <param name="lifetime">The unlock it was asked under.</param>
    /// <param name="record">Writes the line of a save about to be made, answering whether it was written.</param>
    /// <param name="waiting">The lifetime's <see cref="SessionLifetime.Waiting"/> as the request began.</param>
    /// <param name="decider">Says what the agent may do, read again each time.</param>
    /// <param name="cancellationToken">Withdraws the question when the agent stops waiting, the vault is locked or it is reloaded.</param>
    /// <param name="offer">Another environment's value the person may use for one they are asked to type, or null.</param>
    /// <param name="cooldownKey">What a refusal holds back for a minute, or null for the same key at the same place alone.</param>
    /// <param name="allowed">What the person allowed, when they answered and the request is decided from the start again; it counts only while it is the same question.</param>
    /// <returns>Whether it was saved, and whether its line is already written.</returns>
    internal async ValueTask<SaveReply> DecideAsync(
        SaveRequest request,
        AskingAgent asker,
        SessionLifetime lifetime,
        ApproverHandler decider,
        Func<SaveReply, bool> record,
        CancellationToken waiting,
        CancellationToken cancellationToken,
        OtherValue? offer = null,
        string? cooldownKey = null,
        PersonsYes? allowed = null)
    {
        if (SaveRequestRules.Check(request) is { } problem)
        {
            return Refused(AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}");
        }

        // Before the vault is read, since the answer to whether it is still the person's tool is kept in it.
        var unread = await decider.AccessAsync(asker, request.Exposure, cancellationToken).ConfigureAwait(false);

        if (unread.Access is not { } access)
        {
            return !lifetime.IsLive || waiting.IsCancellationRequested ? Withdrawn(lifetime) : Refused(unread.Refusal!.Method, unread.Refusal.Reason);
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

        var scene = new EditScene(_clock.GetUtcNow());
        var place = request.ForProject ? access.Linked.PlaceNamed(request.Project, request.Environment) : null;
        SaveCheck check = new();
        string? unsavable = null;

        try
        {
            check = ValueSaves.Check(vault, request, scene);
            unsavable = check.Refusal is { } refusal ? SessionEditor.Said(refusal) : null;
        }
        catch (VaultException failure)
        {
            unsavable = failure.Message;
        }

        if (check.IsOfTheRequest && unsavable is not null)
        {
            return Refused(AuditMethod.InvalidRequest, unsavable);
        }

        // The same check a request for the value would meet, on the item that will hold it, so an agent cannot plant a value
        // where it could not see one. A hidden one is asked about as one that isn't there, so asking doesn't tell them apart (T-4).
        var isHidden = false;
        AccessStatement? hiddenBy = null;

        if (Unseen(vault, request, access, place) is { } unseen)
        {
            var refused = unseen.IsThere ? access.WhyRefused(request.Supplied ? AskedFor.Save : AskedFor.Add, unseen.Item, unseen.Tags, request.Named, place) : access.WhyUnseen(unseen.Item, unseen.Tags, request.Named, place);

            if (refused is not null)
            {
                return Unfound.Save(refused);
            }

            isHidden = true;
            hiddenBy = access.LeftOutBy(unseen.Item, unseen.Tags, request.Named);
            check = new SaveCheck { Holder = NewPlace(vault, request), HolderTags = place?.Tags ?? [], Creates = true };
        }
        else if (unsavable is not null)
        {
            return Refused(AuditMethod.InvalidRequest, unsavable);
        }

        if (check.Holder is not { } holder)
        {
            return Unfound.Save(Unfound.Missing("nothing in the vault holds that field"));
        }

        if (!isHidden && !access.Permits(holder, check.HolderTags, request.Named, place))
        {
            return Unfound.Save(access.WhyUnseen(holder, check.HolderTags, request.Named, place));
        }

        if (check.Creates && SaveRequestRules.NameRefusal(holder) is { } named)
        {
            return Refused(AuditMethod.InvalidRequest, named);
        }

        // Whether it replaces a value is what the vault holds, whatever the agent says or leaves out.
        var asked = request.Supplied ? AskedFor.Save : AskedFor.Add;
        var item = isHidden ? new EntryName(holder.GroupPath, Guid.NewGuid().ToString("N")) : check.Creates ? holder with { Uuid = null } : holder;
        var decided = decider.Decide(access, asked, item, RequestSubject.OfField(request.Named), place, check.Replaces);

        if (decided.IsOutOfSight)
        {
            return Unfound.Save(access.WhyUnseen(holder, check.HolderTags, request.Named, place));
        }

        if (decided.Rule == AccessRule.Block)
        {
            return Refused(AuditMethod.Blocked, ApproverHandler.Blocked(decided)) with { Decided = AuditDeciders.Of(decided) };
        }

        var where = request.ForProject ? request.Where : TerminalEdit.PathOf(holder);
        var client = ConnectedClient.Named(request.ClientLabel, request.ClientName);
        var question = decider.Question(access, asked, [decider.KeysOf(access, item, request.Named, decided, place)[0] with { Title = holder.Title }], new Requester(request.ClientName, request.ClientLabel, request.Reason));
        question = question with { Ask = question.Ask with { KeyHasValue = check.Replaces, Address = check.Address, IssuedBy = KnownServices.OfVariable(request.Named), AlsoIn = check.Replaces || isHidden ? null : offer?.Environment, HiddenKeyExists = isHidden }, OtherValue = check.Replaces || isHidden ? null : offer?.Read, CanGoThrough = request.Supplied && !check.Replaces && !isHidden, Standing = decider.StandingOf(access, Stands), DecidedBy = isHidden && hiddenBy is not null ? [hiddenBy] : AgentQuestion.SettingsOf([decided]) };

        var isAllowed = !isHidden && allowed is not null && allowed.Question.IsSame(question);
        var isAsked = isAllowed || !request.Supplied || isHidden || check.Replaces || decided.Rule != AccessRule.Allow;

        EditResult? applied = null;

        SaveReply Ended(SaveReply reply, string? problem)
        {
            _ended?.Invoke(new SaveEnd(
                client,
                EntryNameSanitizer.Sanitize(request.Named).Text,
                EntryNameSanitizer.Sanitize(request.ForProject ? $"{request.Project} {request.Environment}" : holder.Title).Text,
                problem,
                !lifetime.IsLive,
                request.ForProject)
            {
                Folder = !request.ForProject && question.Ask.Keys[0].HasNamesake ? EntryNameSanitizer.SanitizePath(question.Ask.Keys[0].SaidToBeIn).Text : null,
                HistoryDropped = problem is null && applied?.DoneIn(_unlockedFor(lifetime))?.HistoryDropped == true,
            });
            return reply with { IsTold = true };
        }

        if (isAsked && !isAllowed)
        {
            string[] cooldownKeys = [cooldownKey ?? $"save\0{where}\0{request.Named}"];
            var said = await _gate.AskAsync(cooldownKeys, question, cancellationToken, asker.Key).ConfigureAwait(false);

            if (!lifetime.IsLive || waiting.IsCancellationRequested)
            {
                return said.Allows ? Ended(Withdrawn(lifetime), SaveEnd.Withdrawn(lifetime, waiting)) : Withdrawn(lifetime);
            }

            if (said.Answer == ApprovalAnswer.SettingsChanged)
            {
                return await DecideAsync(request, asker, lifetime, decider, record, waiting, cancellationToken, offer, cooldownKey).ConfigureAwait(false);
            }

            if (said.Allows)
            {
                // From the start again, by the rules and the vault as they are now.
                var ended = await DecideAsync(request, asker, lifetime, decider, record, waiting, cancellationToken, offer, cooldownKey, new PersonsYes(question, said)).ConfigureAwait(false);
                return ended.IsTold ? ended : Ended(ended, ended.Reason);
            }

            var why = said.Answer switch
            {
                ApprovalAnswer.Denied when isHidden => "a person was asked about a key that exists and is hidden from this agent, and nothing was saved",
                ApprovalAnswer.Denied => request.Supplied ? "a person did not save the value the agent supplied" : "a person did not save a value there",
                ApprovalAnswer.Cooldown => _gate.RefusedLately(cooldownKeys),
                ApprovalAnswer.TimedOut => "nobody answered inside the window",
                ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
                ApprovalAnswer.Cancelled => ApprovalAnswers.StoppedWaiting,
                ApprovalAnswer.NoChannel => "there was nowhere to ask a person",
                _ => "asking a person went wrong",
            };

            _narrate?.Invoke($"saved nothing at {where} for {client}: {why}");
            return Refused(said.Answer.ToAuditMethod(), why) with { IsTold = true };
        }

        if (cancellationToken.IsCancellationRequested || !lifetime.TryCommitAfter(waiting))
        {
            return Ended(Withdrawn(lifetime), SaveEnd.Withdrawn(lifetime, waiting));
        }

        var value = request.Value ?? allowed?.Answer.TakeValue() ?? string.Empty;
        var isOutdated = false;
        string? unsaved = null;
        var made = !isAsked ? new SaveReply(AuditDecision.Granted, AuditMethod.Allowed, $"saved without asking, marked as supplied by the agent: the person {SettingWords.Decided(decided)}") { Decided = AuditDeciders.Of(decided) }
            : request.Supplied ? new SaveReply(AuditDecision.Granted, AuditMethod.Prompt, $"{allowed!.Approved}, and the value the agent supplied is saved, marked as supplied by it; it was not sent back")
            : new SaveReply(AuditDecision.Granted, AuditMethod.Prompt, "a person entered a value and the vault holds it; the agent was not given it");
        made = made with { Where = where, Replaced = check.Replaces };

        var written = LoggedWrite.Run(
            _write,
            lifetime,
            open =>
            {
                try
                {
                    // What is there by now is what the person was asked about, or it is asked about; what is set by now may refuse it.
                    if (isOutdated = question.Standing().Stops is not null || ValueSaves.HasChangedSince(open, request, check, scene) || ValueSaves.Check(open, request, scene).Replaces != check.Replaces)
                    {
                        return false;
                    }

                    applied = ValueSaves.Apply(open, request, check, value, scene, access.KnownAs);

                    if (applied.Refusal is { } refused)
                    {
                        unsaved = SessionEditor.Said(refused);
                        return false;
                    }

                    // Unmarked, the value would be taken for the person's own, so it is not written at all (T-77).
                    TypedMark mark = new(access.KnownAs ?? string.Empty, client, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime));

                    if (request.Supplied)
                    {
                        open.MarkSuppliedBy(holder, request.Named, mark);
                    }
                    else if (question.OtherValue is { } other && string.Equals(other(), value, StringComparison.Ordinal))
                    {
                        made = made with { Reused = true, Reason = "a person chose another environment's value for this one, which the vault now holds; the agent was not given it" };
                    }
                    else
                    {
                        open.MarkTypedFor(holder, request.Named, mark);
                    }

                    made = made with
                    {
                        Where = TerminalEdit.PathOf(holder),
                        Reference = request.ForProject ? SessionValues.ReferenceOf(open, request.Project, request.Key, TerminalEdit.PathOf(holder)) : null,
                        Item = open.EntryUuid(holder),
                    };
                    return true;
                }
                catch (VaultException failure)
                {
                    unsaved = failure.Message;
                    return false;
                }
            },
            () => record(made));

        if (isOutdated)
        {
            return await DecideAsync(request, asker, lifetime, decider, record, waiting, cancellationToken, offer, cooldownKey).ConfigureAwait(false);
        }

        if (unsaved is not null || written.Late)
        {
            unsaved ??= "the vault changed meanwhile";
            return Ended(Refused(AuditMethod.VaultChanged, isAsked ? $"a person allowed the save, and then: {unsaved}" : $"it wasn't saved: {unsaved}"), unsaved);
        }

        if (written.Unrecorded)
        {
            _narrate?.Invoke($"saved nothing at {where}: {LoggedWrite.Unrecorded}");
            return Ended(Refused(AuditMethod.Failed, LoggedWrite.Unrecorded), LoggedWrite.Unrecorded);
        }

        if (!written.Made)
        {
            _narrate?.Invoke($"saved nothing at {where}: {written.SaveReason}");
            var allowedBy = isAsked ? "a person allowed the save" : "the value was to be saved without asking";
            var after = written.Recorded ? $"{allowedBy}, and it was recorded and then not saved, so it was not made" : $"{allowedBy}, and the vault was not saved";
            return Ended(Refused(written.SaveMethod, $"{after}: {written.SaveReason}"), written.SaveReason);
        }

        _narrate?.Invoke(request.Supplied ? $"saved {EntryNameSanitizer.Sanitize(request.Named).Text} from {client} at {made.Where}, marked as supplied by it" : $"saved {EntryNameSanitizer.Sanitize(request.Named).Text} at {where} for {client}; the agent was not given it");
        return Ended(made with { Recorded = true }, null);

        // Only what asks for nothing but leave can go through: a value to type, one to replace or a key the agent can't see is always the person's.
        Standing Stands(AgentAccess now)
        {
            var nowAt = request.ForProject ? now.Linked.PlaceNamed(request.Project, request.Environment) : null;

            if (Unseen(vault, request, now, nowAt) is { } unseen)
            {
                return (unseen.IsThere ? now.WhyRefused(asked, unseen.Item, unseen.Tags, request.Named, nowAt) : now.WhyUnseen(unseen.Item, unseen.Tags, request.Named, nowAt)) is { } why ? Standing.Refused(why)
                    : isHidden ? Standing.Asked
                    : new(StandsAs.AskedOtherwise);
            }

            return isHidden ? new(StandsAs.AskedOtherwise)
                : Standing.Of([decider.Decide(now, asked, item, RequestSubject.OfField(request.Named), nowAt, check.Replaces)], mayGoThrough: request.Supplied && !check.Replaces);
        }
    }

    /// <summary>The first item a save at the request's place could concern that the agent can't see, and whether it is there: the ones holding the variable, or the item named.</summary>
    private static (EntryName Item, IReadOnlyList<string> Tags, bool IsThere)? Unseen(Vault vault, SaveRequest request, AgentAccess sight, AskedPlace? place)
    {
        // A path several items share says no one item's tags, so only the path itself can put it within reach.
        var shared = SessionValues.SharedNames(vault);

        List<(EntryName Item, IReadOnlyList<string> Tags, bool IsThere)> places =
        [
            .. from item in request.ForProject
                   ? EnvResolution.SourcesOf(vault, request.Project, request.Environment).Where(source => string.Equals(source.Key, request.Key, StringComparison.OrdinalIgnoreCase)).Select(source => source.Entry)
                   : [EntryName.Parse(request.Item)]
               let isShared = shared.Contains(item)
               let tags = isShared ? [] : vault.Tags(item)
               where isShared || tags is not null
               select (item, tags ?? [], true),
        ];

        if (places.Count == 0)
        {
            places.Add((NewPlace(vault, request), place?.Tags ?? [], false));
        }

        foreach (var each in places)
        {
            if (!sight.Permits(each.Item, each.Tags, request.Named, place))
            {
                return each;
            }
        }

        return null;
    }

    private static EntryName NewPlace(Vault vault, SaveRequest request) =>
        request.ForProject ? new EnvStore(vault).NewItemFor(request.Project, request.Key) : EntryName.Parse(request.Item);

    private static SaveReply Withdrawn(SessionLifetime lifetime) =>
        lifetime.IsLive
            ? Refused(AuditMethod.VaultChanged, $"{lifetime.WithdrawnBecause} before this was saved")
            : Refused(AuditMethod.VaultLocked, Agents.AgentSave.LockedFirst.Reason);

    private static SaveReply Refused(AuditMethod method, string reason) => new(AuditDecision.Denied, method, reason);
}

/// <summary>Another environment's value for a key that is asked for in one that has none.</summary>
/// <param name="Environment">The environment that has it.</param>
/// <param name="Read">Reads it once the person asks for it, or null when it is gone.</param>
internal sealed record OtherValue(string Environment, Func<string?> Read);
