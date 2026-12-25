using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>What the vault holds for a request for a value, read before anybody is asked; never a value.</summary>
/// <param name="Holding">Whether the stage or item holds it, another stage does, or nothing.</param>
public sealed record ValueSurvey(ValueHolding Holding)
{
    /// <summary>Why the request is refused before anybody is asked, or null.</summary>
    public string? Refusal { get; init; }

    /// <summary>How a refusal is recorded.</summary>
    public AuditMethod RefusalMethod { get; init; } = AuditMethod.InvalidRequest;

    /// <summary>The project, by its name now; empty for an item's field.</summary>
    public string Project { get; init; } = string.Empty;

    /// <summary>The stage; empty for an item's field.</summary>
    public string Stage { get; init; } = string.Empty;

    /// <summary>The variable, by its name now, or the field.</summary>
    public string Variable { get; init; } = string.Empty;

    /// <summary>For an item's field, the item's path; empty otherwise.</summary>
    public string Item { get; init; } = string.Empty;

    /// <summary>The item that holds it, when held.</summary>
    public EntryName? Holder { get; init; }

    /// <summary>The field that holds it there.</summary>
    public string HolderField { get; init; } = string.Empty;

    /// <summary>Another stage that holds it, when the stage asked for does not.</summary>
    public string? ReuseStage { get; init; }

    /// <summary>The item that holds it in <see cref="ReuseStage"/>.</summary>
    public EntryName? ReuseHolder { get; init; }

    /// <summary>Where a typed value may be saved.</summary>
    public IReadOnlyList<ValueSaveTarget> SaveTargets { get; init; } = [];

    /// <summary>The items outside the stage a link may put in it.</summary>
    public IReadOnlyList<ValueLinkTarget> LinkTargets { get; init; } = [];

    /// <summary>Whether it asks for an item's field.</summary>
    public bool ForField => Item.Length > 0;

    /// <summary>A survey that refuses.</summary>
    /// <param name="method">How the refusal is recorded.</param>
    /// <param name="reason">Why.</param>
    /// <returns>The survey.</returns>
    public static ValueSurvey Refused(AuditMethod method, string reason) => new(ValueHolding.Missing) { Refusal = reason, RefusalMethod = method };
}

/// <summary>One question for a value: the prompt, what the vault holds, the plan, and who it is held under.</summary>
/// <param name="Prompt">The prompt, before what is offered is added.</param>
/// <param name="Survey">What the vault holds.</param>
/// <param name="Plan">What the rules decided before anybody is asked.</param>
/// <param name="CooldownKey">What a refusal holds back for a minute.</param>
/// <param name="Asker">The agent whose request waits its turn, or null.</param>
/// <param name="DeniedKey">What a denial holds back until the vault locks.</param>
/// <param name="Reason">The agent's words, for a field's save request.</param>
/// <param name="ClientLabel">The bridge's label, which marks an item an agent's save created.</param>
internal sealed record ValueAsk(ValuePrompt Prompt, ValueSurvey Survey, ValuePlan Plan, string CooldownKey, string? Asker, string DeniedKey, string Reason, string? ClientLabel);

/// <summary>What one question for a value came to: the reply, its line already written, and a value typed with Use once.</summary>
/// <param name="Reply">The reply, never carrying a typed value.</param>
/// <param name="UseOnce">The value typed with Use once, for the caller to put into one command, or null.</param>
internal sealed record ValueDecided(ValueReply Reply, string? UseOnce)
{
    /// <summary>The suggestion the person chose with Use this, for the caller to release as an approved read; its line is not written yet.</summary>
    public ValueSuggestion? Chosen { get; init; }
}

/// <summary>
/// Puts a request for a value nobody holds to the person, in keypaste's prompt: another stage's value first where one is offered,
/// then the value prompt; and makes what they chose, a save, a link or another stage's value, in the owner's own vault under its claim.
/// </summary>
/// <remarks>
/// <para>
/// What the person types never leaves the owner except into one command: an agent's Use once is held (<see cref="HoldOneUse"/>) for
/// its next run, a run's or the hook's goes back into that one command's set. A save, a link and a reuse are asked every time, never
/// under a rule, and each line is written before the vault is saved; one whose line or save fails is taken back out of the open vault.
/// </para>
/// <para>
/// Every outcome's line is written here before anything is answered or used, naming where the value came from and never the value
/// (SECURITY.md law 3).
/// </para>
/// </remarks>
public sealed partial class SessionValues
{
    /// <summary>The most missing values one run or load asks about; more are refused, so one command cannot queue questions without end.</summary>
    public const int MaximumAskedPerRequest = 3;

    // The most items Save as a field… and Link list, so the prompt keeps its height.
    private const int _maximumTargets = 6;

    private readonly ApprovalGate _gate;
    private readonly Func<SessionLifetime, Func<Vault, bool>, AgentSave> _write;
    private readonly TimeProvider _clock;
    private readonly OneUseValues _oneUse;
    private readonly ValueDenials _denials = new();
    private readonly Action<string>? _narrate;
    private readonly Action<SaveEnd>? _ended;

    internal SessionValues(ApprovalGate gate, Func<SessionLifetime, Func<Vault, bool>, AgentSave> write, TimeProvider clock, Action<string>? narrate, Action<SaveEnd>? ended = null)
    {
        _gate = gate;
        _write = write;
        _clock = clock;
        _narrate = narrate;
        _ended = ended;
        _oneUse = new OneUseValues(clock);
    }

    /// <summary>When a name was denied in this unlock, which refuses it unasked for the same requester until the vault locks.</summary>
    /// <param name="key">The denied name's key.</param>
    /// <param name="lifetime">The unlock.</param>
    /// <returns>When it was denied, or null.</returns>
    public DateTimeOffset? DeniedAt(string key, string lifetime) => _denials.DeniedAt(key, lifetime);

    /// <summary>Ends the denials of one name, as Let it ask again does.</summary>
    /// <param name="where">Where the name was asked for.</param>
    /// <param name="variable">The name.</param>
    /// <param name="requester">Which requesters' denials end.</param>
    /// <param name="recorded">Records the end first; nothing ends when it cannot.</param>
    /// <returns>How many ended.</returns>
    public int ForgetDenials(string where, string variable, Func<string, bool> requester, Func<bool> recorded) =>
        _denials.Forget(where, variable, requester, recorded);

    /// <summary>Holds a value typed with Use once for the agent's next run of that stage, for this unlock.</summary>
    /// <param name="binding">The agent, project, stage and variable it is for.</param>
    /// <param name="value">The value.</param>
    /// <param name="lifetime">The unlock.</param>
    public void HoldOneUse(OneUseBinding binding, string value, string lifetime) => _oneUse.Hold(binding, value, lifetime);

    /// <summary>Takes the values held with Use once for an agent's run of a stage, which then hold them no longer.</summary>
    /// <returns>The values, none when none are held.</returns>
    public IReadOnlyList<EnvVariable> TakeOneUse(string agent, string project, string stage, string lifetime) =>
        _oneUse.TakeFor(agent, project, stage, lifetime);

    /// <summary>What a vault holds for a project's variable: in the stage, in another stage, or nowhere, and where it may go.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="variable">The variable.</param>
    /// <param name="variableId">The variable's ID from its reference, or empty.</param>
    /// <param name="exposure">What the asking agent may see, or null for a run or the hook.</param>
    /// <param name="writes">Whether this vault may be written for the request, false when its set comes from another vault.</param>
    /// <returns>The survey.</returns>
    public static ValueSurvey SurveyVariable(Vault vault, string project, string stage, string variable, string variableId, EntryExposure? exposure, bool writes = true)
    {
        if (variableId.Length > 0)
        {
            var snapshot = vault.ReadEnvSnapshot();
            var lookup = ProjectRecords.Locate(ProjectRecords.Parse(snapshot.Records), snapshot.Entries, variableId, project);

            switch (lookup.Kind)
            {
                case VariableLookupKind.Refused:
                    // An agent isn't told where the ID leads, which can be outside what it sees (T-4).
                    return ValueSurvey.Refused(exposure is null ? AuditMethod.InvalidRequest : AuditMethod.OutOfScope, $"the variable's ID cannot be followed: {lookup.Refusal}");
                case VariableLookupKind.Found:
                    (project, variable) = (lookup.Project!, lookup.Key!);
                    break;
            }
        }

        var shared = SharedNames(vault);

        // A shared name says no one item's tags, so only its path can put it within reach.
        bool Sees(EntryName item, string field) => exposure is null || EntryExposure.Permits(exposure.Reach(item, shared.Contains(item) ? [] : vault.Tags(item) ?? []), field);

        var survey = new ValueSurvey(ValueHolding.Missing) { Project = project, Stage = stage, Variable = variable };
        var held = Holder(vault, project, stage, variable);

        if (held is { } holder)
        {
            return Sees(holder.Entry, holder.Field)
                ? survey with { Holding = ValueHolding.Held, Holder = holder.Entry, HolderField = holder.Field }
                : ValueSurvey.Refused(AuditMethod.OutOfScope, "the variable is outside what this agent can see through this bridge");
        }

        if (!writes || vault.WriteBlock is not null)
        {
            return survey;
        }

        var catalog = ProjectCatalog.Read(vault);
        var stages = catalog.Find(project)?.Environments ?? [];

        // Offered, never assumed, never for a protected stage and never from one, whose value must not leak down; dev first, as the
        // stage a folder loads unless another is chosen.
        if (!EnvProfileNames.IsProtected(stage))
        {
            foreach (var other in stages
                .Where(environment => !string.Equals(environment.Name, stage, StringComparison.Ordinal) && !EnvProfileNames.IsProtected(environment.Name))
                .OrderBy(environment => string.Equals(environment.Name, EnvProfileNames.Default, StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(environment => environment.Name, StringComparer.Ordinal))
            {
                if (Holder(vault, project, other.Name, variable) is { } there && Sees(there.Entry, there.Field))
                {
                    survey = survey with { Holding = ValueHolding.HeldInOtherStage, ReuseStage = other.Name, ReuseHolder = there.Entry };
                    break;
                }
            }
        }

        ProjectTag.TryFor(project, stage, out var tag, out _);
        var home = new EnvStore(vault).NewItemFor(project, variable);
        List<ValueSaveTarget> saves = [];

        if (exposure is null || EntryExposure.Permits(exposure.Reach(home, vault.Tags(home) ?? [tag]), variable))
        {
            saves.Add(new ValueSaveTarget(string.Empty, EntryNameSanitizer.Sanitize(home.Title).Text, home.ShownFolder()));
        }

        // Another item in the stage holds a variable only by a name in capitals (EnvConvention.IsVariableField).
        if (EnvConvention.IsEnvNamedField(variable))
        {
            var members = stages.FirstOrDefault(environment => string.Equals(environment.Name, stage, StringComparison.Ordinal))?.Members ?? [];

            saves.AddRange(members
                .Where(member => member != home && !shared.Contains(member) && !ReservedGroups.IsReserved(member.GroupPath) && Sees(member, variable))
                .Take(_maximumTargets - 1)
                .Select(member => new ValueSaveTarget(TerminalEdit.PathOf(member), EntryNameSanitizer.Sanitize(member.Title).Text, member.ShownFolder())));
        }

        return survey with { SaveTargets = saves, LinkTargets = LinkTargets(vault, project, stage, variable, shared, Sees) };
    }

    /// <summary>What a vault holds for an item's field: held, or missing with the item as the one place to save it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="item">The item's path.</param>
    /// <param name="field">The field.</param>
    /// <param name="exposure">What the asking agent may see.</param>
    /// <returns>The survey.</returns>
    internal static ValueSurvey SurveyField(Vault vault, string item, string field, EntryExposure exposure)
    {
        var name = EntryName.Parse(item);

        if (ReservedGroups.IsReserved(name.GroupPath))
        {
            return ValueSurvey.Refused(AuditMethod.OutOfScope, "the item is in a group keypaste keeps for itself");
        }

        var entry = vault.Find(name);

        if (!EntryExposure.Permits(exposure.Reach(name, entry is null ? [] : vault.Tags(name) ?? []), field))
        {
            return ValueSurvey.Refused(AuditMethod.OutOfScope, "the place is outside what this agent can see through this bridge");
        }

        if (entry is null && SaveRequestRules.NameRefusal(name) is { } named)
        {
            return ValueSurvey.Refused(AuditMethod.InvalidRequest, named);
        }

        var survey = new ValueSurvey(ValueHolding.Missing) { Item = TerminalEdit.PathOf(name), Variable = field };
        var holds = entry is not null && (string.Equals(field, SaveRequestRules.Password, StringComparison.Ordinal)
            ? entry.Password.Length > 0
            : vault.Fields(name)?.Any(held => string.Equals(held.Name, field, StringComparison.Ordinal)) == true);

        return holds
            ? survey with { Holding = ValueHolding.Held, Holder = name, HolderField = field }
            : vault.WriteBlock is not null ? survey
            : survey with { SaveTargets = [new ValueSaveTarget(TerminalEdit.PathOf(name), EntryNameSanitizer.Sanitize(name.Title).Text, name.ShownFolder())] };
    }

    /// <summary>Puts the question to the person and makes what they chose, writing its line first.</summary>
    /// <param name="ask">The question.</param>
    /// <param name="lifetime">The unlock it is asked under.</param>
    /// <param name="record">Writes an outcome's line, with where the value came from, answering whether it was written.</param>
    /// <param name="waiting">The lifetime's <see cref="SessionLifetime.Waiting"/> as the request began.</param>
    /// <param name="cancellationToken">Withdraws the question.</param>
    /// <returns>The reply, recorded, and a Use once value for the caller.</returns>
    internal async ValueTask<ValueDecided> DecideAsync(
        ValueAsk ask,
        SessionLifetime lifetime,
        Func<ValueReply, string?, bool> record,
        CancellationToken waiting,
        CancellationToken cancellationToken)
    {
        var survey = ask.Survey;
        var prompt = ask.Prompt with
        {
            UseOnce = ask.Plan.UseOnce,
            SaveTargets = survey.SaveTargets,
            LinkTargets = survey.LinkTargets,
        };

        ValueDecided Recorded(ValueReply reply, string? origin, string? useOnce = null) =>
            record(reply, origin)
                ? new ValueDecided(reply with { Recorded = true }, useOnce)
                : new ValueDecided(Refused(AuditMethod.Failed, LoggedWrite.Unrecorded), null);

        if (ask.Plan.Step == ValueStep.OfferReuse && survey is { ReuseStage: { } from, ReuseHolder: { } fromItem })
        {
            var offer = StageReuseOffer.For(prompt, from, fromItem.Title);
            var chose = await _gate.AskAsync(ask.CooldownKey, offer, cancellationToken, ask.Asker).ConfigureAwait(false);

            if (!lifetime.IsLive || waiting.IsCancellationRequested)
            {
                return Recorded(Withdrawn(lifetime), null);
            }

            if (chose is { Answer: ApprovalAnswer.ApprovedOnce, Choice: StageReuseChoice.Reuse })
            {
                return Ended(ask, lifetime, Write(
                    ask,
                    lifetime,
                    record,
                    ValueOutcome.Reused,
                    ValueRequestRules.FromAnotherStage,
                    open => EnvResolution.ListFilled(open, survey.Project, from, _clock, out _).Variables
                        .FirstOrDefault(variable => string.Equals(variable.Key, survey.Variable, StringComparison.Ordinal))?.Value is { Length: > 0 } value
                            ? new EnvSetKey(survey.Project, survey.Stage, survey.Variable, null, NewSecret.Of(value))
                            : null,
                    item: null,
                    waiting));
            }

            if (chose is not { Answer: ApprovalAnswer.ApprovedOnce, Choice: StageReuseChoice.EnterAnother })
            {
                return Recorded(Answered(ask, lifetime, chose.Answer), null);
            }
        }

        var said = await _gate.AskForValueAsync(ask.CooldownKey, prompt, cancellationToken, ask.Asker).ConfigureAwait(false);

        if (!lifetime.IsLive || waiting.IsCancellationRequested)
        {
            var withdrawn = Recorded(Withdrawn(lifetime), null);
            return said is { Answer: ApprovalAnswer.ApprovedOnce, Action: ValueAction.Save or ValueAction.Link } ? Ended(ask, lifetime, withdrawn) : withdrawn;
        }

        switch (said)
        {
            case { Answer: ApprovalAnswer.ApprovedOnce, Action: ValueAction.UseOnce, Value: { Length: > 0 } once }:
                _narrate?.Invoke($"{prompt.Client} got a value you typed for {survey.Variable}, for one command; keypaste kept nothing");
                return Recorded(
                    new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "a person typed a value for one command; keypaste kept nothing and the agent was not given it") { Outcome = ValueOutcome.UseOnce },
                    ValueRequestRules.TypedByThePerson,
                    once);

            case { Answer: ApprovalAnswer.ApprovedOnce, Action: ValueAction.Save, Value: { Length: > 0 } typed, Target: { } index }:
                var target = survey.SaveTargets[index];
                return Ended(ask, lifetime, survey.ForField
                    ? WriteField(ask, lifetime, record, typed, waiting)
                    : Write(
                        ask,
                        lifetime,
                        record,
                        ValueOutcome.Saved,
                        ValueRequestRules.TypedByThePerson,
                        _ => new EnvSetKey(survey.Project, survey.Stage, survey.Variable, target.IsStageItem ? null : target.Path, NewSecret.Of(typed)),
                        item: null,
                        waiting));

            // Released by the caller as an approved read of that field, which checks it again and writes its own line (SECURITY.md law 3).
            case { Answer: ApprovalAnswer.ApprovedOnce, Action: ValueAction.UseExisting, Target: { } suggested } when suggested < prompt.Suggestions.Count:
                return new ValueDecided(new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, string.Empty), null) { Chosen = prompt.Suggestions[suggested] };

            case { Answer: ApprovalAnswer.ApprovedOnce, Action: ValueAction.Link, Target: { } linked }:
                var link = survey.LinkTargets[linked];
                return Ended(ask, lifetime, Write(ask, lifetime, record, ValueOutcome.Linked, null, _ => new TagItem(survey.Project, survey.Stage, link.Path, Tagging: true), link.Path, waiting));

            default:
                return Recorded(Answered(ask, lifetime, said.Answer), null);
        }
    }

    /// <summary>Tells the owner how a write the person chose ended.</summary>
    private ValueDecided Ended(ValueAsk ask, SessionLifetime lifetime, ValueDecided decided)
    {
        var prompt = ask.Prompt;
        _ended?.Invoke(new SaveEnd(
            prompt.Identity.Agent,
            prompt.Variable,
            prompt.Place,
            decided.Reply.Decision == AuditDecision.Granted ? null : decided.Reply.Reason,
            !lifetime.IsLive,
            !prompt.ForField));
        return decided;
    }

    /// <summary>A refusal for a question nobody allowed, holding a denied name back until the vault locks.</summary>
    private ValueReply Answered(ValueAsk ask, SessionLifetime lifetime, ApprovalAnswer answer)
    {
        if (answer == ApprovalAnswer.Denied)
        {
            _denials.Deny(ask.DeniedKey, _clock.GetLocalNow(), lifetime.Id);
        }

        var why = answer switch
        {
            ApprovalAnswer.Denied => "a person did not give a value",
            ApprovalAnswer.Cooldown => "a request from the same requester was refused a moment ago",
            ApprovalAnswer.TimedOut => "nobody answered inside the window",
            ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
            ApprovalAnswer.Cancelled => "the requester gave up before anybody answered",
            ApprovalAnswer.NoChannel => "there was nowhere to ask a person to type a value",
            _ => "asking a person went wrong",
        };

        _narrate?.Invoke($"no value for {ask.Survey.Variable} at {Where(ask.Survey)} for {ask.Prompt.Client}: {why}");
        return Refused(answer.ToAuditMethod(), why);
    }

    /// <summary>Writes a project's variable, a link or another stage's value, its line first, and names the reference it can be found by.</summary>
    private ValueDecided Write(
        ValueAsk ask,
        SessionLifetime lifetime,
        Func<ValueReply, string?, bool> record,
        ValueOutcome outcome,
        string? origin,
        Func<Vault, TerminalEdit?> edit,
        string? item,
        CancellationToken waiting)
    {
        var survey = ask.Survey;

        if (!lifetime.TryCommitAfter(waiting))
        {
            var withdrawn = Withdrawn(lifetime);
            return new ValueDecided(withdrawn with { Recorded = record(withdrawn, null) }, null);
        }

        var scene = new EditScene(_clock.GetUtcNow());
        string? refusal = null;
        var where = item ?? string.Empty;
        var said = outcome switch
        {
            ValueOutcome.Linked => "a person put an item that holds it in the project's stage",
            ValueOutcome.Reused => "a person chose another stage's value for this stage, which the vault now holds; the agent was not given it",
            _ => "a person typed a value and the vault holds it; the agent was not given it",
        };
        var made = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, said) { Outcome = outcome };

        var written = LoggedWrite.Run(
            _write,
            lifetime,
            open =>
            {
                // The question may have stayed open for a while, and the person was told that nothing held it.
                if (Holder(open, survey.Project, survey.Stage, survey.Variable) is not null)
                {
                    refusal = "it was given a value while you were asked";
                    return false;
                }

                if (edit(open) is not { } change)
                {
                    refusal = "the other stage no longer holds the value";
                    return false;
                }

                if (change is EnvSetKey { Entry: { } chosen })
                {
                    where = chosen;
                }

                var result = TerminalEdits.Apply(open, change, scene, shown: null);

                if (result.Refusal is { } refused)
                {
                    refusal = SessionEditor.Said(refused);
                    return false;
                }

                if (where.Length == 0 && result.Done?.Entry is { } written)
                {
                    where = TerminalEdit.PathOf(written);
                }

                // Unmarked, the value would be released to the agent unasked under a rule, so it is not written at all.
                if (outcome == ValueOutcome.Saved && TypedMarkOf(ask) is { } mark)
                {
                    try
                    {
                        if (Holder(open, survey.Project, survey.Stage, survey.Variable) is not { } holder)
                        {
                            refusal = "the stage does not hold the value just typed";
                            return false;
                        }

                        open.MarkTypedFor(holder.Entry, holder.Field, mark);
                    }
                    catch (VaultException failure)
                    {
                        refusal = failure.Message;
                        return false;
                    }
                }

                made = made with { Reference = ReferenceOf(open, survey.Project, survey.Variable, where), Where = where, Item = open.EntryUuid(EntryName.Parse(where)) };
                return true;
            },
            () => record(made, origin));

        if (written.Late || refusal is not null && !written.Applied)
        {
            var late = Refused(AuditMethod.VaultChanged, $"nothing was written: {refusal ?? "the vault changed while the person was asked"}");
            return new ValueDecided(late with { Recorded = record(late, null) }, null);
        }

        if (written.Unrecorded)
        {
            return new ValueDecided(Refused(AuditMethod.Failed, LoggedWrite.Unrecorded), null);
        }

        if (!written.Made)
        {
            var failed = Refused(written.SaveMethod, $"the vault was not saved, so nothing was written: {written.SaveReason}");
            return new ValueDecided(failed with { Recorded = record(failed, null) }, null);
        }

        _narrate?.Invoke($"{(outcome == ValueOutcome.Linked ? "linked" : "saved")} {survey.Variable} for {survey.Project} · {survey.Stage}; {ask.Prompt.Client} was not given it");
        return new ValueDecided(made with { Recorded = true }, null);
    }

    /// <summary>Saves an item's field the agent named, as a request to save it is saved, its line first.</summary>
    private ValueDecided WriteField(ValueAsk ask, SessionLifetime lifetime, Func<ValueReply, string?, bool> record, string value, CancellationToken waiting)
    {
        var survey = ask.Survey;
        var request = new SaveRequest
        {
            Item = survey.Item,
            Field = survey.Variable,
            Reason = ask.Reason.Length > 0 ? ask.Reason : "a value the person typed",
            Exposure = [],
            ClientLabel = ask.ClientLabel,
        };

        if (!lifetime.TryCommitAfter(waiting))
        {
            var withdrawn = Withdrawn(lifetime);
            return new ValueDecided(withdrawn with { Recorded = record(withdrawn, null) }, null);
        }

        var scene = new EditScene(_clock.GetUtcNow());
        string? refusal = null;
        var made = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "a person typed a value and the vault holds it; the agent was not given it")
        {
            Outcome = ValueOutcome.Saved,
            Where = survey.Item,
            Reference = KpReferences.For(EntryName.Parse(survey.Item), survey.Variable),
        };

        var written = LoggedWrite.Run(
            _write,
            lifetime,
            open =>
            {
                try
                {
                    var check = ValueSaves.Check(open, request, scene);

                    if (check.Refusal is { } refused)
                    {
                        refusal = SessionEditor.Said(refused);
                        return false;
                    }

                    var result = ValueSaves.Apply(open, request, check, value, scene);

                    if (result.Refusal is { } late)
                    {
                        refusal = SessionEditor.Said(late);
                        return false;
                    }

                    if (TypedMarkOf(ask) is { } mark)
                    {
                        open.MarkTypedFor(EntryName.Parse(survey.Item), survey.Variable, mark);
                    }

                    made = made with { Item = open.EntryUuid(EntryName.Parse(survey.Item)) };
                    return true;
                }
                catch (VaultException failure)
                {
                    refusal = failure.Message;
                    return false;
                }
            },
            () => record(made, ValueRequestRules.TypedByThePerson));

        if (!written.Applied || refusal is not null)
        {
            var late = Refused(AuditMethod.VaultChanged, $"nothing was written: {refusal ?? "the vault changed while the person was asked"}");
            return new ValueDecided(late with { Recorded = record(late, null) }, null);
        }

        if (written.Unrecorded)
        {
            return new ValueDecided(Refused(AuditMethod.Failed, LoggedWrite.Unrecorded), null);
        }

        if (!written.Made)
        {
            var failed = Refused(written.SaveMethod, $"the vault was not saved, so nothing was written: {written.SaveReason}");
            return new ValueDecided(failed with { Recorded = record(failed, null) }, null);
        }

        _narrate?.Invoke($"saved {survey.Variable} at {survey.Item} for {ask.Prompt.Client}; the agent was not given it");
        return new ValueDecided(made with { Recorded = true }, null);
    }

    /// <summary>What a value typed at an agent's request is marked with, so that agent is asked about it every time; null for a run's or the hook's.</summary>
    private TypedMark? TypedMarkOf(ValueAsk ask) =>
        ask.Asker is null ? null : new TypedMark(AgentNames.IsNamed(ask.ClientLabel) ? ask.ClientLabel : string.Empty, ask.Prompt.Client, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime));

    /// <summary>The reference a project's variable is found by once written: its name and, once its record gives one, its ID.</summary>
    /// <param name="vault">The open vault, which gives the variable its ID when its record has none yet; the caller saves.</param>
    /// <param name="project">The project.</param>
    /// <param name="variable">The variable.</param>
    /// <param name="where">The path of the item that holds it.</param>
    /// <returns>The reference.</returns>
    public static string ReferenceOf(Vault vault, string project, string variable, string where)
    {
        ProjectRecords.Ensure(vault, project);
        var item = vault.Find(EntryName.Parse(where))?.Uuid;
        var id = ProjectRecords.Find(vault, project)?.VariableId(item, variable);

        return KpReferences.WithId(KpReferences.For(project, variable), id);
    }

    /// <summary>The item that holds a variable in one stage, and its field, or null.</summary>
    private static (EntryName Entry, string Field)? Holder(Vault vault, string project, string stage, string variable)
    {
        var listing = EnvResolution.List(vault, project, stage);

        return listing.Outcome == EnvOutcome.Resolved && listing.Sources.FirstOrDefault(source => string.Equals(source.Key, variable, StringComparison.Ordinal)) is { } source
            ? (source.Entry, source.Field)
            : null;
    }

    /// <summary>The names more than one item answers to. A save or a link writes by name, so none of these is offered as a target.</summary>
    internal static HashSet<EntryName> SharedNames(Vault vault) =>
        [.. vault.ReadEntries().Select(EntryName.Of).GroupBy(name => name).Where(same => same.Skip(1).Any()).Select(same => same.Key)];

    /// <summary>Items outside the stage and outside keypaste's own groups that hold a field of the variable's name, which a link puts in the stage.</summary>
    private static List<ValueLinkTarget> LinkTargets(Vault vault, string project, string stage, string variable, HashSet<EntryName> shared, Func<EntryName, string, bool> sees)
    {
        if (!EnvConvention.IsEnvNamedField(variable) || !ProjectTag.TryFor(project, stage, out var tag, out _))
        {
            return [];
        }

        List<ValueLinkTarget> targets = [];

        foreach (var entry in vault.ReadEntries())
        {
            var name = EntryName.Of(entry);

            // keypaste's own project items hold a stage's every variable, so putting one in another stage would bring them all.
            if (shared.Contains(name)
                || ReservedGroups.IsReserved(name.GroupPath)
                || name.GroupPath == EnvConvention.RootGroup
                || name.GroupPath.StartsWith(EnvConvention.RootGroup + "/", StringComparison.Ordinal)
                || vault.Tags(name)?.Contains(tag, StringComparer.Ordinal) == true
                || vault.Fields(name) is not { } fields
                || !fields.Any(field => string.Equals(field.Name, variable, StringComparison.Ordinal))
                || !sees(name, variable))
            {
                continue;
            }

            targets.Add(new ValueLinkTarget(
                TerminalEdit.PathOf(name),
                EntryNameSanitizer.Sanitize(name.Title).Text,
                name.ShownFolder(),
                [.. fields.Select(field => field.Name).Where(other => !string.Equals(other, variable, StringComparison.Ordinal) && EnvConvention.IsEnvNamedField(other))
                    .Select(other => EntryNameSanitizer.Sanitize(other, CredentialFields.MaximumFieldLength).Text)]));

            if (targets.Count == _maximumTargets)
            {
                break;
            }
        }

        return targets;
    }

    private static string Where(ValueSurvey survey) => survey.ForField ? survey.Item : $"{survey.Project}/{survey.Stage}";

    private static ValueReply Withdrawn(SessionLifetime lifetime) =>
        lifetime.IsLive
            ? Refused(AuditMethod.VaultChanged, $"{lifetime.WithdrawnBecause} before anything was done")
            : Refused(AuditMethod.VaultLocked, "the vault was locked before anything was done");

    private static ValueReply Refused(AuditMethod method, string reason) => new(AuditDecision.Denied, method, reason);
}
