using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Editing;
using Keypaste.Core.Projects;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>What the vault holds for a request for a value, read before anybody is asked; never a value.</summary>
public sealed record ValueSurvey
{
    /// <summary>Why the request is refused before anybody is asked, or null.</summary>
    public string? Refusal { get; init; }

    /// <summary>How a refusal is recorded.</summary>
    public AuditMethod RefusalMethod { get; init; } = AuditMethod.InvalidRequest;

    /// <summary>What the person's log says of a refusal that tells the agent less.</summary>
    internal LoggedAs? Logged { get; init; }

    /// <summary>The project, by its name now; empty for an item's field.</summary>
    public string Project { get; init; } = string.Empty;

    /// <summary>The stage; empty for an item's field.</summary>
    public string Stage { get; init; } = string.Empty;

    /// <summary>The variable, by its name now, or the field.</summary>
    public string Variable { get; init; } = string.Empty;

    /// <summary>For an item's field, the item's path; empty otherwise.</summary>
    public string Item { get; init; } = string.Empty;

    /// <summary>The item that holds it, or null when the stage or the item lacks it.</summary>
    public EntryName? Holder { get; init; }

    /// <summary>The field that holds it there.</summary>
    public string HolderField { get; init; } = string.Empty;

    /// <summary>Another stage that holds it, when the stage asked for does not.</summary>
    public string? ReuseStage { get; init; }

    /// <summary>Whether it asks for an item's field.</summary>
    public bool ForField => Item.Length > 0;

    /// <summary>A survey that refuses.</summary>
    /// <param name="method">How the refusal is recorded.</param>
    /// <param name="reason">Why.</param>
    /// <returns>The survey.</returns>
    public static ValueSurvey Refused(AuditMethod method, string reason) => new() { Refusal = reason, RefusalMethod = method };

    internal static ValueSurvey Unfound(LoggedAs log) => new() { Refusal = NothingGiven.Reason, RefusalMethod = AuditMethod.OutOfScope, Logged = log };
}

/// <summary>Reads what a vault holds for a value an agent asks for by what it is for, and keeps which item answers for a key two of them hold.</summary>
/// <remarks>
/// A failed audit write or save must undo the pick in the open vault so a later save cannot commit it silently.
/// </remarks>
public sealed partial class SessionValues
{
    /// <summary>The most variables one run asks the person to pick an item for; more are refused, so one command cannot queue questions without end.</summary>
    public const int MaximumAskedPerRequest = 3;

    private readonly ApprovalGate _gate;
    private readonly Func<SessionLifetime, Func<Vault, bool>, AgentSave> _write;
    private readonly Action<string>? _narrate;

    internal SessionValues(ApprovalGate gate, Func<SessionLifetime, Func<Vault, bool>, AgentSave> write, Action<string>? narrate)
    {
        _gate = gate;
        _write = write;
        _narrate = narrate;
    }

    /// <summary>What a vault holds for a project's variable: in the stage, in another stage, or nowhere, and the item it would go in.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="variable">The variable.</param>
    /// <param name="variableId">The variable's ID from its reference, or empty.</param>
    /// <param name="sight">What the asking agent may see.</param>
    /// <returns>The survey.</returns>
    internal static ValueSurvey SurveyVariable(Vault vault, string project, string stage, string variable, string variableId, AgentAccess sight)
    {
        if (variableId.Length > 0)
        {
            var snapshot = vault.ReadEnvSnapshot();
            var lookup = ProjectRecords.Locate(ProjectRecordText.Parse(snapshot.Records), snapshot.Entries, variableId, project);

            switch (lookup.Kind)
            {
                case VariableLookupKind.Refused:
                    // An agent isn't told where the ID leads, which can be outside what it sees (T-4).
                    return ValueSurvey.Unfound(Unfound.Missing($"the variable's ID cannot be followed: {lookup.Refusal}"));
                case VariableLookupKind.Found:
                    (project, variable) = (lookup.Project!, lookup.Key!);
                    break;
            }
        }

        var shared = SharedNames(vault);

        // A shared name says no one item's tags, so only its path can put it within reach.
        bool Sees(EntryName item, string field, string at) => sight.Permits(item, shared.Contains(item) ? [] : vault.Tags(item) ?? [], field, sight.Linked.PlaceNamed(project, at));

        var survey = new ValueSurvey { Project = project, Stage = stage, Variable = variable };
        var held = Holder(vault, project, stage, variable);

        if (held is { } holder)
        {
            // A hidden one goes on as one that isn't there, so the two ask alike (T-4).
            return Sees(holder.Entry, holder.Field, stage)
                ? survey with { Holder = holder.Entry, HolderField = holder.Field }
                : sight.WhyRefused(AskedFor.Add, holder.Entry, shared.Contains(holder.Entry) ? [] : vault.Tags(holder.Entry) ?? [], holder.Field, sight.Linked.PlaceNamed(project, stage)) is { } why ? ValueSurvey.Unfound(why)
                : survey;
        }

        ProjectTag.TryFor(project, stage, out var tag, out _);
        var home = new EnvStore(vault).NewItemFor(project, variable);

        if (!sight.Permits(home, vault.Tags(home) ?? [tag], variable, sight.Linked.PlaceNamed(project, stage)))
        {
            return ValueSurvey.Unfound(sight.WhyUnseen(home, vault.Tags(home) ?? [tag], variable, sight.Linked.PlaceNamed(project, stage)));
        }

        // Offered, never assumed, never for a protected stage and never from one, whose value must not leak down; dev first, as the
        // stage a folder loads unless another is chosen.
        if (!EnvProfileNames.IsProtected(stage))
        {
            foreach (var other in (ProjectCatalog.Read(vault).Find(project)?.Environments ?? [])
                .Where(environment => !string.Equals(environment.Name, stage, StringComparison.Ordinal) && !EnvProfileNames.IsProtected(environment.Name))
                .OrderBy(environment => string.Equals(environment.Name, EnvProfileNames.Default, StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(environment => environment.Name, StringComparer.Ordinal))
            {
                if (Holder(vault, project, other.Name, variable) is { } there && Sees(there.Entry, there.Field, other.Name))
                {
                    survey = survey with { ReuseStage = other.Name };
                    break;
                }
            }
        }

        return survey;
    }

    /// <summary>What a vault holds for an item's field: held, or missing.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="item">The item's path.</param>
    /// <param name="field">The field.</param>
    /// <param name="sight">What the asking agent may see.</param>
    /// <returns>The survey.</returns>
    internal static ValueSurvey SurveyField(Vault vault, string item, string field, AgentAccess sight)
    {
        var name = EntryName.Parse(item);

        if (ReservedGroups.IsReserved(name.GroupPath))
        {
            return ValueSurvey.Unfound(Unfound.Missing("the item is in a group keypaste keeps for itself"));
        }

        var entry = vault.Find(name);

        if (!sight.Permits(name, entry is null ? [] : vault.Tags(name) ?? [], field))
        {
            return entry is null ? ValueSurvey.Unfound(sight.WhyUnseen(name, [], field))
                : sight.WhyRefused(AskedFor.Add, name, vault.Tags(name) ?? [], field, place: null) is { } why ? ValueSurvey.Unfound(why)
                : new ValueSurvey { Item = TerminalEdit.PathOf(name), Variable = field };
        }

        if (entry is null && SaveRequestRules.NameRefusal(name) is { } named)
        {
            return ValueSurvey.Refused(AuditMethod.InvalidRequest, named);
        }

        var survey = new ValueSurvey { Item = TerminalEdit.PathOf(name), Variable = field };
        var holds = entry is not null && (string.Equals(field, SaveRequestRules.Password, StringComparison.Ordinal)
            ? entry.Password.Length > 0
            : vault.Fields(name)?.Any(held => string.Equals(held.Name, field, StringComparison.Ordinal)) == true && !vault.IsFieldEmpty(name, field));

        return holds ? survey with { Holder = name, HolderField = field } : survey;
    }

    /// <summary>Another environment's value for a variable, by the name a card shows, or null when it is gone.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="survey">What the vault holds.</param>
    /// <param name="clock">What a one-time code is worked out at.</param>
    internal static OtherValue? OtherOf(Vault vault, ValueSurvey survey, TimeProvider clock) =>
        survey.ReuseStage is not { } from ? null : new OtherValue(from, () =>
        {
            try
            {
                return EnvResolution.ListFilled(vault, survey.Project, from, clock, out _).Variables.FirstOrDefault(variable => string.Equals(variable.Key, survey.Variable, StringComparison.Ordinal))?.Value is { Length: > 0 } value ? value : null;
            }
            catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
            {
                return null;
            }
        });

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

    /// <summary>The names more than one item answers to. A save writes by name, so none of these is seen by an item's own tags.</summary>
    internal static HashSet<EntryName> SharedNames(Vault vault) =>
        [.. vault.ReadEntries().Select(EntryName.Of).GroupBy(name => name).Where(same => same.Skip(1).Any()).Select(same => same.Key)];
}
