
namespace Keypaste.Core.Approval;

/// <summary>One place an agent's value may be saved, as the prompt's picker lists it.</summary>
/// <param name="Path">The item's path, or empty for a stage's own keypaste item, made when the stage has none yet.</param>
/// <param name="Title">The item's title, sanitized.</param>
/// <param name="Place">Its groups, sanitized.</param>
/// <param name="Creates">Whether saving there creates the item.</param>
/// <param name="Replaces">Whether saving there replaces a value it holds, which the person confirms; the old value stays in its history.</param>
/// <param name="Changed">For a replace, when the value it replaces last changed and by whom where known, such as <c>item changed 3 Dec 2026</c>; never the value.</param>
public sealed record SuppliedTarget(string Path, string Title, string Place, bool Creates, bool Replaces, string Changed = "");

/// <summary>
/// What a person is shown when an agent hands over a value it holds, such as a key it just created: the question first, the value
/// masked with Reveal, where it came from and that a model has seen it, the suggestion to rotate it, and where it would be saved.
/// </summary>
/// <remarks>
/// Asked every time, never under a rule or an Always allow (THREATS.md T-79). The value is the agent's and is shown to the person
/// only, so they can check it is the one they expect before it lands in the vault (THREATS.md T-79); nothing here goes back to the agent.
/// </remarks>
public sealed record SuppliedValuePrompt
{
    /// <summary>The words a saved value's origin is recorded with, which Details and the log show.</summary>
    /// <param name="agent">The agent's name, sanitized.</param>
    /// <returns>The words.</returns>
    public static string OriginOf(string agent) => $"supplied by {agent}; a model has seen it";

    /// <summary>The client's asserted name, sanitized.</summary>
    public required string Client { get; init; }

    /// <summary>The bridge's label, sanitized, or null.</summary>
    public string? Label { get; init; }

    /// <summary>Who the requester line names.</summary>
    public required RequesterIdentity Identity { get; init; }

    /// <summary>The field or variable it is saved as, sanitized.</summary>
    public required string Field { get; init; }

    /// <summary>The project, sanitized; empty for an item's field.</summary>
    public string Project { get; init; } = string.Empty;

    /// <summary>The stage, sanitized; empty for an item's field.</summary>
    public string Stage { get; init; } = string.Empty;

    /// <summary>The agent's reason, sanitized and capped, untrusted.</summary>
    public required string Reason { get; init; }

    /// <summary>Whether the reason was cut short.</summary>
    public bool ReasonWasTruncated { get; init; }

    /// <summary>Whether anything the agent sent had to be scrubbed.</summary>
    public bool WasAltered { get; init; }

    /// <summary>The value, masked until the person presses Reveal.</summary>
    public required RevealableValue Value { get; init; }

    /// <summary>Where it may be saved, the first chosen to start; at least one.</summary>
    public required IReadOnlyList<SuppliedTarget> Targets { get; init; }

    /// <summary>Whether the value becomes a project's variable rather than an item's field.</summary>
    public bool ForProject => Project.Length > 0;

    /// <summary>Where it goes in few words: the item's title, or the project and environment.</summary>
    public string Place => ForProject ? $"{Project} {Stage}" : Targets.Count > 0 ? Targets[0].Title : string.Empty;

    /// <summary>The prompt for one request, sanitizing everything untrusted on the way in.</summary>
    /// <param name="client">The client's asserted name, or null.</param>
    /// <param name="label">The bridge's label, or null.</param>
    /// <param name="field">The field or variable.</param>
    /// <param name="project">The project, or empty for an item's field.</param>
    /// <param name="stage">The stage, or empty for an item's field.</param>
    /// <param name="reason">The agent's words, verbatim.</param>
    /// <param name="value">The value the agent sent.</param>
    /// <param name="targets">Where it may be saved.</param>
    /// <returns>The prompt.</returns>
    public static SuppliedValuePrompt For(string? client, string? label, string field, string project, string stage, string reason, string value, IReadOnlyList<SuppliedTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(targets);

        var asked = ApprovalPrompt.For(client, EntryName.Parse(project.Length > 0 ? project : "value"), field, reason, label);
        var shownField = EntryNameSanitizer.Sanitize(field, CredentialFields.MaximumFieldLength);
        var shownProject = EntryNameSanitizer.Sanitize(project);
        var shownStage = EntryNameSanitizer.Sanitize(stage);

        return new SuppliedValuePrompt
        {
            Client = asked.Client,
            Label = asked.Label,
            Identity = asked.Identity,
            Field = shownField.Text,
            Project = shownProject.Text,
            Stage = shownStage.Text,
            Reason = asked.Reason,
            ReasonWasTruncated = asked.ReasonWasTruncated,
            WasAltered = asked.ReasonWasAltered || shownField.WasAltered || shownProject.WasAltered || shownStage.WasAltered,
            Value = new RevealableValue(value),
            Targets = targets,
        };
    }
}

/// <summary>The person's answer to an agent's value: Save at the target they chose, having confirmed a replace, or not.</summary>
/// <param name="Answer">What they said, or why they were not asked; only an allow with a target saves.</param>
/// <param name="Target">The index of the target they chose, or null.</param>
/// <param name="ConfirmsReplace">Whether they confirmed replacing the value the target holds.</param>
public readonly record struct SuppliedAnswer(ApprovalAnswer Answer, int? Target, bool ConfirmsReplace)
{
    /// <summary>A prompt nobody could be shown.</summary>
    public static SuppliedAnswer NoChannel { get; } = new(ApprovalAnswer.NoChannel, null, false);
}
