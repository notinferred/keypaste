using Keypaste.Core.Approval;
using Keypaste.Desktop.ViewModels.Security;

namespace Keypaste.Desktop.ViewModels;

/// <summary>Which part of a value prompt is on the card.</summary>
internal enum ValuePromptStep
{
    /// <summary>The value, with Use once as the primary.</summary>
    Value = 0,

    /// <summary>Save as a field…: which item keeps it.</summary>
    Save = 1,

    /// <summary>Link to a project variable…: which item that already holds it joins the stage.</summary>
    Link = 2,
}

/// <summary>One item a value prompt's second step lists.</summary>
/// <param name="Index">Its place in the prompt's list, which the answer names.</param>
/// <param name="Title">The item's title.</param>
/// <param name="Place">Where it is.</param>
/// <param name="Note">What choosing it does beyond the obvious, or empty.</param>
internal sealed record ValueTargetRow(int Index, string Title, string Place, string Note);

/// <summary>One value the vault holds under another name that a value prompt suggests, by item and field, never by value.</summary>
/// <param name="Index">Its place in the prompt's suggestions, which the answer names.</param>
/// <param name="Title">The item's title and the field.</param>
/// <param name="Place">Where the item is.</param>
/// <param name="Note">For a login the request names by its site, which login it is; empty otherwise.</param>
internal sealed record ValueSuggestionRow(int Index, string Title, string Place, string Note)
{
    internal bool HasNote => Note.Length > 0;
}

/// <summary>
/// A value nobody holds, asked for by an agent, a run or the shell hook, in front of the person: they type it, and Use once, the
/// primary, puts it into one command; Save as a field… and Link to a project variable… each open a second step of their own.
/// </summary>
/// <remarks>
/// Nothing is typed for them, and the agent never receives what they type. It opens with nothing focused and nothing but Deny works until
/// the card is armed; Return answers only once a control has focus, and can only use once, and a save or a link is a deliberate click away from that habit (DESIGN Interaction 8).
/// Values the vault holds under other names that the request likely means are listed with Use this, an allow like Use once, which
/// releases that value once as Allow once would; nothing is copied, so the next ask shows the suggestion again.
/// </remarks>
internal sealed partial class ValuePromptViewModel : PromptViewModel, IDisposable
{
    private readonly Clipboard.ClipboardCountdown _clipboard;
    private readonly ValuePrompt _prompt;

    /// <param name="prompt">What is asked and offered.</param>
    /// <param name="clipboard">Where a paste reads from.</param>
    /// <param name="clock">What time it is, for the clipboard.</param>
    internal ValuePromptViewModel(ValuePrompt prompt, Clipboard.IAppClipboard clipboard, TimeProvider clock)
        : base(prompt?.Identity)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        _prompt = prompt;
        _clipboard = new Clipboard.ClipboardCountdown(clipboard, clock);
        Value = new SecretField(_clipboard);
        Value.PropertyChanged += (_, _) => Refresh();
        Revealed = new SecretFieldReveal(Value);
        SaveStepCommand = new RelayCommand(() => Show(ValuePromptStep.Save), () => !IsAnswered && OffersSave && Value.HasValue);
        LinkStepCommand = new RelayCommand(() => Show(ValuePromptStep.Link), () => !IsAnswered && OffersLink);
        BackCommand = new RelayCommand(() => Show(ValuePromptStep.Value), () => !IsAnswered);
        UseThisCommand = new RelayCommand<ValueSuggestionRow>(
            row =>
            {
                // A press while the card is not in front only brings it forward, and chooses nothing.
                if (!InFrontToAllow())
                {
                    return;
                }

                ChosenSuggestion = row;

                if (AllowOnceCommand.CanExecute(null))
                {
                    AllowOnceCommand.Execute(null);
                }
                else
                {
                    ChosenSuggestion = null;
                }
            },
            _ => !IsAnswered && OnValueStep);
        SuggestionRows = [.. prompt.Suggestions.Select((suggestion, index) => new ValueSuggestionRow(
            index,
            $"{suggestion.Title} › {suggestion.FieldShown}",
            suggestion.Place,
            string.Join(" · ", new[] { LoginNote(suggestion), suggestion.Mark }.Where(note => note.Length > 0))))];

        SaveRows = [.. prompt.SaveTargets.Select((target, index) => new ValueTargetRow(
            index,
            target.IsStageItem ? $"New item {target.Title}" : target.Title,
            target.Place,
            target.IsStageItem ? $"tagged {prompt.Project} · {prompt.Stage}" : string.Empty))];
        LinkRows = [.. prompt.LinkTargets.Select((target, index) => new ValueTargetRow(
            index,
            target.Title,
            target.Place,
            target.AlsoBrings.Count == 0 ? string.Empty : $"also brings {string.Join(", ", target.AlsoBrings)}"))];
        ChosenSave = SaveRows.Count > 0 ? SaveRows[0] : null;
        ChosenLink = null;
        Scrubbed = prompt.WasAltered ? "What the requester sent is not what is shown: keypaste scrubbed it." : string.Empty;
        Truncation = prompt.ReasonWasTruncated ? "Cut short: the full text is hashed in the audit log." : string.Empty;
    }

    /// <summary>The value the person types, never shown unless they reveal it and never sent to an agent.</summary>
    internal SecretField Value { get; }

    /// <summary>The value as Reveal draws it, read only while revealed.</summary>
    internal SecretFieldReveal Revealed { get; }

    /// <summary>The part of the card on screen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OnValueStep), nameof(OnSaveStep), nameof(OnLinkStep), nameof(Title), nameof(PrimaryLabel), nameof(Consequence), nameof(ShowsPrimary))]
    internal partial ValuePromptStep Step { get; private set; }

    /// <summary>The item Save writes, once chosen.</summary>
    [ObservableProperty]
    internal partial ValueTargetRow? ChosenSave { get; set; }

    partial void OnChosenSaveChanged(ValueTargetRow? value) => Refresh();

    /// <summary>The item Link puts in the stage, once chosen; none is chosen for the person.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Consequence))]
    internal partial ValueTargetRow? ChosenLink { get; set; }

    partial void OnChosenLinkChanged(ValueTargetRow? value) => Refresh();

    /// <summary>Opens Save as a field….</summary>
    internal RelayCommand SaveStepCommand { get; }

    /// <summary>Opens Link to a project variable….</summary>
    internal RelayCommand LinkStepCommand { get; }

    /// <summary>Back to the value.</summary>
    internal RelayCommand BackCommand { get; }

    /// <summary>Use this: answers with the suggested value instead of a typed one, once the prompt is armed.</summary>
    internal RelayCommand<ValueSuggestionRow> UseThisCommand { get; }

    /// <summary>The values the vault holds under other names that the request likely means, at most three.</summary>
    internal IReadOnlyList<ValueSuggestionRow> SuggestionRows { get; }

    /// <summary>The suggestion Use this answered with, or null.</summary>
    internal ValueSuggestionRow? ChosenSuggestion { get; private set; }

    internal bool HasSuggestions => SuggestionRows.Count > 0;

    /// <summary>What Use this on a login gives away, said plainly, since an agent can name a variable after a real login to collect its password.</summary>
    private string LoginNote(ValueSuggestion suggestion) => !suggestion.IsLogin ? string.Empty : _prompt.Requester switch
    {
        ValueRequester.Agent => $"Your login for {suggestion.Login}: Use this gives {Agent} its password",
        _ => $"Your login for {suggestion.Login}: Use this puts its password into this command",
    };

    /// <summary>What Use this does, under the suggestions.</summary>
    internal string SuggestionsLine => _prompt.Requester switch
    {
        ValueRequester.Agent => $"Use this gives {Agent} that value once, as Allow once would; nothing is copied.",
        ValueRequester.Hook => "Use this loads that value into this terminal.",
        _ => "Use this puts that value into this command.",
    };

    /// <summary>The items Save may write.</summary>
    internal IReadOnlyList<ValueTargetRow> SaveRows { get; }

    /// <summary>The items Link may put in the stage.</summary>
    internal IReadOnlyList<ValueTargetRow> LinkRows { get; }

    internal bool OnValueStep => Step == ValuePromptStep.Value;

    internal bool OnSaveStep => Step == ValuePromptStep.Save;

    internal bool OnLinkStep => Step == ValuePromptStep.Link;

    /// <summary>Whether Save as a field… is offered.</summary>
    internal bool OffersSave => SaveRows.Count > 0;

    /// <summary>Whether Link to a project variable… is offered.</summary>
    internal bool OffersLink => LinkRows.Count > 0 && !_prompt.ForField;

    /// <summary>Whether Use once is offered.</summary>
    internal bool OffersUseOnce => _prompt.UseOnce == UseOnceOffer.Offered;

    /// <summary>Whether the primary button is on the card: always, except Use once where it is not offered.</summary>
    internal bool ShowsPrimary => !OnValueStep || OffersUseOnce;

    /// <summary>What the person chose, read once they answered.</summary>
    internal ValueAction Action => Step switch
    {
        ValuePromptStep.Save => ValueAction.Save,
        ValuePromptStep.Link => ValueAction.Link,
        _ when ChosenSuggestion is not null => ValueAction.UseExisting,
        _ => ValueAction.UseOnce,
    };

    /// <summary>The item chosen for a save or a link, or the suggestion used, read once they answered.</summary>
    internal int? Target => Step switch
    {
        ValuePromptStep.Save => ChosenSave?.Index,
        ValuePromptStep.Link => ChosenLink?.Index,
        _ => ChosenSuggestion?.Index,
    };

    /// <summary>The variable, or the field asked for.</summary>
    internal string Variable => _prompt.Variable;

    /// <summary>The facts line: project, stage and vault, or the item.</summary>
    internal string Facts => _prompt.ForField
        ? InVault(_prompt.Item)
        : InVault($"{_prompt.Project} · {_prompt.Stage}") + " · not saved yet";

    /// <summary>The question at the card's top, for the step on screen.</summary>
    internal string Title => Step switch
    {
        ValuePromptStep.Save => _prompt.ForField ? $"Save {Variable} in {_prompt.Item}?" : $"Save {Variable} for {_prompt.Project} · {_prompt.Stage} in which item?",
        ValuePromptStep.Link => $"Which item already holds {Variable}?",
        _ when _prompt.Protected => $"{Variable} for {_prompt.Stage} needs its own value",
        _ when _prompt.Command.Length > 0 => $"Run {_prompt.Command} with a value for {Variable}?",
        _ when _prompt.Requester == ValueRequester.Hook => $"Load {Variable} into this terminal?",
        _ => $"{Agent} wants to use {Variable}",
    };

    /// <summary>The protected stage's line, or empty.</summary>
    internal string ProtectedLine => _prompt.Protected
        ? $"Protected · asked every time. A value saved for another stage is never offered for {_prompt.Stage}."
        : string.Empty;

    internal bool IsProtected => _prompt.Protected;

    /// <summary>A run's whole command or the hook's folder, in its fixed box; empty for an agent.</summary>
    internal string Box => _prompt.Command.Length > 0 ? $"$ {_prompt.Command}"
        : _prompt.Requester == ValueRequester.Hook ? $"entering {_prompt.Directory}"
        : string.Empty;

    internal bool HasBox => Box.Length > 0;

    /// <summary>Whether the box holds a run's command rather than the hook's folder.</summary>
    internal bool HasCommand => _prompt.Command.Length > 0;

    /// <summary>The folder a run's command starts in, on its own line under the command; empty otherwise.</summary>
    internal string BoxFolder => _prompt.Command.Length > 0 && _prompt.Directory.Length > 0 ? $"in {_prompt.Directory}" : string.Empty;

    internal bool HasBoxFolder => BoxFolder.Length > 0;

    /// <summary>Whether the agent's words are on the card.</summary>
    internal bool HasReason => _prompt.Requester == ValueRequester.Agent;

    /// <summary>Who gets what is typed, under the input: for an agent, that it isn't shown it, and where Use once puts it.</summary>
    internal string NeverReceives => _prompt.Requester switch
    {
        ValueRequester.Agent when OffersUseOnce => $"{Agent} isn't shown what you type. With Use once, the next command it runs gets it, and that command can use it as it likes.",
        ValueRequester.Agent => $"{Agent} never receives what you type here.",
        ValueRequester.Hook => "Only this terminal gets it.",
        _ => "Only this command gets it.",
    };

    /// <summary>For an agent's save or link, that it never receives the value; empty for a run or the hook.</summary>
    private string AgentNeverReceives => _prompt.Requester == ValueRequester.Agent ? $" {Agent} never receives it." : string.Empty;

    /// <summary>For an agent's save, that it isn't given the value now and is asked about every time it asks for it later; empty for a run or the hook.</summary>
    private string AgentAskedLater => _prompt.Requester == ValueRequester.Agent ? $" {Agent} isn't given it now; if it asks for it later, you're asked every time." : string.Empty;

    /// <summary>Why Use once is not on the card, or empty.</summary>
    internal string NoUseOnce => _prompt.UseOnce switch
    {
        UseOnceOffer.RunOff => $"Use once isn't offered: {Agent} may not run commands, so there is no command to put it in.",
        UseOnceOffer.ForField => "Use once isn't offered for an item's field; save it, or deny.",
        _ => string.Empty,
    };

    internal bool HasNoUseOnce => NoUseOnce.Length > 0;

    /// <summary>What the primary does, in one line above the buttons.</summary>
    internal string Consequence => Step switch
    {
        ValuePromptStep.Save => $"Saved, it stays until you change it. Asked every time it is saved.{AgentAskedLater}",
        ValuePromptStep.Link => (ChosenLink is { } link && link.Note.Length > 0
            ? $"The item joins {_prompt.Project} · {_prompt.Stage}, and {link.Note}."
            : $"The item joins {_prompt.Project} · {_prompt.Stage}; nothing is typed or copied.") + AgentNeverReceives,
        _ when _prompt.Requester == ValueRequester.Hook => "Use in this terminal: it stays until the terminal leaves the folder, and keypaste keeps nothing.",
        _ when _prompt.Command.Length > 0 => $"Use once: {_prompt.Command} gets it this time and keypaste keeps nothing.",
        _ => $"Use once: {Agent}'s next run of {_prompt.Project} · {_prompt.Stage} gets it, within 2 minutes, and keypaste keeps nothing.",
    };

    /// <summary>The primary's label for the step on screen.</summary>
    internal string PrimaryLabel => Step switch
    {
        ValuePromptStep.Save => "Save",
        ValuePromptStep.Link => "Link",
        _ when _prompt.Requester == ValueRequester.Hook => "Use in this terminal",
        _ => "Use once",
    };

    /// <summary>The agent's words, already sanitized and capped. Untrusted text.</summary>
    internal string Quoted => ApprovalViewModel.Quote(_prompt.Reason);

    /// <summary>Whose words the quote is.</summary>
    internal string SaysLabel => ApprovalViewModel.Says(Agent, Scrubbed, Truncation);

    /// <summary>What keypaste altered or cut in the quote, or null.</summary>
    internal string? QuoteNote => ApprovalViewModel.NoteOn(Scrubbed, Truncation);

    internal string Scrubbed { get; }

    internal string Truncation { get; }

    /// <summary>The bridge's label for Details.</summary>
    internal string Label => _prompt.Label ?? "none configured";

    /// <summary>What the requester calls itself, for Details.</summary>
    internal string Client => _prompt.Client;

    /// <summary>The tool the request came through, for Details.</summary>
    internal string Tool => _prompt.Requester switch
    {
        ValueRequester.Run => "keypaste run",
        ValueRequester.Hook => "keypaste hook",
        _ => "keypaste.request_value",
    };

    /// <inheritdoc/>
    internal override bool AsksFromTerminal => _prompt.Requester != ValueRequester.Agent;

    /// <inheritdoc/>
    internal override string RequesterExplained => _prompt.Requester == ValueRequester.Agent
        ? base.RequesterExplained
        : "A terminal command. You likely typed it, but a script can run it too; keypaste can't check which.";

    /// <inheritdoc/>
    protected override string Asks => Title;

    /// <inheritdoc/>
    protected override bool CanAllow => Step switch
    {
        ValuePromptStep.Save => Value.HasValue && ChosenSave is not null,
        ValuePromptStep.Link => ChosenLink is not null,
        _ when ChosenSuggestion is not null => true,
        _ => OffersUseOnce && Value.HasValue,
    };

    /// <inheritdoc/>
    internal override bool IsAllow(System.Windows.Input.ICommand? command) => base.IsAllow(command) || command == UseThisCommand;

    /// <inheritdoc/>
    protected override void OnAllowsChanged()
    {
        SaveStepCommand.NotifyCanExecuteChanged();
        LinkStepCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        UseThisCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The value as typed, read once the person used or saved it; a link or a suggestion carries none.</summary>
    /// <returns>The value, or null.</returns>
    internal string? Composed() => Action is ValueAction.Link or ValueAction.UseExisting ? null : Value.Compose();

    /// <summary>Shows another step, which only a click opens.</summary>
    private void Show(ValuePromptStep step)
    {
        Step = step;
        Refresh();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Value.Dispose();
        _clipboard.Dispose();
    }

    /// <inheritdoc/>
    internal override string Wants => "wants a value";

    /// <inheritdoc/>
    internal override string Headline => _prompt.Variable;
}
