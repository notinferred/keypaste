using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// A run that needs a variable two items in its stage hold with different values, in front of the person: which one should the stage
/// use. Each item is a radio row with what tells it apart and its value masked; picking keeps the choice and lets the run go on.
/// </summary>
/// <remarks>
/// Only the person picks (THREATS.md T-13). It opens with the value the person entered most recently chosen, as screen 10A draws it,
/// never one an agent supplied, and with nothing focused, so a habitual Return answers nothing: Use takes the person's click, or Return
/// once they focus it (T-79).
/// </remarks>
internal sealed partial class ClashPickerViewModel : PromptViewModel
{
    private readonly ClashPrompt _prompt;

    internal ClashPickerViewModel(ClashPrompt prompt)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        _prompt = prompt;
        Options = [.. prompt.Options.Select((option, index) => new ClashOptionRow(index, option))];
        PickCommand = new RelayCommand<ClashOptionRow>(row => Picked = row, _ => !IsAnswered);
        Picked = prompt.Preselected is { } chosen && chosen >= 0 && chosen < Options.Count ? Options[chosen] : null;
    }

    /// <summary>The items, in the order the prompt gives them.</summary>
    internal IReadOnlyList<ClashOptionRow> Options { get; }

    /// <summary>Picks one row.</summary>
    internal RelayCommand<ClashOptionRow> PickCommand { get; }

    /// <summary>The row picked: the one the prompt chose to start, if any, until the person picks another.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrimaryLabel))]
    internal partial ClashOptionRow? Picked { get; set; }

    partial void OnPickedChanged(ClashOptionRow? value)
    {
        foreach (var option in Options)
        {
            option.IsPicked = ReferenceEquals(option, value);
        }

        Refresh();
    }

    /// <summary>The question.</summary>
    internal string Title => $"Which {_prompt.Variable} should {_prompt.Project} · {_prompt.Stage} use?";

    /// <summary>The meta line's words before the project: how many items hold the variable.</summary>
    internal string Facts => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Options.Count} items hold different values");

    /// <summary>The project the variable belongs to, named after the count in the mono.</summary>
    internal string Project => _prompt.Project;

    /// <summary>The primary's label.</summary>
    internal string PrimaryLabel => Picked is { } picked ? $"Use {picked.Title}" : "Use";

    /// <summary>A run's command when no agent's words are shown; empty otherwise.</summary>
    internal string Box => _prompt.Requester == ValueRequester.Agent ? string.Empty : _prompt.Command;

    internal bool HasBox => Box.Length > 0;

    internal bool HasReason => _prompt.Requester == ValueRequester.Agent && _prompt.Reason.Length > 0;

    /// <summary>The requester's words as the card shows them, sanitized, in its fixed box.</summary>
    internal string Said => _prompt.Reason;

    internal string SaysLabel => ApprovalViewModel.Says(Agent, string.Empty, string.Empty);


    /// <summary>The label without the agent's name, when the whole label doesn't fit.</summary>

#pragma warning disable CA1822 // An instance member: a compiled binding reads the card's model, not a type's constants.
    internal string SaysUnnamed => ApprovalViewModel.UnnamedSays(string.Empty, string.Empty);
#pragma warning restore CA1822

    internal string Client => _prompt.Client;

    /// <summary>The item picked, read once the person answered.</summary>
    internal int? Pick => Picked?.Index;

    /// <inheritdoc/>
    protected override string Asks => Title;

    /// <inheritdoc/>
    internal override bool AsksFromTerminal => _prompt.Requester != ValueRequester.Agent;

    /// <inheritdoc/>
    protected override bool CanAllow => Picked is not null;

    /// <inheritdoc/>
    protected override void OnAllowsChanged() => PickCommand.NotifyCanExecuteChanged();

    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <inheritdoc/>
    internal override string Wants => "wants a secret";

    /// <inheritdoc/>
    internal override string Headline => _prompt.Variable;
}
