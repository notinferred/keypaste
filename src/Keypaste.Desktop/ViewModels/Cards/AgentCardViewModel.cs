using System.ComponentModel;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// The card for an agent's request (DESIGN, approval card family): who asks, what for and the agent's own words; then Deny, an answer for
/// this one time and Always allow, which turns the card into its second step (<c>AgentCardViewModel.Always.cs</c>). Every word on it is
/// made from the request (<see cref="AskWords"/>) or from the sentences its yes would write (<see cref="YesWords"/>).
/// </summary>
internal sealed partial class AgentCardViewModel : PromptViewModel, IDisposable
{
    private readonly IAccessReader _access;
    private readonly TimeProvider _clock;
    private readonly ClipboardCountdown? _clipboard;
    private readonly Func<string?>? _otherValue;

    /// <summary>A card for a request.</summary>
    /// <param name="ask">The request.</param>
    /// <param name="access">What decides, which says what a yes would come to.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="clipboard">Where a key the person types is pasted from, or null for none.</param>
    /// <param name="otherValue">Reads the other environment's value (<see cref="AgentAsk.AlsoIn"/>) once the person asks for it.</param>
    /// <param name="canKeep">Whether a yes for later can be kept.</param>
    internal AgentCardViewModel(AgentAsk ask, IAccessReader access, TimeProvider clock, IAppClipboard? clipboard = null, Func<string?>? otherValue = null, bool canKeep = true)
        : this(ask, null, access, clock, clipboard, otherValue, canKeep)
    {
    }

    /// <summary>A card for a setting an agent suggests, which is the second step alone, filled in.</summary>
    /// <param name="suggestion">What it suggests.</param>
    /// <param name="access">What decides.</param>
    /// <param name="clock">The clock.</param>
    internal AgentCardViewModel(AgentSuggestion suggestion, IAccessReader access, TimeProvider clock)
        : this(suggestion.Yes.Ask, suggestion, access, clock, null, null, canKeep: true)
    {
    }

    private AgentCardViewModel(AgentAsk ask, AgentSuggestion? suggestion, IAccessReader access, TimeProvider clock, IAppClipboard? clipboard, Func<string?>? otherValue, bool canKeep)
        : base(new RequesterIdentity(AskWords.AgentName(ask), null))
    {
        (Ask, Suggestion, _access, _clock, _otherValue, CanKeep) = (ask, suggestion, access, clock, otherValue, canKeep);
        IsChoosing = suggestion is not null;
        Words = AskWords.Of(ask);
        DetailsOpen = Words.IsCut;
        Options = [.. Words.Rows.Select(row => new AgentCardOption(row, IsOneKey(ask) ? LastUsed(row.Key) : string.Empty))];
        Versions = ask.For == AskedFor.Replace && ask.Keys is [var current, var next]
            ? [new AgentCardVersion("Current", LastUsed(current)), new AgentCardVersion("New", LastUsed(next))]
            : [];

        Expiry = Options.Count > 0 ? null : KeyExpiry.Of(ask, clock.GetLocalNow());
        ChooseCommand = new RelayCommand(Choose, () => CanAllow && OffersChoosing && !IsAnswered && !IsChoosing);
        BackCommand = new RelayCommand(GoBack, () => IsChoosing && !IsSuggestion && !IsAnswered);
        KeepCommand = new RelayCommand(Keep, () => IsChoosing && AlwaysAllowCommand.CanExecute(null));
        GenerateCommand = new RelayCommand(Generate, () => !IsAnswered);
        UseOtherCommand = new RelayCommand(UseOther, () => !IsAnswered);

        if (ask.For == AskedFor.Add)
        {
            _clipboard = new ClipboardCountdown(clipboard ?? NoClipboard.Instance, clock);
            Value = new SecretField(_clipboard);
            Value.PropertyChanged += (_, _) =>
            {
                Refresh();
                HasBegun |= Value.HasValue;
            };
        }

        Start(Picked is null && Options.Count > 0 ? null : ask);
    }

    /// <summary>The request.</summary>
    internal AgentAsk Ask { get; }

    /// <summary>The setting it suggests, or null for a request.</summary>
    internal AgentSuggestion? Suggestion { get; }

    /// <summary>Whether it suggests a setting.</summary>
    internal bool IsSuggestion => Suggestion is not null;

    /// <summary>Who asks, at the head of the card.</summary>
    internal string Head => IsSuggestion ? $"{RequesterAgent} suggests a setting" : RequesterAgent;

    /// <summary>What the card says of it.</summary>
    internal AskWords Words { get; }

    /// <summary>The mark of the agent's tool, or null for one keypaste doesn't know.</summary>
    internal string? Mark => Marks.OfTool(Ask.Tool);

    /// <summary>What it asks, or the second step's heading.</summary>
    internal string Question => Suggestion is not null && Terms is not null ? AgentSuggestion.Question(Terms) : IsChoosing ? "Always allow" : Words.Question;

    /// <summary>What it is for: a command, an address or a place, and the keys.</summary>
    internal IReadOnlyList<Word> FirstLine => Words.Lines.Count > 0 ? Words.Lines[0] : [];

    /// <summary>The line under it.</summary>
    internal IReadOnlyList<Word> SecondLine => Words.Lines.Count > 1 ? Words.Lines[1] : [];

    /// <summary>Whether the first line has words.</summary>
    internal bool HasFirstLine => FirstLine.Count > 0;

    /// <summary>Whether the second line has words.</summary>
    internal bool HasSecondLine => SecondLine.Count > 0;

    /// <summary>Whether anything stands between the question and the agent's words.</summary>
    internal bool HasLines => !IsSuggestion && (HasFirstLine || HasHint);

    /// <summary>The icon before the line saying who sees the value.</summary>
    internal string HintIcon => Words.Hint == AskHint.SentByAgent ? "eye" : "eye-off";

    /// <summary>The service's mark before that line.</summary>
    internal string? HintMark => Words.Hint == AskHint.IssuedBy ? Marks.OfService(Ask.IssuedBy) : null;

    /// <summary>What a command's keys change besides being used, or nothing.</summary>
    internal bool HasWarning => Words.Warning.Count > 0;

    /// <summary>Whether anything says who sees the value.</summary>
    internal bool HasHint => Words.Hint != AskHint.None;

    /// <summary>The agent's words, with whose they are and that nothing checked them.</summary>
    internal string Said => $"Says, not verified: “{Words.Reason}”";

    /// <summary>Whether the agent said why.</summary>
    internal bool HasSaid => Words.Reason.Length > 0 && (IsAsking || IsSuggestion);

    /// <summary>The keys the person picks from.</summary>
    internal IReadOnlyList<AgentCardOption> Options { get; }

    /// <summary>Whether the person picks a key.</summary>
    internal bool HasOptions => Options.Count > 0;

    /// <summary>The key picked, or null until one is; nothing is picked for the person.</summary>
    [ObservableProperty]
    internal partial AgentCardOption? Picked { get; set; }

    partial void OnPickedChanged(AgentCardOption? value)
    {
        Expiry = value is null ? null : KeyExpiry.Of(Ask.Picked(value.Key), _clock.GetLocalNow());
        Start(value is null ? null : Ask.Picked(value.Key));
        Refresh();
    }

    /// <summary>What it says of a key that has expired or soon does, or null. Among keys to pick from, only of the one picked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpiryWords), nameof(HasExpiry), nameof(HasExpired), nameof(ExpirySaid))]
    internal partial KeyExpiry? Expiry { get; private set; }

    /// <summary>That line.</summary>
    internal IReadOnlyList<Word> ExpiryWords => Expiry?.Words ?? [];

    /// <summary>Whether it shows.</summary>
    internal bool HasExpiry => Expiry is not null;

    /// <summary>Whether a key has expired, which the line is drawn as a warning for.</summary>
    internal bool HasExpired => Expiry is { HasExpired: true };

    /// <summary>What a screen reader is told as a key is picked; the opening says it otherwise, so it is said once.</summary>
    internal string ExpirySaid => HasOptions ? Word.Join(ExpiryWords) : string.Empty;

    /// <summary>The two values a card asks to switch between, by when each was used and never by what it is.</summary>
    internal IReadOnlyList<AgentCardVersion> Versions { get; }

    /// <summary>Whether it asks to switch one value for another.</summary>
    internal bool HasVersions => Versions.Count > 0;

    /// <summary>What the person types for a key that isn't saved, or null. The agent isn't sent it.</summary>
    internal SecretField? Value { get; }

    /// <summary>Whether the person types a value.</summary>
    internal bool HasValue => Value is not null;

    /// <summary>What the empty field says where the value takes the place of one that is there.</summary>
    internal string? ValuePlaceholder => Ask.IsOverAKey ? Strings.NewValue : null;

    /// <summary>Fills the value with one keypaste makes.</summary>
    internal RelayCommand GenerateCommand { get; }

    /// <summary>Fills the value with the other environment's.</summary>
    internal RelayCommand UseOtherCommand { get; }

    /// <summary>What that button says.</summary>
    internal string UseOtherLabel => Ask.AlsoIn is { } other ? $"Use {ShownName.Of(other)}’s value" : string.Empty;

    /// <summary>Whether another environment has a value to use.</summary>
    internal bool OffersOther => Value is not null && Ask.AlsoIn is not null && _otherValue is not null;

    /// <summary>The first answer, which gives nothing.</summary>
    internal string DenyLabel => Ask.For switch
    {
        AskedFor.Add => "Not now",
        AskedFor.Pick or AskedFor.PickToRead => "None",
        _ => "Deny",
    };

    /// <summary>Whether the first answer refuses, and so is drawn in the danger colour, rather than leaving a question for later.</summary>
    internal bool IsRefusal => Ask.For != AskedFor.Add;

    /// <summary>The answer for this one time.</summary>
    internal string OnceLabel => Ask.For switch
    {
        AskedFor.Add => Ask.IsOverAKey ? "Replace" : "Save",
        AskedFor.MoveIn => "Move it",
        _ => "Allow once",
    };

    /// <summary>Whether the person has begun to answer: typed, or pressed Generate or Always allow. From then the card waits for them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTimer))]
    internal partial bool HasBegun { get; private set; }

    partial void OnHasBegunChanged(bool value) => Began?.Invoke();

    /// <summary>Told once the person has begun to answer.</summary>
    internal Action? Began { get; set; }

    /// <summary>Whether the card counts down: not one the person types a key into, nor once they have begun to answer.</summary>
    internal bool HasTimer => !HasBegun && Value is null && !IsExpired;

    /// <inheritdoc/>
    internal override bool StaysOnceEnded => false;

    /// <inheritdoc/>
    protected override string AtTheEnd => "Joins the waiting list";

    /// <inheritdoc/>
    protected override string TimeSaid(string limit) => HasTimer ? $"After {limit} it waits in the list." : "It waits for you.";

    /// <inheritdoc/>
    internal override string RequesterExplained => Ask.Tool is null
        ? "The name the agent gave itself; keypaste can't check it."
        : "The AI tool this connection was set up for. Another program on this computer could use the same name.";

    /// <summary>What a screen reader is told as the card or its second step opens.</summary>
    internal string Announced => IsChoosing && _stepSaid.Length > 0 ? _stepSaid : Opening;

    /// <inheritdoc/>
    protected override string Asks => IsSuggestion
        ? $"{Head}: {Question} {ReasonSaid} {RowsSaid}"
        : string.Join(' ', ((string[])[$"{Agent}:", Words.Question, Word.Join(FirstLine), Word.Join(SecondLine), Words.HintText, ReasonSaid, HasWarning ? $"{Word.Join(Words.Warning)}." : string.Empty, HasExpiry ? $"{Word.Join(ExpiryWords)}." : string.Empty]).Where(part => part.Length > 0));

    private string ReasonSaid => Words.Reason.Length == 0 ? string.Empty : $"Says, not verified: “{ShownName.Cut(Words.Reason, 200)}”";

    /// <inheritdoc/>
    internal override string Wants => string.Empty;

    /// <inheritdoc/>
    internal override bool HasDetails => (IsAsking || IsSuggestion) && Words.Facts.Count > 0;

    /// <summary>Whether the line about an expiry stands under Details or under the warning, and so needs room above it.</summary>
    internal bool HasNoteAbove => ShowsDetails || HasWarning;

    /// <summary>Whether Details shows: open, and not on the second step.</summary>
    internal bool ShowsDetails => HasDetails && DetailsOpen;

    /// <inheritdoc/>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        switch (e.PropertyName)
        {
            case nameof(DetailsOpen):
                OnPropertyChanged(nameof(ShowsDetails));
                OnPropertyChanged(nameof(HasNoteAbove));
                break;
            case nameof(Opening):
                OnPropertyChanged(nameof(Announced));
                break;
            case nameof(IsExpired):
                OnPropertyChanged(nameof(HasTimer));
                break;
            default:
                break;
        }
    }

    /// <inheritdoc/>
    protected override bool CanAllow => (!HasOptions || Picked is not null) && (Value is null || Value.HasValue);

    /// <summary>The value the person typed, read once they saved it.</summary>
    /// <returns>The value.</returns>
    internal string Composed() => Value?.Compose() ?? string.Empty;

    /// <inheritdoc/>
    public void Dispose()
    {
        Value?.Dispose();
        _clipboard?.Dispose();
    }

    private void Generate()
    {
        HasBegun = true;
        Value?.Generate(SecretRecipe.Default);
    }

    private void UseOther()
    {
        if (_otherValue?.Invoke() is { } value)
        {
            Value?.Replace(value);
        }
    }

    // One key found with several values, which their names can't tell apart.
    private static bool IsOneKey(AgentAsk ask) => ask.For == AskedFor.Pick && ask.Keys.Count > 1 && ask.Keys.All(key => string.Equals(key.Name, ask.Keys[0].Name, StringComparison.Ordinal));

    private string LastUsed(AskedKey key) => SettingWords.Used(key.LastUsed, _clock.GetLocalNow());
}
