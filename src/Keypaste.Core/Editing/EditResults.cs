using Keypaste.Messages.Requests;

namespace Keypaste.Core.Editing;

/// <summary>An edit as it would be made, by name only: what the person who allows it is shown.</summary>
/// <param name="Action">The edit.</param>
/// <param name="Item">The item, or the environment, sanitized.</param>
/// <param name="Changes">What changes, in sentences that hold no secret value; a username or website set is shown.</param>
public sealed record EditPreview(EditAction Action, string Item, IReadOnlyList<string> Changes)
{
    /// <summary>Whether a removed item goes to the recycle bin.</summary>
    public bool Recycles { get; init; }

    /// <summary>Whether <c>set</c> creates the item rather than replacing its password.</summary>
    public bool Creates { get; init; }

    /// <summary>Whether a new item's path would then name two items.</summary>
    public bool SharesPath { get; init; }

    /// <summary>The item a variable is on.</summary>
    public EntryName? Entry { get; init; }

    /// <summary>The permanent ID of each item and share link in the vault that this change writes, reads or links to, which the edit is held to once allowed; a field or variable filled from another item is named before that ID.</summary>
    internal IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>The variables an <c>project set</c> or <c>project import</c> writes; it holds values and never leaves the process.</summary>
    public EnvWritePlan? Plan { get; init; }

    /// <summary>The tags an <c>project tag</c> or <c>untag</c> changes.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>The tag change's own sentences, in the order the CLI prints them.</summary>
    public IReadOnlyList<string> TagSentences { get; init; } = [];

    /// <summary>Whether <paramref name="other"/> shows a person the same change to the same items.</summary>
    /// <param name="other">The preview to compare.</param>
    /// <returns>True when the item, every sentence and every permanent ID match.</returns>
    public bool Shows(EditPreview other) =>
        other is not null
        && other.Action == Action
        && string.Equals(other.Item, Item, StringComparison.Ordinal)
        && other.Items.SequenceEqual(Items, StringComparer.Ordinal)
        && other.Changes.SequenceEqual(Changes, StringComparer.Ordinal);
}

/// <summary>An edit checked against a vault: refused, needing nothing, or ready to ask about.</summary>
public sealed record EditCheck
{
    /// <summary>Why it is refused, or null.</summary>
    public EditRefusal? Refusal { get; init; }

    /// <summary>What it would do, when it is ready.</summary>
    public EditPreview? Preview { get; init; }

    /// <summary>What the vault already holds, when nothing needs writing.</summary>
    public EditDone? Unchanged { get; init; }

    /// <summary>Why nothing needs writing, in sentences that name every item <see cref="Unchanged"/> does.</summary>
    public IReadOnlyList<string> AlreadySo { get; init; } = [];
}

/// <summary>An edit applied, or refused at the last moment.</summary>
public sealed record EditResult
{
    /// <summary>Why nothing was changed, or null.</summary>
    public EditRefusal? Refusal { get; init; }

    /// <summary>What was changed.</summary>
    public EditDone? Done { get; init; }

    /// <summary>What <see cref="Done"/>'s edit replaced, for <see cref="DoneIn"/>.</summary>
    internal ReplacedVersions? Replaced { get; init; }

    /// <summary><see cref="Done"/> as the saved vault bears it out, since a save that merged another program's change may have dropped what the edit replaced.</summary>
    /// <param name="saved">The vault open after the save, or null when it locked since.</param>
    internal EditDone? DoneIn(Vault? saved)
    {
        try
        {
            return Done is { } done && Replaced is { } replaced && saved is not null ? done with { HistoryDropped = replaced.AreLostFrom(saved) } : Done;
        }
        catch (ObjectDisposedException)
        {
            return Done;
        }
    }
}

/// <summary>What an edit is checked against besides the vault.</summary>
/// <param name="Now">The time the edit is judged at.</param>
public sealed record EditScene(DateTimeOffset Now);
