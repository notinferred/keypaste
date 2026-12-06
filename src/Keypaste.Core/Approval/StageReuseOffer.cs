namespace Keypaste.Core.Approval;

/// <summary>
/// What a person is shown when a variable a stage lacks is saved for another stage of the same project: "STRIPE_KEY is saved for
/// dev. Use the same value for staging?". Offered, never assumed, and never for a protected stage.
/// </summary>
/// <remarks>
/// Enter another value answers Return and opens the value prompt; Use for the stage, which saves the other stage's value as this
/// stage's, takes a deliberate click (DESIGN Interaction 8). It has no member for a value: the value is read from the vault only
/// once the person chooses it, and written to this stage's own item without ever leaving the owner.
/// </remarks>
public sealed record StageReuseOffer
{
    /// <summary>The value prompt this offer stands in front of, whose requester, project, stage, variable and words it shows.</summary>
    public required ValuePrompt Asked { get; init; }

    /// <summary>The stage that holds the variable, sanitized.</summary>
    public required string FromStage { get; init; }

    /// <summary>The item that holds it there, by title and vault, sanitized.</summary>
    public required string FromItem { get; init; }

    /// <summary>Builds the offer, refusing one for a protected stage.</summary>
    /// <param name="asked">The value prompt for the stage that lacks the variable.</param>
    /// <param name="fromStage">The stage that holds it.</param>
    /// <param name="fromItem">The item that holds it there.</param>
    /// <returns>The offer.</returns>
    /// <exception cref="ArgumentException">The stage asked for is protected, which is never offered another stage's value.</exception>
    public static StageReuseOffer For(ValuePrompt asked, string fromStage, string fromItem)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(fromStage);
        ArgumentNullException.ThrowIfNull(fromItem);

        if (asked.Protected || EnvProfileNames.IsProtected(asked.Stage))
        {
            throw new ArgumentException("a protected stage is never offered another stage's value", nameof(asked));
        }

        return new StageReuseOffer
        {
            Asked = asked,
            FromStage = EntryNameSanitizer.Sanitize(fromStage).Text,
            FromItem = EntryNameSanitizer.Sanitize(fromItem).Text,
        };
    }
}

/// <summary>What the person chose on a stage reuse offer.</summary>
public enum StageReuseChoice
{
    /// <summary>Denied, or not answered.</summary>
    Deny = 0,

    /// <summary>Use the other stage's value for this stage.</summary>
    Reuse = 1,

    /// <summary>Type another value, in the value prompt that opens next.</summary>
    EnterAnother = 2,
}

/// <summary>The person's answer to a stage reuse offer.</summary>
/// <param name="Answer">What they said, or why they were not asked; only an allow chooses anything.</param>
/// <param name="Choice">What they chose with it.</param>
public readonly record struct StageReuseAnswer(ApprovalAnswer Answer, StageReuseChoice Choice)
{
    /// <summary>An offer nobody could be shown.</summary>
    public static StageReuseAnswer NoChannel { get; } = new(ApprovalAnswer.NoChannel, StageReuseChoice.Deny);
}
