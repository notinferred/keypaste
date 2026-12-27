namespace Keypaste.Core.Requests;

/// <summary>Why an edit is refused, which a CLI turns into its exit code.</summary>
public enum EditRefusalKind
{
    /// <summary>The edit cannot be made as asked: a usage error.</summary>
    Invalid = 0,

    /// <summary>The vault disagrees with the edit, or more than one item answers.</summary>
    Conflict = 1,

    /// <summary>The item, field or variable is not there.</summary>
    NotFound = 2,
}

/// <summary>An edit refused, in keypaste's words without the verb that asked.</summary>
/// <param name="Kind">Which kind of refusal.</param>
/// <param name="Reason">The sentence, as the CLI prints it after <c>keypaste &lt;verb&gt;: </c>.</param>
public sealed record EditRefusal(EditRefusalKind Kind, string Reason)
{
    /// <summary>Whether the reason says the project it names is in the vault, so its line may carry the project's ID.</summary>
    internal bool TellsProject { get; init; }

    /// <summary>Lines printed after the reason, unprefixed.</summary>
    public IReadOnlyList<string> Then { get; init; } = [];
}

/// <summary>What an applied edit did.</summary>
public enum EditOutcome
{
    /// <summary>Nothing needed writing.</summary>
    Unchanged = 0,

    /// <summary>An item was created.</summary>
    Created = 1,

    /// <summary>An item's password, username, URL or notes were replaced.</summary>
    Updated = 2,

    /// <summary>Custom fields were set.</summary>
    FieldsSet = 3,

    /// <summary>An item went to the recycle bin.</summary>
    Recycled = 4,

    /// <summary>An item was removed for good.</summary>
    Deleted = 5,

    /// <summary>A password was replaced with a generated one.</summary>
    Rotated = 6,

    /// <summary>A custom field was removed.</summary>
    FieldRemoved = 7,

    /// <summary>A variable was added or replaced.</summary>
    KeySet = 8,

    /// <summary>A variable was removed.</summary>
    KeyRemoved = 9,

    /// <summary>A <c>.env</c> file's variables were written.</summary>
    Imported = 10,

    /// <summary>An item was tagged into an environment.</summary>
    Tagged = 11,

    /// <summary>An item was untagged out of one.</summary>
    Untagged = 12,

    /// <summary>A file was attached to an item under a new name.</summary>
    AttachmentAdded = 13,

    /// <summary>What an item's attachment holds was replaced.</summary>
    AttachmentReplaced = 14,

    /// <summary>An attachment was removed from an item.</summary>
    AttachmentRemoved = 15,

    /// <summary>A share link was ended on its service and forgotten.</summary>
    ShareRevoked = 16,

    /// <summary>Expired share links were forgotten.</summary>
    SharesForgotten = 17,

    /// <summary>A share link was made, recorded and handed back.</summary>
    ShareCreated = 18,
}

/// <summary>What an edit did, by name only, for the line the CLI prints; every name is raw, sanitized where it is printed.</summary>
/// <param name="Action">The edit.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Item">The item's path, as typed or as the vault holds it.</param>
public sealed record EditDone(EditAction Action, EditOutcome Outcome, string Item)
{
    /// <summary>The fields, tags or variable named.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>The variables written and where, never a value.</summary>
    public IReadOnlyList<EnvKeyWrite> Keys { get; init; } = [];

    /// <summary>The item a variable was written on or removed from.</summary>
    public EntryName? Entry { get; init; }

    /// <summary>Whether the new item's path now names two items.</summary>
    public bool SharesPath { get; init; }

    /// <summary>Whether a variable's own item was created and tagged.</summary>
    public bool CreatesItem { get; init; }

    /// <summary>The project a folder's verified file chose for the edit, as the vault names it; null when the edit named its project.</summary>
    public string? Project { get; init; }

    /// <summary>How many bytes an attachment written now holds; null for any other edit.</summary>
    public long? Size { get; init; }

    /// <summary>Whether the vault's history limits dropped what an item was before this edit; false from an app older than this for an edit that is not of an attachment.</summary>
    public bool HistoryDropped { get; init; }

    /// <summary>What to say once after the edit when <see cref="HistoryDropped"/>, or null.</summary>
    public string? HistoryNote => HistoryDropped
        ? HistoryWords.NotKeptBy(Keys.Where(key => key is { Change: not EnvWriteChange.Unchanged, CreatesItem: false }).Select(key => key.Entry).Distinct().Count())
        : null;

    /// <summary>The link a share made and the passphrase it generated, for the terminal that asked alone; null for any other edit.</summary>
    public ShareHandover? Handover { get; init; }
}

/// <summary>What a share made hands the terminal that asked: secrets, so nothing prints them.</summary>
/// <param name="link">The link, which holds the key.</param>
/// <param name="passphrase">The passphrase it generated, or null when the terminal typed one or none seals it.</param>
/// <param name="expires">When the service stops serving it.</param>
/// <param name="item">The UUID, as hex, of the item shared, or null.</param>
public sealed class ShareHandover(string link, string? passphrase, DateTimeOffset expires, string? item)
{
    /// <summary>The link, which holds the key.</summary>
    public string Link { get; } = link ?? throw new ArgumentNullException(nameof(link));

    /// <summary>The passphrase it generated, or null.</summary>
    public string? Passphrase { get; } = passphrase;

    /// <summary>When the service stops serving it.</summary>
    public DateTimeOffset Expires { get; } = expires;

    /// <summary>The UUID, as hex, of the item shared, or null.</summary>
    public string? Item { get; } = item;

    /// <summary>What ends the link on its service, so a terminal that could not hand it on ends it as it would a link it made; null from an app older than this field.</summary>
    public string? RevokeToken { get; init; }

    /// <inheritdoc/>
    public override string ToString() => "ShareHandover { (redacted) }";
}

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
