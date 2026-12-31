using System.ComponentModel;
using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Generator;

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
    private readonly GeneratorViewModel _choices = new();
    private GeneratorWindowViewModel? _generator;

    /// <summary>A card for a request.</summary>
    /// <param name="ask">The request.</param>
    /// <param name="access">What decides, which says what a yes would come to.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="clipboard">Where a key the person types is pasted from, or null for none.</param>
    /// <param name="otherValue">Reads the other environment's value (<see cref="AgentAsk.AlsoIn"/>) once the person asks for it.</param>
    /// <param name="canKeep">Whether a yes for later can be kept.</param>
    /// <param name="notKeptFor">Why it can't be for the run that asks, or null where that isn't why.</param>
    internal AgentCardViewModel(AgentAsk ask, IAccessReader access, TimeProvider clock, IAppClipboard? clipboard = null, Func<string?>? otherValue = null, bool canKeep = true, AllowHolds? notKeptFor = null)
        : base(new RequesterIdentity(AskWords.AgentName(ask), null))
    {
        (Ask, _access, _clock, _otherValue, CanKeep) = (ask, access, clock, otherValue, canKeep);
        Words = AskWords.Of(ask);
        WhyNoAlways = notKeptFor switch
        {
            AllowHolds.SeveralConnected => $"No Always allow while another run of {Agent} is open. Quit that one first.",
            AllowHolds.NotConnected => "No Always allow, because this computer doesn’t say which program asks.",
            _ => string.Empty,
        };
        DetailsOpen = Words.IsCut;
        Options = [.. Words.Rows.Select(row => new AgentCardOption(row, IsOneKey(ask) ? LastUsed(row.Key) : string.Empty))];
        Expiry = Options.Count > 0 ? null : KeyExpiry.Of(ask, clock.GetLocalNow());
        ChooseCommand = new RelayCommand(Choose, () => CanAllow && OffersChoosing && !IsAnswered && !IsChoosing);
        BackCommand = new RelayCommand(GoBack, () => IsChoosing && !IsAnswered);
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

    /// <summary>What the card says of it.</summary>
    internal AskWords Words { get; }

    /// <inheritdoc/>
    internal override string? Mark => Marks.OfTool(Ask.Tool);

    /// <summary>Who made it, or that nobody can say.</summary>
    internal string Maker => Ask.Maker.Words;

    /// <inheritdoc/>
    /// <remarks>Who made it, except a warning, which has a line of its own so it is never cut.</remarks>
    internal override string HeadMaker => IsNotItsMakers ? string.Empty : HasNoName ? "It gave no name" : Maker.TrimEnd('.');

    // Whoever signed it is said all the same.
    private bool HasNoName => Ask.Tool is null && string.IsNullOrWhiteSpace(Ask.Agent) && Ask.Maker.Check == MakerCheck.Unknown;

    /// <summary>Whether it uses a tool's name that its maker did not sign, which is drawn as a warning.</summary>
    internal bool IsNotItsMakers => Ask.Maker.Check == MakerCheck.Differs;

    /// <summary>What is behind Details: the request's facts, and the agent's whole name where the head shortens it and none of them has it.</summary>
    internal IReadOnlyList<AskFact> Facts => (CutsName || RequesterAgent.Contains('…', StringComparison.Ordinal)) && !Words.Facts.Any(fact => Word.Join(fact.Text) == WholeName)
        ? [new AskFact("Name", [new Word(WholeName)]), .. Words.Facts]
        : Words.Facts;

    private string WholeName => RequesterAgent.Contains('…', StringComparison.Ordinal) ? ShownName.Of(Ask.Agent, AgentNames.MaximumLength) : RequesterAgent;

    /// <summary>What it asks, or the second step's heading.</summary>
    internal string Question => IsChoosing ? "Always allow" : Words.Question;

    /// <summary>What it is for: a command or a place, and the keys.</summary>
    internal IReadOnlyList<Word> FirstLine => Words.Lines.Count > 0 ? Words.Lines[0] : [];

    /// <summary>The line under it.</summary>
    internal IReadOnlyList<Word> SecondLine => Words.Lines.Count > 1 ? Words.Lines[1] : [];

    /// <summary>Whether the first line has words.</summary>
    internal bool HasFirstLine => FirstLine.Count > 0;

    /// <summary>Whether the second line has words.</summary>
    internal bool HasSecondLine => SecondLine.Count > 0;

    /// <summary>Whether anything stands between the question and the agent's words.</summary>
    internal bool HasLines => HasFirstLine || HasHint;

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
    internal bool HasSaid => Words.Reason.Length > 0 && IsAsking;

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

    /// <summary>What the person types for a key that isn't saved, or null. The agent isn't sent it.</summary>
    internal SecretField? Value { get; }

    /// <summary>Whether the person types a value.</summary>
    internal bool HasValue => Value is not null;

    /// <summary>What the empty field says where the value takes the place of one that is there.</summary>
    internal string? ValuePlaceholder => Ask.IsOverAKey ? Strings.NewValue : null;

    /// <summary>Opens the generator for this card, or null where a card stands without the app.</summary>
    internal CardGenerator? Generator { get; init; }

    /// <summary>Opens the generator, whose Apply fills the value, hidden, for Save to keep.</summary>
    internal RelayCommand GenerateCommand { get; }

    /// <summary>Fills the value with the other environment's.</summary>
    internal RelayCommand UseOtherCommand { get; }

    /// <summary>What that button says.</summary>
    internal string UseOtherLabel => Ask.AlsoIn is { } other ? $"Use {ShownName.Of(other)}’s value" : string.Empty;

    /// <summary>Whether another environment has a value to use.</summary>
    internal bool OffersOther => Value is not null && Ask.AlsoIn is not null && _otherValue is not null;

    /// <summary>Why Always allow isn't among the answers, or empty where the request itself says it or nothing does.</summary>
    internal string WhyNoAlways { get; }

    /// <summary>Whether that shows.</summary>
    internal bool HasWhyNoAlways => WhyNoAlways.Length > 0 && IsAsking;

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
    internal override string RequesterExplained => Ask.Maker.Check == MakerCheck.Matches
        ? $"{Maker}, as this computer says of the program that asks."
        : Ask.Tool is null
        ? "The name the agent gave itself; keypaste can't check it."
        : "The AI tool this connection was set up for. Another program on this computer could use the same name.";

    /// <summary>What a screen reader is told as the card or its second step opens.</summary>
    internal string Announced => IsChoosing && _stepSaid.Length > 0 ? _stepSaid : Opening;

    /// <inheritdoc/>
    protected override string Asks =>
        string.Join(' ', ((string[])[$"{Agent}:", MakerSaid, Words.Question, Word.Join(FirstLine), Word.Join(SecondLine), Words.HintText, ReasonSaid, HasWarning ? $"{Word.Join(Words.Warning)}." : string.Empty, HasExpiry ? $"{Word.Join(ExpiryWords)}." : string.Empty, WhyNoAlways]).Where(part => part.Length > 0));

    // Who signed it is on the card alone; that nobody or somebody else did is a warning, which is told with the request.
    private string MakerSaid => Ask.Maker.Check == MakerCheck.Matches || HasNoName ? string.Empty : Maker;

    private string ReasonSaid => Words.Reason.Length == 0 ? string.Empty : $"Says, not verified: “{ShownName.Cut(Words.Reason, 200)}”";

    /// <inheritdoc/>
    internal override string Wants => string.Empty;

    /// <inheritdoc/>
    internal override bool HasDetails => IsAsking && Facts.Count > 0;

    /// <summary>Whether the line about an expiry stands under Details or under the warning, and so needs room above it.</summary>
    internal bool HasNoteAbove => ShowsDetails || HasWarning;

    /// <summary>Whether a yes gives the agent more than one value to read, so Details has room for each.</summary>
    internal bool ReadsSeveral => Ask is { For: AskedFor.Read, Keys.Count: > 1 };

    /// <summary>What stands under Details when not all of it is in view, with how many values a yes gives.</summary>
    internal string MoreBelow => Ask.For == AskedFor.Read ? UseText.ValuesAskedFor(Ask.Keys.Count) : Strings.ScrollForTheRest;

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
            case nameof(CutsName):
                OnPropertyChanged(nameof(Facts));
                OnPropertyChanged(nameof(HasDetails));
                OnPropertyChanged(nameof(ShowsDetails));
                OnPropertyChanged(nameof(HasNoteAbove));
                OnPropertyChanged(nameof(OffersDetails));
                OnPropertyChanged(nameof(HasFooter));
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
        _generator?.LosePlace($"{Agent}’s request", "ended");
        Value?.Dispose();
        _clipboard?.Dispose();
    }

    private void Generate()
    {
        HasBegun = true;

        if (Generator is not { } generator || Value is not { } value || generator.Generators.IsOpenFor(value) || generator.Clipboard() is not { } clipboard)
        {
            return;
        }

        var key = Ask.Keys[0].Name;
        _generator = new GeneratorWindowViewModel(
            generator.Generators,
            clipboard,
            made => GeneratorHistoryViewModel.KeepAsync(generator.Session, made, null, key),
            new GeneratorUse(new GeneratorPlace("box", ShownName.Of(key), UseText.InVault($"{Word.Join(FirstLine)}, for {Agent}’s request", generator.Generators.VaultName(generator.Session)), IsMachineName: true), GeneratorUse.Into(value))
            {
                Target = value,
                Choices = _choices,
                FromCard = true,
            })
        {
            Closed = generator.GiveBack,
        };
        generator.Generators.Open(_generator);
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
