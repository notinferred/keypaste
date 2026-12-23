using Keypaste.Core;
using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One credential request in front of the person at this desktop, answered once.</summary>
internal sealed class ApprovalViewModel : PromptViewModel
{
    private readonly bool _offersAlways;
    private readonly Keypaste.Core.Agents.AlwaysAllowLasts _lasts;
    private readonly string _itemTitle;

    internal ApprovalViewModel(ApprovalPrompt prompt)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        _offersAlways = prompt.OffersAlways;
        _lasts = prompt.AlwaysLasts;
        _itemTitle = prompt.ItemTitle;
        Client = prompt.Client;
        Label = prompt.Label ?? "none configured";
        Entry = prompt.Entry;
        Field = prompt.Field;
        Protected = prompt.Protected;
        TypedForLine = TypedForText(prompt.TypedFor);
        Typed = prompt.Typed;
        Reason = prompt.Reason;
        Scrubbed = ScrubbedText(prompt);
        Truncation = TruncationText(prompt);
    }

    /// <summary>Whose words a reason is, said above it whatever it says, and that keypaste altered or cut what it shows.</summary>
    internal static string Says(string agent, string scrubbed, string truncation) =>
        $"{agent} says (not verified){(scrubbed.Length > 0 ? " \u00b7 altered by keypaste" : string.Empty)}{(truncation.Length > 0 ? " \u00b7 cut short" : string.Empty)}";

    /// <summary>The label without the agent's name, for when the name and the rest don't fit one line: the notes always show.</summary>
    internal static string UnnamedSays(string scrubbed, string truncation) =>
        $"Their words (not verified){(scrubbed.Length > 0 ? " \u00b7 altered by keypaste" : string.Empty)}{(truncation.Length > 0 ? " \u00b7 cut short" : string.Empty)}";

    /// <summary>What pointing at a quote's label says when keypaste altered or cut it, or null when it did neither.</summary>
    internal static string? NoteOn(string scrubbed, string truncation) =>
        string.Join(" ", new[] { scrubbed, truncation }.Where(note => note.Length > 0)) is { Length: > 0 } note ? note : null;

    /// <summary>A field a question names in words, such as "the password for", or null for a key named as it is.</summary>
    internal static string? FieldWords(string field) => field switch
    {
        "password" => "the password for",
        "username" => "the username for",
        "url" => "the URL for",
        "notes" => "the notes for",
        CredentialFields.Totp => "the one-time code for",
        _ => null,
    };

    /// <summary>An item's title as a question names it, cut so it never wraps the question past two lines.</summary>
    internal static string Titled(string title) => title.Length > TitleLength ? string.Concat(title.AsSpan(0, TitleLength - 1), "\u2026") : title;

    /// <summary>The longest item title a question holds.</summary>
    internal const int TitleLength = 32;

    /// <inheritdoc/>
    internal override bool OffersAlways => _offersAlways;

    /// <inheritdoc/>
    internal override string AlwaysLabel => "Always allow";

    /// <inheritdoc/>
    internal override string AlwaysLine => AlwaysLineFor(_lasts, Agent);

    /// <summary>What was scrubbed from the item or the reason, or nothing.</summary>
    internal static string ScrubbedText(ApprovalPrompt prompt) => (prompt.EntryWasAltered, prompt.ReasonWasAltered) switch
    {
        (true, true) => "The item and the reason are not what the vault holds and the agent sent: both were scrubbed.",
        (true, false) => "The item is not what the vault holds: the stored name was scrubbed.",
        (false, true) => "The reason is not what the agent sent: it was scrubbed.",
        _ => string.Empty,
    };

    /// <summary>That the reason shown is shorter than the one sent, or nothing.</summary>
    internal static string TruncationText(ApprovalPrompt prompt) =>
        prompt.ReasonWasTruncated ? "Cut short: the full text is hashed in the audit log." : string.Empty;

    /// <summary>The item as the card names it: its title and its vault.</summary>
    internal string Item => InVault(_itemTitle);

    /// <summary>Whether the item belongs to a protected environment, asked every time.</summary>
    internal bool Protected { get; }

    /// <summary>That the person typed this value for this agent, which is why it is asked every time; or empty.</summary>
    internal string TypedForLine { get; }

    /// <summary>The field's type and what a release of it gives, such as <c>one-time code: current code only</c>; empty when none is known.</summary>
    internal string Typed { get; }

    internal bool HasTyped => Typed.Length > 0;

    internal bool HasTypedFor => TypedForLine.Length > 0;

    /// <summary>The line a value the person typed at an agent's request shows, naming the agent and the day; empty for any other value.</summary>
    internal static string TypedForText(TypedMark? mark) => mark is null
        ? string.Empty
        : $"You typed this for {Keypaste.Core.DisplayTextSanitizer.Sanitize(mark.Client).Text} on {mark.On.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}.";

    /// <summary>Whose words the quote is.</summary>
    internal string SaysLabel => Says(Agent, Scrubbed, Truncation);

    /// <inheritdoc/>
    internal override string SaysUnnamed => ApprovalViewModel.UnnamedSays(Scrubbed, Truncation);

    /// <summary>What keypaste altered or cut in the quote, or null.</summary>
    internal string? QuoteNote => NoteOn(Scrubbed, Truncation);

    /// <summary>The requester's words as the card shows them, sanitized, in its fixed box.</summary>
    internal string Said => Reason;

    /// <summary>What allowing gives, as the card's first fact.</summary>
    internal override string Gives => $"the value: {Agent} can pass it on";

    /// <inheritdoc/>
    internal override string GivesUnnamed => "the value: the agent can pass it on";

    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <summary>What the requesting client calls itself. Never proof of anything.</summary>
    internal string Client { get; }

    /// <summary>The tool the request came through, an attachment's or a field's.</summary>
    internal string Tool => Field.StartsWith(CredentialFields.Attachment + " ", StringComparison.Ordinal)
        ? "keypaste.request_attachment"
        : "keypaste.request_credential";

    /// <inheritdoc/>
    protected override string Asks => FieldWords(Field) is { } words ? $"Give {Agent} {words} {_itemTitle}?" : $"Give {Agent} {Field} from {_itemTitle}?";

    /// <summary>The label the client's configuration gave its bridge.</summary>
    internal string Label { get; }

    /// <summary>The item's group and title, shown under Details.</summary>
    internal string Entry { get; }

    internal string Field { get; }

    /// <summary>The agent's words, already sanitized and capped. Untrusted text.</summary>
    internal string Reason { get; }

    /// <summary>What was scrubbed from the entry or the reason, or nothing.</summary>
    internal string Scrubbed { get; }

    /// <summary>That the reason shown is shorter than the one sent, or nothing.</summary>
    internal string Truncation { get; }

    /// <inheritdoc/>
    internal override string Wants => "wants a secret";

    /// <inheritdoc/>
    internal override string Headline => FieldWords(Field) is null ? Field : $"{_itemTitle} {Field}";
}
