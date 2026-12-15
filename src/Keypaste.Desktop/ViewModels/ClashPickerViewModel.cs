using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One item a clash picker lists, as a radio row: its title and place, what tells it apart, and its value masked.</summary>
internal sealed partial class ClashOptionRow : ObservableObject
{
    internal ClashOptionRow(int index, ClashOption option)
    {
        Index = index;
        Title = option.Title;
        Place = option.Place;
        Changed = option.Changed;
        Origin = option.Origin;
        Revealed = new PromptValueReveal(option.Value);
    }

    /// <summary>Its place in the prompt's list, which the answer names.</summary>
    internal int Index { get; }

    internal string Title { get; }

    internal string Place { get; }

    internal string Changed { get; }

    internal string Origin { get; }

    internal bool HasOrigin => Origin.Length > 0;

    internal bool HasChanged => Changed.Length > 0 && !HasOrigin;

    /// <summary>Its value as Reveal draws it.</summary>
    internal PromptValueReveal Revealed { get; }

    /// <summary>Whether it is the one picked.</summary>
    [ObservableProperty]
    internal partial bool IsPicked { get; set; }
}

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

    /// <summary>The line under it.</summary>
    internal string Facts => Options.Count == 2 ? "Two items hold it with different values" : $"{Options.Count} items hold it with different values";

    /// <summary>The primary's label.</summary>
    internal string PrimaryLabel => Picked is { } picked ? $"Use {picked.Title}" : "Use";

    /// <summary>What picking does.</summary>
    internal string Consequence =>
        $"The one you pick answers for {_prompt.Project} · {_prompt.Stage} until you change it in Projects; {(Options.Count == 2 ? "the other keeps its value" : "the others keep their values")}."
        + (_prompt.Command.Length > 0 ? $" {_prompt.Command} gets it once." : string.Empty);

    /// <summary>A run's command when no agent's words are shown; empty otherwise.</summary>
    internal string Box => _prompt.Requester == ValueRequester.Agent ? string.Empty : _prompt.Command.Length > 0 ? $"$ {_prompt.Command}" : string.Empty;

    internal bool HasBox => Box.Length > 0;

    internal bool HasReason => _prompt.Requester == ValueRequester.Agent && _prompt.Reason.Length > 0;

    internal string Quoted => ApprovalViewModel.Quote(_prompt.Reason);

    internal string SaysLabel => ApprovalViewModel.Says(Agent, string.Empty, string.Empty);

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
    internal override string Wants => "wants a value two items hold";

    /// <inheritdoc/>
    internal override string Headline => _prompt.Variable;
}
