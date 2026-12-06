using Keypaste.Core.Approval;

namespace Keypaste.App.ViewModels;

/// <summary>One place an agent's value may go, as the card's picker shows it.</summary>
/// <param name="Index">Its place in the prompt's list, which the answer names.</param>
/// <param name="Text">What the picker says: Save in new item Stripe, or Save in an existing item.</param>
/// <param name="Title">The item's title, which the rotation line and the consequence name.</param>
/// <param name="Replaces">Whether saving there replaces a value it holds.</param>
/// <param name="Changed">When the value it replaces last changed and by whom where known, in keypaste's words; empty otherwise.</param>
internal sealed record SuppliedTargetRow(int Index, string Text, string Title, bool Replaces, string Changed)
{
    /// <inheritdoc/>
    public override string ToString() => Text;
}

/// <summary>
/// A value an agent hands over, in front of the person: the question first, the value masked with Reveal, where it would be saved,
/// its origin and the suggestion to rotate it on the warning line, the agent's words apart, then Deny or Save.
/// </summary>
/// <remarks>
/// Asked every time, with no Always allow (THREATS.md T-79). It opens with nothing focused; Return never presses Save, so Save takes a click
/// once the card is armed and, where it replaces a value, only once the person confirms that. The value goes nowhere but the vault, and
/// never back to the agent.
/// </remarks>
internal sealed partial class SuppliedValueViewModel : PromptViewModel
{
    private readonly SuppliedValuePrompt _prompt;

    internal SuppliedValueViewModel(SuppliedValuePrompt prompt)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        _prompt = prompt;
        Revealed = new PromptValueReveal(prompt.Value);
        Targets = [.. prompt.Targets.Select((target, index) => new SuppliedTargetRow(
            index,
            target.Creates ? $"Save in new item {target.Title}" : target.Replaces ? $"Replace the value in {target.Title}" : $"Save in {target.Title} · {target.Place}",
            target.Title,
            target.Replaces,
            target.Changed))];
        Chosen = Targets.Count > 0 ? Targets[0] : null;
        Scrubbed = prompt.WasAltered ? "What the agent sent is not what is shown: keypaste scrubbed it." : string.Empty;
        Truncation = prompt.ReasonWasTruncated ? "Cut short: the full text is hashed in the audit log." : string.Empty;
    }

    /// <summary>The agent's value as Reveal draws it.</summary>
    internal PromptValueReveal Revealed { get; }

    /// <summary>Where it may go.</summary>
    internal IReadOnlyList<SuppliedTargetRow> Targets { get; }

    /// <summary>Whether there is more than one place to choose from.</summary>
    internal bool OffersChoice => Targets.Count > 1;

    /// <summary>Where it goes, the first to start.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Warning), nameof(Consequence), nameof(Replaces), nameof(ReplaceLine), nameof(ChosenText))]
    internal partial SuppliedTargetRow? Chosen { get; set; }

    partial void OnChosenChanged(SuppliedTargetRow? value)
    {
        ConfirmsReplace = false;
        Refresh();
    }

    /// <summary>Whether the person confirmed replacing the value the chosen item holds.</summary>
    [ObservableProperty]
    internal partial bool ConfirmsReplace { get; set; }

    partial void OnConfirmsReplaceChanged(bool value) => Refresh();

    /// <summary>The chosen place, as the picker shows it.</summary>
    internal string ChosenText => Chosen?.Text ?? string.Empty;

    /// <summary>Whether the chosen place holds a value Save replaces.</summary>
    internal bool Replaces => Chosen?.Replaces == true;

    /// <summary>What confirming a replace means.</summary>
    internal string ReplaceLine => Chosen?.Changed is { Length: > 0 } changed
        ? $"Replace {_prompt.Field} in {Chosen.Title}, {changed}; the old value stays in its history."
        : $"Replace {_prompt.Field} in {Chosen?.Title}; the old value stays in its history.";

    /// <summary>The question.</summary>
    internal string Title => $"Save {Agent}'s value as {_prompt.Field}?";

    /// <summary>The facts line: the project and stage, or the item.</summary>
    internal string Facts => _prompt.ForProject ? InVault($"{_prompt.Project} · {_prompt.Stage}") : InVault(Targets.Count > 0 ? Targets[0].Title : _prompt.Field);

    /// <summary>The value field's label.</summary>
    internal string ValueLabel => $"Value from {Agent}";

    /// <summary>The origin, the suggestion to rotate, and that a key of unknown source may be an attacker's, on the warning line.</summary>
    internal string Warning => $"It will be marked \"{SuppliedValuePrompt.OriginOf(Agent)}\". Rotate it at {Chosen?.Title ?? "its issuer"} when you can. Save it only if you know where this key came from.";

    /// <summary>What Save does.</summary>
    internal string Consequence => _prompt.ForProject
        ? $"keypaste keeps it in {Chosen?.Title} for {_prompt.Project} · {_prompt.Stage} until you change it. Asked every time."
        : $"keypaste keeps it in {Chosen?.Title} until you change it. Asked every time.";

    internal string Quoted => ApprovalViewModel.Quote(_prompt.Reason);

    internal string SaysLabel => ApprovalViewModel.Says(Agent, Scrubbed, Truncation);

    internal string? QuoteNote => ApprovalViewModel.NoteOn(Scrubbed, Truncation);

    internal string Scrubbed { get; }

    internal string Truncation { get; }

    internal string Label => _prompt.Label ?? "none configured";

    internal string Client => _prompt.Client;

    /// <summary>The tool the request came through.</summary>
    internal string Tool { get; } = "keypaste.request_save";

    /// <summary>The place chosen, read once the person saved.</summary>
    internal int? Target => Chosen?.Index;

    /// <inheritdoc/>
    protected override string Asks => Title;

    /// <inheritdoc/>
    /// <remarks>A value a model handed over is saved only by a click, never by a habitual Return.</remarks>
    internal override bool AnswersReturn => false;

    /// <inheritdoc/>
    protected override bool CanAllow => Chosen is not null && (!Chosen.Replaces || ConfirmsReplace);
}
