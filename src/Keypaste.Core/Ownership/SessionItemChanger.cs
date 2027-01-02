using System.Globalization;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Clients;
using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// Checks an agent's change against the item's rules before prompting. The needs-update tag needs a prompt only from a program no yes counts for, one without a name too.
/// </summary>
/// <remarks>
/// Ordered as <see cref="SessionSaver"/> is: the item is resolved and checked before anyone is asked, only where the agent's
/// bridge reaches it whole, and checked again before it is written, so a vault that changed meanwhile changes nothing. An asked
/// change is Allow once only, and a refused one holds the same item back for a minute (T-11); the tag puts nothing
/// to the person, so it neither waits for a hold nor starts one. A change is written only while the unlock it was asked under is
/// live, its line is written before the vault is saved, and one whose line or save fails is taken back out of the open vault.
/// </remarks>
public sealed class SessionItemChanger
{
    private static readonly TimeSpan _tagInterval = TimeSpan.FromMinutes(1);

    private readonly ApprovalGate _gate;
    private readonly Func<SessionLifetime, Vault?> _unlockedFor;
    private readonly Func<SessionLifetime, Func<Vault, bool>, AgentSave> _write;
    private readonly TimeProvider _clock;
    private readonly Action<string>? _narrate;
    private readonly Lock _tagTurnsLock = new();
    private readonly Dictionary<string, TagTurn> _tagTurns = new(StringComparer.OrdinalIgnoreCase);

    internal SessionItemChanger(
        ApprovalGate gate,
        Func<SessionLifetime, Vault?> unlockedFor,
        Func<SessionLifetime, Func<Vault, bool>, AgentSave> write,
        TimeProvider clock,
        Action<string>? narrate)
    {
        _gate = gate;
        _unlockedFor = unlockedFor;
        _write = write;
        _clock = clock;
        _narrate = narrate;
    }

    /// <summary>Decides one request: resolves and checks the item, asks the person unless the change is unasked, then records the change and saves it.</summary>
    /// <param name="request">The request, already admitted to <paramref name="lifetime"/>.</param>
    /// <param name="asker">Who asks.</param>
    /// <param name="lifetime">The unlock it was asked under.</param>
    /// <param name="decider">Says what the agent may do, read again each time.</param>
    /// <param name="record">Writes the line of a change about to be saved, answering whether it was written.</param>
    /// <param name="waiting">The lifetime's <see cref="SessionLifetime.Waiting"/> as the request began.</param>
    /// <param name="cancellationToken">Withdraws the question when the agent stops waiting, the vault is locked or it is reloaded.</param>
    /// <param name="allowed">What the person allowed, when they answered and the request is decided from the start again; it counts only while it is the same question.</param>
    /// <returns>Whether it was made, with the item it named once resolved, and whether its line is already written.</returns>
    internal async ValueTask<Decided> DecideAsync(
        ItemChangeRequest request,
        AskingAgent asker,
        SessionLifetime lifetime,
        ApproverHandler decider,
        Func<Decided, bool> record,
        CancellationToken waiting,
        CancellationToken cancellationToken,
        PersonsYes? allowed = null)
    {
        if (ItemChangeRules.Check(request, out var change) is { } problem)
        {
            return Refused(AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}");
        }

        // Before the vault is read, since the answer to whether it is still the person's tool is kept in it.
        var unread = await decider.AccessAsync(asker, request.Exposure, cancellationToken).ConfigureAwait(false);

        if (unread.Access is not { } access)
        {
            return !lifetime.IsLive || waiting.IsCancellationRequested ? Withdrawn(lifetime, null, null) : Refused(unread.Refusal!.Method, unread.Refusal.Reason);
        }

        if (_unlockedFor(lifetime) is not { } vault)
        {
            return Refused(AuditMethod.VaultLocked, "no vault is unlocked");
        }

        if (vault.WriteBlock is { } block)
        {
            return Refused(AuditMethod.Failed, $"{VaultWriteBlocks.Why(block)}, so nothing is changed");
        }

        switch (vault.SaveState().Status)
        {
            case VaultSaveStatus.ChangedOnDisk:
                return Refused(AuditMethod.VaultChanged, "another program changed the vault since it was opened here, so nothing is changed until it is reloaded");
            case VaultSaveStatus.Unsaved:
                return Refused(AuditMethod.VaultChanged, "the vault holds a change that is not saved yet");
            case VaultSaveStatus.Unreadable:
                return Refused(AuditMethod.Failed, "the vault's file could not be read to compare");
        }

        var source = new VaultCredentialSource(() => vault, _clock);

        if (!source.TryResolve(request.Entry, out var name, out var failure))
        {
            IReadOnlyList<EntryName> seen = failure == CredentialFailure.Ambiguous ? ((ICredentialSource)source).Seen(request.Entry, access) : [];

            if (seen is [var only])
            {
                name = only;
            }
            else
            {
                return failure switch
                {
                    CredentialFailure.Ambiguous when seen.Count > 0 => Refused(AuditMethod.InvalidRequest, "more than one item answers to that path; name the item by the id find gives it"),
                    CredentialFailure.Ambiguous => new(Unfound.ItemChange(Unfound.Missing("more than one item answers to that path, and the agent finds none of them"))),
                    CredentialFailure.VaultLocked => Refused(AuditMethod.VaultLocked, "no vault is unlocked"),
                    CredentialFailure.NotFound => new(Unfound.ItemChange(Unfound.Missing("no item answers to that handle or path"))),
                    _ => Refused(AuditMethod.VaultChanged, "the vault could not be read as its file holds it"),
                };
            }
        }

        // The re-check that makes a handle safe, and stricter than a request for a value: a reach through a project tag
        // shows only an item's project variables, which is not the item, so it changes nothing.
        switch (access.Reach(name, vault.Tags(name) ?? []))
        {
            case ExposureReach.None or ExposureReach.ProjectFields or ExposureReach.SomeFields:
                return new(Unfound.ItemChange(access.WhyUnseen(name, vault.Tags(name) ?? [], SaveRequestRules.Password)));
        }

        var zone = _clock.LocalTimeZone;
        ItemChangeCheck check;

        try
        {
            check = ItemChanges.Check(vault, name, change, access.KnownAs, zone);
        }
        catch (VaultException failed)
        {
            return Refused(AuditMethod.InvalidRequest, failed.Message);
        }

        var where = TerminalEdit.PathOf(name);

        if (check.Refusal is { } refusal || check.Item is not { } item)
        {
            return Refused(AuditMethod.InvalidRequest, check.Refusal ?? "no item answers to that name", where);
        }

        var what = change.Kind switch { ItemChangeKind.MoveToTrash => AskedFor.Trash, ItemChangeKind.Delete => AskedFor.DeleteForever, ItemChangeKind.MarkExpired => AskedFor.Expire, ItemChangeKind.ClearNeedsUpdate => AskedFor.ClearForUpdate, _ => AskedFor.MarkForUpdate };
        var standing = decider.StandingOf(access, Stands);
        var decided = decider.DecideItem(access, what, name with { Uuid = item.Uuid });

        // A change to the whole item is a change to what of it the agent can't find.
        if (decided.IsOutOfSight)
        {
            return new(Unfound.ItemChange(access.WhyUnseen(name, vault.Tags(name) ?? [], decided.Asked!)));
        }

        if (decided.Rule == AccessRule.Block)
        {
            return Refused(AuditMethod.Blocked, ApproverHandler.Blocked(decided), where, item.Uuid) with { By = AuditDeciders.Of(decided) };
        }

        string says;
        Decided made;
        var asks = change.Asks || !access.HasItsYeses;

        var client = ConnectedClient.Named(request.ClientLabel, request.ClientName);

        if (asks)
        {
            says = $"{ItemChangeRules.Says(change, EntryName.Shown(item))} for {client}";
            var keys = decider.KeysOf(access, item, SaveRequestRules.Password, new RuledType(FieldType.Secret), isNotSecret: false);
            var question = decider.Question(access, what, [keys[0]], new Requester(request.ClientName, request.ClientLabel, request.Reason));
            question = question with { Ask = question.Ask with { Expires = change.Expires }, Standing = standing, DecidedBy = AgentQuestion.SettingsOf([decided]) };

            if (allowed is not null && allowed.Question.IsSame(question))
            {
                made = new Decided(new ItemChangeReply(AuditDecision.Granted, AuditMethod.Prompt, $"a person allowed it: {ItemChangeRules.Says(change, EntryName.Shown(item))}") { Item = where }, where, item.Uuid);
            }
            else if (decided.Rule == AccessRule.Allow)
            {
                says += ", unasked";
                made = new Decided(new ItemChangeReply(AuditDecision.Granted, AuditMethod.Allowed, $"done without asking: the person {SettingWords.Decided(decided)}") { Item = where }, where, item.Uuid) { By = AuditDeciders.Of(decided) };
            }
            else
            {
                var use = ApprovalGate.UseOf(asker.Window, "change", what.ToString(), EntryHandle.For(item));
                var said = await _gate.AskAsync(use, question, cancellationToken).ConfigureAwait(false);

                if (!lifetime.IsLive || waiting.IsCancellationRequested)
                {
                    return Withdrawn(lifetime, where, item.Uuid);
                }

                if (said.Answer == ApprovalAnswer.SettingsChanged)
                {
                    return await DecideAsync(request, asker, lifetime, decider, record, waiting, cancellationToken).ConfigureAwait(false);
                }

                if (said.Allows)
                {
                    // From the start again, by the rules and the vault as they are now.
                    return await DecideAsync(request, asker, lifetime, decider, record, waiting, cancellationToken, new PersonsYes(question, said)).ConfigureAwait(false);
                }

                var why = said.Answer switch
                {
                    ApprovalAnswer.Denied => "a person did not allow the change",
                    ApprovalAnswer.Cooldown => _gate.RefusedLately(use, "the same change to this item"),
                    ApprovalAnswer.TimedOut => "nobody answered inside the window",
                    ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
                    ApprovalAnswer.Cancelled => ApprovalAnswers.StoppedWaiting,
                    ApprovalAnswer.NoChannel => "there was nowhere to ask a person",
                    _ => "asking a person went wrong",
                };

                _narrate?.Invoke($"did not {says}: {why}");
                return Refused(said.Answer.ToAuditMethod(), why, where, item.Uuid);
            }
        }
        else
        {
            if (!TryTakeTagTurn(EntryHandle.For(item), out var until, out var recordsRefusal))
            {
                var held = $"{ItemChangeRules.NeedsUpdateTag} on {access.Told(name, vault.Tags(name) ?? [])} changed less than a minute ago; try again after {MinuteAfter(until, zone)}";

                if (recordsRefusal)
                {
                    _narrate?.Invoke($"did not change {where} for {request.ClientLabel ?? request.ClientName}: {held}");
                }

                return Refused(AuditMethod.Cooldown, held, where, item.Uuid) with { Unrecorded = !recordsRefusal };
            }

            var shown = EntryName.Shown(item);

            says = $"{ItemChangeRules.Says(change, shown)} for {client}, unasked";
            made = new Decided(new ItemChangeReply(AuditDecision.Granted, AuditMethod.Allowed, $"an agent may do this without asking: {ItemChangeRules.Says(change, shown)}") { Item = where }, where, item.Uuid);
        }

        Decided? done = null;

        try
        {
            return done = Commit();
        }
        finally
        {
            if (!asks && done?.Recorded != true)
            {
                GiveBackTagTurn(EntryHandle.For(item));
            }
        }

        // Judged on the item as it was named, by what decides now.
        Standing Stands(AgentAccess now) =>
            now.Reach(name, vault.Tags(name) ?? []) is ExposureReach.None or ExposureReach.ProjectFields or ExposureReach.SomeFields
                ? Standing.Refused(now.WhyUnseen(name, vault.Tags(name) ?? [], SaveRequestRules.Password))
                : Standing.Of([decider.DecideItem(now, what, name with { Uuid = item.Uuid })]);

        Decided Commit()
        {
            if (cancellationToken.IsCancellationRequested || !lifetime.TryCommitAfter(waiting))
            {
                return Withdrawn(lifetime, where, item.Uuid);
            }

            string? late = null;
            LoggedAs? stopped = null;
            var written = LoggedWrite.Run(
                _write,
                lifetime,
                open => (stopped = standing().Stops) is null && (late = ItemChanges.Apply(open, change, access.KnownAs, check, _clock.GetUtcNow(), zone)) is null,
                () => record(made));
            var allowed = made.By is null && asks ? "a person allowed the change" : "the change was checked";

            if (stopped is not null)
            {
                return new(Unfound.ItemChange(stopped));
            }

            if (written.Late)
            {
                return Refused(AuditMethod.VaultChanged, $"{allowed}, and then: {late}", where, item.Uuid);
            }

            if (written.Unrecorded)
            {
                _narrate?.Invoke($"did not {says}: {LoggedWrite.Unrecorded}");
                return Refused(AuditMethod.Failed, LoggedWrite.Unrecorded, where, item.Uuid);
            }

            if (!written.Made)
            {
                _narrate?.Invoke($"did not {says}: {written.SaveReason}");
                var after = written.Recorded ? "the change was recorded and then not saved, so it was not made" : $"{allowed}, and the vault was not saved";
                return Refused(written.SaveMethod, $"{after}: {written.SaveReason}", where, item.Uuid);
            }

            _narrate?.Invoke($"{says}: done");
            return made with { Recorded = true };
        }
    }

    /// <summary>Takes the item's one tag change of the minute, or says until when another holds it and whether this refusal is the minute's one recorded.</summary>
    /// <remarks>Held per item, not per agent, since a bridge's label is its own claim and two agents would otherwise take turns.</remarks>
    private bool TryTakeTagTurn(string item, out DateTimeOffset until, out bool recordsRefusal)
    {
        var now = _clock.GetUtcNow();

        lock (_tagTurnsLock)
        {
            foreach (var (held, turn) in _tagTurns)
            {
                if (turn.Taken + _tagInterval <= now)
                {
                    _tagTurns.Remove(held);
                }
            }

            if (_tagTurns.TryGetValue(item, out var taken))
            {
                until = taken.Taken + _tagInterval;
                recordsRefusal = !taken.RefusalRecorded;
                _tagTurns[item] = taken with { RefusalRecorded = true };
                return false;
            }

            _tagTurns[item] = new TagTurn(now, RefusalRecorded: false);
            until = now;
            recordsRefusal = false;
            return true;
        }
    }

    private void GiveBackTagTurn(string item)
    {
        lock (_tagTurnsLock)
        {
            _tagTurns.Remove(item);
        }
    }

    /// <summary>The first whole minute, in the person's time, at or after <paramref name="until"/>, as <c>HH:mm</c>.</summary>
    private static string MinuteAfter(DateTimeOffset until, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(until, zone);
        var minute = new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, local.Offset);
        return (minute < local ? minute.AddMinutes(1) : minute).ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static Decided Withdrawn(SessionLifetime lifetime, string? where, string? item) =>
        lifetime.IsLive
            ? Refused(AuditMethod.VaultChanged, $"{lifetime.WithdrawnBecause} before this was changed", where, item)
            : Refused(AuditMethod.VaultLocked, Agents.AgentSave.LockedFirst.Reason, where, item);

    private static Decided Refused(AuditMethod method, string reason, string? where = null, string? item = null) =>
        new(new ItemChangeReply(AuditDecision.Denied, method, reason), where, item);

    /// <summary>When an item's tag change of the minute was taken, and whether a refusal it held back is recorded yet.</summary>
    private readonly record struct TagTurn(DateTimeOffset Taken, bool RefusalRecorded);

    /// <summary>The reply, and the item it resolved to for the owner's line.</summary>
    /// <param name="Reply">What the agent is told.</param>
    /// <param name="Resolved">The item's path once resolved, or null.</param>
    /// <param name="Item">The item's UUID as hex once resolved, or null.</param>
    internal sealed record Decided(ItemChangeReply Reply, string? Resolved = null, string? Item = null)
    {
        /// <summary>Whether its line was written before the save it records, so no other is written for it.</summary>
        public bool Recorded { get; init; }

        /// <summary>What settled it where no person did, or null.</summary>
        public AuditDecider? By { get; init; }

        /// <summary>Whether no line is written for it, as for a tag refusal repeated within the minute of the one recorded.</summary>
        public bool Unrecorded { get; init; }
    }
}
