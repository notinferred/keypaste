using Keypaste.Core.Approval;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// A credential request more than one item answers to, in front of the person at this desktop: they pick the item the
/// agent gets, then answer as any request is answered, once.
/// </summary>
/// <remarks>
/// Nothing is picked for them, and Allow once cannot be pressed until they pick, as well as until the prompt has armed.
/// </remarks>
internal sealed partial class ItemPickViewModel : PromptViewModel
{
    private readonly IReadOnlyList<ItemCandidate> _candidates;
    private readonly bool _offersAlways;
    private readonly Keypaste.Core.Agents.AlwaysAllowLasts _lasts;
    private readonly bool _saysLastsChanged;
    private readonly string? _agent;
    private readonly string _itemTitle;
    private int _picked = -1;

    internal ItemPickViewModel(ApprovalPrompt prompt)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        _offersAlways = prompt.OffersAlways;
        _lasts = prompt.AlwaysLasts;
        _saysLastsChanged = prompt.SaysLastsChanged;
        _agent = prompt.Label;
        _candidates = prompt.Candidates;
        Rows = [.. _candidates.Select(candidate => new PickRow(candidate.Group.Length > 0 ? $"{candidate.Group} \u203A {candidate.Title}" : candidate.Title, Details(candidate), prompt.Field, candidate.Protected)
        {
            Username = candidate.Username,
            Site = candidate.Url,
        })];

        Client = prompt.Client;
        Label = prompt.Label ?? "none configured";
        Entry = prompt.Entry;
        Field = prompt.Field;
        _itemTitle = prompt.ItemTitle;
        Reason = prompt.Reason;
        Scrubbed = ApprovalViewModel.ScrubbedText(prompt);
        Truncation = ApprovalViewModel.TruncationText(prompt);
    }

    /// <summary>The items, in the vault's order.</summary>
    internal IReadOnlyList<PickRow> Rows { get; }

    /// <summary>The row the person picked, or null until they pick one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PickedIsProtected))]
    internal partial PickRow? Picked { get; set; }

    /// <summary>Whether any item is protected, so the card keeps room for its Protected line.</summary>
    internal bool AnyProtected => Rows.Any(row => row.Protected);

    /// <summary>Whether the row picked is protected, which the card says on its Protected line.</summary>
    internal bool PickedIsProtected => Picked?.Protected == true;

    partial void OnPickedChanged(PickRow? value)
    {
        // Only before the answer, which is a latch: what was picked when the person answered is what is released.
        if (!IsAnswered)
        {
            Volatile.Write(ref _picked, value is null ? -1 : IndexOf(value));
        }

        Refresh();
    }

    /// <inheritdoc/>
    internal override bool OffersAlways => _offersAlways;

    /// <inheritdoc/>
    internal override string AlwaysLabel => "Always allow";

    /// <inheritdoc/>
    internal override string AlwaysLine => AlwaysLineFor(_lasts, Agent);

    /// <inheritdoc/>
    internal override bool SaysLastsChanged => _offersAlways && _saysLastsChanged;

    /// <inheritdoc/>
    internal override string AlwaysTip => _lasts == Keypaste.Core.Agents.AlwaysAllowLasts.UntilLocked
        ? $"Don't ask again for {Agent} and this key until the vault locks: it gets the item you pick whenever it asks for {_itemTitle}. Agents \u203a Every agent sets how long this lasts."
        : $"Don't ask again for {Agent} and this key: it gets the item you pick whenever it asks for {_itemTitle}. Change it in Agents \u203a {Agent}.";

    /// <inheritdoc/>
    internal override string NoAlways => AnyProtected
        ? "Always allow: not offered, because an item here is protected and asked about every time."
        : ApprovalViewModel.NoAlwaysText(_offersAlways, _agent);

    /// <summary>The field the agent asked for.</summary>
    internal string Field { get; }

    /// <summary>The name every candidate shares, with the vault, as the card names it.</summary>
    internal string Item => InVault(_itemTitle);

    /// <summary>The meta line: the name, and how many items answer to it.</summary>
    internal string Matches => $"{Item} \u00B7 {UseText.ItemsMatch(Rows.Count)}";

    /// <summary>The question after the agent: a standard field in words with the name the items share.</summary>
    internal string Asked => ApprovalViewModel.FieldWords(Field) is { } words ? $" {words} {ApprovalViewModel.Titled(_itemTitle)}" : " ";

    /// <summary>A key the question names as it is, in the mono, or nothing for a standard field.</summary>
    internal string Key => ApprovalViewModel.FieldWords(Field) is null ? Field : string.Empty;

    /// <summary>What allowing gives, as the card's first fact.</summary>
    internal override string Gives => $"the value: {Agent} can pass it on";

    /// <inheritdoc/>
    internal override string GivesUnnamed => "the value: the agent can pass it on";

    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <summary>Whose words the quote is.</summary>
    internal string SaysLabel => ApprovalViewModel.Says(Agent, Scrubbed, Truncation);

    /// <inheritdoc/>
    internal override string SaysUnnamed => ApprovalViewModel.UnnamedSays(Scrubbed, Truncation);

    /// <summary>What keypaste altered or cut in the quote, or null.</summary>
    internal string? QuoteNote => ApprovalViewModel.NoteOn(Scrubbed, Truncation);

    /// <summary>The requester's words as the card shows them, sanitized, in its fixed box.</summary>
    internal string Said => Reason;

    /// <summary>The tool the request came through.</summary>
    internal string Tool { get; } = "keypaste.request_credential";

    /// <summary>Where the row picked as the person answered is among the candidates, or null; safe from any thread.</summary>
    internal int? PickedIndex => Volatile.Read(ref _picked) is >= 0 and var index ? index : null;

    private int IndexOf(PickRow row)
    {
        for (var i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i], row))
            {
                return i;
            }
        }

        return -1;
    }

    protected override bool CanAllow => Picked is not null;

    /// <summary>What the requesting client calls itself. Never proof of anything.</summary>
    internal string Client { get; }

    /// <inheritdoc/>
    protected override string Asks => ApprovalViewModel.FieldWords(Field) is { } words
        ? $"Give {Agent} {words} {_itemTitle}? " + UseText.Plural(Rows.Count, "{0} item answers to it", "{0} items answer to it")
        : $"Give {Agent} {Field}? " + UseText.Plural(Rows.Count, "{0} item named {1} answers to it", "{0} items named {1} answer to it", _itemTitle);

    /// <summary>The label the client's configuration gave its bridge.</summary>
    internal string Label { get; }

    /// <summary>The name the agent asked for, which every candidate has.</summary>
    internal string Entry { get; }

    /// <summary>The agent's words, already sanitized and capped. Untrusted text.</summary>
    internal string Reason { get; }

    /// <summary>What was scrubbed from the names or the reason, or nothing.</summary>
    internal string Scrubbed { get; }

    /// <summary>That the reason shown is shorter than the one sent, or nothing.</summary>
    internal string Truncation { get; }

    private static string Details(ItemCandidate candidate) =>
        string.Join(" · ", new[] { candidate.Username, candidate.Url }.Where(part => part.Length > 0));

    /// <inheritdoc/>
    internal override string Wants => "wants a secret";

    /// <inheritdoc/>
    internal override string Headline => ApprovalViewModel.FieldWords(Field) is null ? Field : $"{_itemTitle} {Field}";
}
