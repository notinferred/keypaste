using System.Globalization;
using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>An agent's request for a linked set, allowed once as a whole or denied.</summary>
internal sealed class SetApprovalViewModel : PromptViewModel
{
    internal SetApprovalViewModel(SetPrompt prompt)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        Client = prompt.Client;
        Count = string.Create(CultureInfo.InvariantCulture, $"{prompt.Fields.Count}");
        Label = prompt.Label ?? "none configured";
        Fields = [.. prompt.Fields.Select(field => new LinkedFieldRow(field.Field, field.ItemTitle))];
        Entries = prompt.ItemsAndFields;
        Reason = prompt.Reason;
        Scrubbed = (prompt.EntryWasAltered, prompt.ReasonWasAltered) switch
        {
            (true, true) => "The items and the reason are not what the vault holds and the agent sent: both were scrubbed.",
            (true, false) => "An item is not what the vault holds: the stored name was scrubbed.",
            (false, true) => "The reason is not what the agent sent: it was scrubbed.",
            _ => string.Empty,
        };
        Truncation = prompt.ReasonWasTruncated ? "Cut short: the full text is hashed in the audit log." : string.Empty;
    }

    /// <summary>What the requesting client calls itself. Never proof of anything.</summary>
    internal string Client { get; }

    /// <summary>How many values the set holds, as the question says it.</summary>
    internal string Count { get; }

    /// <inheritdoc/>
    protected override string Asks => $"Give {Agent} these {Count} values?";

    internal string Label { get; }

    internal string Tool { get; } = "keypaste.request_linked_set";

    /// <summary>The fields, in the order the agent named them.</summary>
    internal IReadOnlyList<LinkedFieldRow> Fields { get; }

    /// <summary>Each field's item by its group and title, for Details.</summary>
    internal string Entries { get; }

    /// <summary>The agent's words, already sanitized and capped. Untrusted text.</summary>
    internal string Reason { get; }

    /// <summary>Whose words the quote is.</summary>
    internal string SaysLabel => ApprovalViewModel.Says(Agent, Scrubbed, Truncation);

    /// <summary>The label without the agent's name, when the whole label doesn't fit.</summary>
    internal string SaysUnnamed => ApprovalViewModel.UnnamedSays(Scrubbed, Truncation);

    /// <summary>What keypaste altered or cut in the quote, or null.</summary>
    internal string? QuoteNote => ApprovalViewModel.NoteOn(Scrubbed, Truncation);

    /// <summary>The requester's words as the card shows them, sanitized, in its fixed box.</summary>
    internal string Said => Reason;

    internal string Scrubbed { get; }

    internal string Truncation { get; }

    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <inheritdoc/>
    internal override string Wants => $"wants {Count} secrets together";

    /// <inheritdoc/>
    internal override string Headline => Fields.Count > 0 ? (Fields.Count > 1 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Fields[0].Field} and {Fields.Count - 1} more") : Fields[0].Field) : Count;
}
