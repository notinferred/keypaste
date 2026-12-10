
using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>A value a prompt may show the person when they press Reveal, which no log, debugger or string of the prompt prints.</summary>
/// <param name="text">The value.</param>
public sealed class RevealableValue(string text)
{
    /// <summary>The value, read only by the control that reveals it.</summary>
    public string Text { get; } = text ?? throw new ArgumentNullException(nameof(text));

    /// <summary>Never the value.</summary>
    /// <returns>A mask.</returns>
    public override string ToString() => "•••";
}

/// <summary>One item a clash picker lists: where it is and what tells it apart, and its value masked until the person reveals it.</summary>
/// <param name="Title">The item's title, sanitized.</param>
/// <param name="Place">Its groups, sanitized.</param>
/// <param name="Changed">When the item last changed, in keypaste's words, such as <c>item changed 3 Dec 2026</c>; KeePass keeps no time per field.</param>
/// <param name="Origin">The origin its field records, such as <c>supplied by claude-code; a model has seen it</c>, or empty.</param>
/// <param name="Value">Its value as the run would get it.</param>
/// <param name="ChangedAt">
/// When the item last changed, which chooses the item the picker opens with; null when the vault does not say. KeePass keeps no time
/// per field, so this is the item's own last change, which any of its fields may have made.
/// </param>
public sealed record ClashOption(string Title, string Place, string Changed, string Origin, RevealableValue Value, DateTimeOffset? ChangedAt = null)
{
    /// <summary>Whether its field holds a value an agent supplied, as <see cref="Origin"/> says.</summary>
    public bool AgentSupplied => Origin.Length > 0;
}

/// <summary>
/// What a person is shown when a run needs a variable its stage has on two items with different values: which one should the stage
/// use. Who asks, the project, the stage and the variable lead; each item with what tells it apart; the agent's words apart.
/// </summary>
/// <remarks>
/// Only the person picks: an agent's run waits on it and an agent has no way to answer it (THREATS.md T-13). The pick is kept in the
/// project's record, so later runs use it without asking, until the person changes it in Projects.
/// </remarks>
public sealed record ClashPrompt
{
    /// <summary>Who asks: an agent's run, <c>keypaste run</c> or the shell hook.</summary>
    public required ValueRequester Requester { get; init; }

    /// <summary>Who the requester line names.</summary>
    public required RequesterIdentity Identity { get; init; }

    /// <summary>The client's asserted name for an agent, sanitized; the runner's or hook's name otherwise.</summary>
    public required string Client { get; init; }

    /// <summary>The project, sanitized.</summary>
    public required string Project { get; init; }

    /// <summary>The stage, sanitized.</summary>
    public required string Stage { get; init; }

    /// <summary>The variable, sanitized.</summary>
    public required string Variable { get; init; }

    /// <summary>The items holding it, in the vault's order; at least two.</summary>
    public required IReadOnlyList<ClashOption> Options { get; init; }

    /// <summary>The agent's words for its run, sanitized and capped, untrusted; empty for a run or the hook.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>The command the run starts, sanitized; empty for the hook.</summary>
    public string Command { get; init; } = string.Empty;

    /// <summary>The item the picker opens with chosen, from <see cref="ChosenToStart"/>; null opens with none.</summary>
    public int? Preselected { get; init; }

    /// <summary>
    /// The item a picker opens with chosen: of the values the person entered, the one whose item changed most recently, the first of those
    /// changed at once; never one an agent supplied, whose save is often the newest change (T-79), nor one dated after now, which a clock
    /// or another app could have set; null when none is left. Choosing is not answering: Use still takes the person's click, or Return on a
    /// Use they focused (founder, 2026-12-06).
    /// </summary>
    /// <param name="options">The items, in the picker's order.</param>
    /// <param name="now">This computer's time.</param>
    /// <returns>The index of the item, or null.</returns>
    public static int? ChosenToStart(IReadOnlyList<ClashOption> options, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.Select((option, index) => (Option: option, Index: index))
            .Where(candidate => !candidate.Option.AgentSupplied && candidate.Option.ChangedAt is { } at && at <= now)
            .OrderByDescending(candidate => candidate.Option.ChangedAt)
            .Select(candidate => (int?)candidate.Index)
            .FirstOrDefault();
    }

    /// <summary>Builds a prompt, sanitizing what it is given.</summary>
    /// <param name="requester">Who asks.</param>
    /// <param name="identity">Who the requester line names.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="variable">The variable.</param>
    /// <param name="options">The items, already sanitized.</param>
    /// <param name="reason">The agent's words, verbatim, or empty.</param>
    /// <param name="command">The command line, or empty.</param>
    /// <returns>The prompt.</returns>
    public static ClashPrompt For(ValueRequester requester, RequesterIdentity identity, string project, string stage, string variable, IReadOnlyList<ClashOption> options, string reason, string command)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(command);

        return new ClashPrompt
        {
            Requester = requester,
            Identity = identity,
            Client = identity.Agent,
            Project = EntryNameSanitizer.Sanitize(project).Text,
            Stage = EntryNameSanitizer.Sanitize(stage).Text,
            Variable = EntryNameSanitizer.Sanitize(variable, CredentialFields.MaximumFieldLength).Text,
            Options = options,
            Reason = reason.Length == 0 ? string.Empty : EntryNameSanitizer.SanitizeProse(reason, ApprovalPrompt.MaximumReasonLength).Text,
            Command = DisplayTextSanitizer.Sanitize(command, EnvRequestRules.MaximumCommandLength).Text,
        };
    }
}

/// <summary>The person's answer to a clash picker: which item, by its index in <see cref="ClashPrompt.Options"/>, with an allow.</summary>
/// <param name="Answer">What they said, or why they were not asked.</param>
/// <param name="Pick">The item they picked, or null.</param>
public readonly record struct ClashAnswer(ApprovalAnswer Answer, int? Pick)
{
    /// <summary>A picker nobody could be shown.</summary>
    public static ClashAnswer NoChannel { get; } = new(ApprovalAnswer.NoChannel, null);
}
