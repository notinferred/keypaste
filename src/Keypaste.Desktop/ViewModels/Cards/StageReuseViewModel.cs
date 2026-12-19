using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// Another stage's value offered for a stage that lacks the variable, in front of the person: Enter another value is the primary
/// and answers Return; Use for the stage, which saves the other stage's value as this stage's, is a click alone at the left.
/// </summary>
/// <remarks>Offered, never assumed: a habitual Return opens the value prompt and copies nothing (DESIGN Interaction 8). Never shown for a protected stage.</remarks>
internal sealed class StageReuseViewModel : PromptViewModel
{
    private readonly StageReuseOffer _offer;
    private StageReuseChoice _choice = StageReuseChoice.EnterAnother;

    internal StageReuseViewModel(StageReuseOffer offer)
        : base(offer?.Asked.Identity)
    {
        ArgumentNullException.ThrowIfNull(offer);

        _offer = offer;
        ReuseCommand = new RelayCommand(
            () =>
            {
                _choice = StageReuseChoice.Reuse;
                AllowOnceCommand.Execute(null);
            },
            () => AllowOnceCommand.CanExecute(null));
        Scrubbed = offer.Asked.WasAltered ? "What the requester sent is not what is shown: keypaste scrubbed it." : string.Empty;
        Truncation = offer.Asked.ReasonWasTruncated ? "Cut short: the full text is hashed in the audit log." : string.Empty;
    }

    /// <inheritdoc/>
    internal override bool AsksFromTerminal => _offer.Asked.Requester != ValueRequester.Agent;

    /// <summary>Uses the other stage's value for this stage; a click only, never Return.</summary>
    internal RelayCommand ReuseCommand { get; }

    /// <summary>What the person chose, read once they answered.</summary>
    internal StageReuseChoice Choice => _choice;

    internal string Variable => _offer.Asked.Variable;

    internal string FromStage => _offer.FromStage;

    internal string Stage => _offer.Asked.Stage;

    /// <summary>The question.</summary>
    internal string Title => $"{Variable} is saved for {FromStage}. Use the same value for {Stage}?";

    /// <summary>The facts line: project, stage, and where the other stage's value is.</summary>
    internal string Facts => $"{_offer.Asked.Project} · {Stage} · from {InVault(_offer.FromItem)}";

    /// <summary>The reuse button's label.</summary>
    internal string ReuseLabel => $"Use for {Stage}";

    /// <summary>What each answer does.</summary>
    internal string Consequence =>
        $"Use for {Stage} saves {FromStage}'s value as {Stage}'s {Variable}; changing one later doesn't change the other. Enter another value opens the value prompt.";

    /// <summary>A run's command or the hook's folder, in its fixed box; empty for an agent.</summary>
    internal string Box => _offer.Asked.Command.Length > 0 ? $"$ {_offer.Asked.Command}"
        : _offer.Asked.Requester == ValueRequester.Hook ? $"entering {_offer.Asked.Directory}"
        : string.Empty;

    internal bool HasBox => Box.Length > 0;

    internal bool HasReason => _offer.Asked.Requester == ValueRequester.Agent;

    /// <summary>The requester's words as the card shows them, sanitized, in its fixed box.</summary>
    internal string Said => _offer.Asked.Reason;

    internal string SaysLabel => ApprovalViewModel.Says(Agent, Scrubbed, Truncation);

    internal string? QuoteNote => ApprovalViewModel.NoteOn(Scrubbed, Truncation);

    internal string Scrubbed { get; }

    internal string Truncation { get; }

    internal string Label => _offer.Asked.Label ?? "none configured";

    internal string Client => _offer.Asked.Client;

    /// <inheritdoc/>
    protected override string Asks => Title;

    /// <inheritdoc/>
    internal override bool IsAllow(System.Windows.Input.ICommand? command) => base.IsAllow(command) || command == ReuseCommand;

    /// <inheritdoc/>
    protected override void OnAllowsChanged() => ReuseCommand.NotifyCanExecuteChanged();

    /// <inheritdoc/>
    internal override string Wants => "wants a value for a stage";

    /// <inheritdoc/>
    internal override string Headline => Variable;
}
