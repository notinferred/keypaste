using System.ComponentModel;
using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Generator;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// The card for an agent's request (DESIGN, approval card family): who asks, what for and the agent's own words; then Deny and an answer
/// for this one time, and the way to the settings that decide from now on. Every word on it is made from the request (<see cref="AskWords"/>).
/// </summary>
internal sealed partial class AgentCardViewModel : PromptViewModel, IDisposable
{
    private readonly TimeProvider _clock;
    private readonly ClipboardCountdown? _clipboard;
    private readonly AgentQuestion _question;
    private readonly GeneratorViewModel _choices = new();
    private GeneratorWindowViewModel? _generator;

    /// <summary>A card for a request.</summary>
    /// <param name="question">The request.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="clipboard">Where a key the person types is pasted from, or null for none.</param>
    internal AgentCardViewModel(AgentQuestion question, TimeProvider clock, IAppClipboard? clipboard = null)
        : base(new RequesterIdentity(AskWords.AgentName(question.Ask), null))
    {
        var ask = question.Ask;
        (_question, _clock) = (question, clock);
        Words = AskWords.Of(ask);
        DetailsOpen = Words.IsCut;
        Options = [.. Words.Rows.Select(row => new AgentCardOption(row, IsOneKey(ask) ? LastUsed(row.Key) : string.Empty))];
        Expiry = Options.Count > 0 ? null : KeyExpiry.Of(ask, clock.GetLocalNow());
        GenerateCommand = new RelayCommand(Generate, () => !IsAnswered);
        UseOtherCommand = new RelayCommand(UseOther, () => !IsAnswered);
        OpenSettingsCommand = new RelayCommand(() => Reach(Settings?.Open), () => !IsAnswered);
        ConnectCommand = new RelayCommand(() => Reach(Settings?.Connect), () => !IsAnswered);
        WhenItAsks = CanNever ? [new AgentSettingRow(WhenItAsksWords())] : [];

        if (TakesValue)
        {
            _clipboard = new ClipboardCountdown(clipboard ?? NoClipboard.Instance, clock);
            Value = new SecretField(_clipboard);
            Value.PropertyChanged += (_, _) =>
            {
                Refresh();
                HasBegun |= Value.HasValue;
            };
        }
    }

    /// <summary>The request.</summary>
    internal AgentAsk Ask => _question.Ask;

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
        ? [new AskFact(Strings.Agent, [new Word(WholeName)]), .. Words.Facts]
        : Words.Facts;

    private string WholeName => RequesterAgent.Contains('…', StringComparison.Ordinal) ? ShownName.Of(Ask.Agent, AgentNames.MaximumLength) : RequesterAgent;

    /// <summary>What it asks.</summary>
    internal string Question => Words.Question;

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

    /// <summary>Whether any line stands over the answers.</summary>
    internal bool Tells => HasNeverProblem || HasExposure || HasWarning || HasExpiry || WasAnswered || HasNobodyWaiting;

    /// <summary>Whether it says what a command does with its keys besides using them, or that nobody can tell.</summary>
    internal bool HasExposure => Words.Exposure.Count > 0;

    /// <summary>Whether the command gives a secret away, which that line is drawn as a warning for.</summary>
    internal bool GivesAway => Words.Lines.Any(line => line.Any(word => word.Reveals));

    /// <summary>The icon before it.</summary>
    internal string ExposureIcon => GivesAway ? "alert-triangle" : "info";

    /// <summary>Whether it says what a command's keys change besides being used.</summary>
    internal bool HasWarning => Words.Warning.Count > 0;

    /// <summary>Whether anything says who sees the value.</summary>
    internal bool HasHint => Words.Hint != AskHint.None;

    /// <summary>The agent's words, with whose they are and that nothing checked them.</summary>
    internal string Said => $"Says, not verified: “{Words.Reason}”";

    /// <summary>Whether the agent said why.</summary>
    internal bool HasSaid => Words.Reason.Length > 0;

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
        Refresh();
    }

    /// <summary>What it says of a key that has expired or soon does, or null. Among keys to pick from, only of the one picked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpiryWords), nameof(HasExpiry), nameof(HasExpired), nameof(ExpirySaid), nameof(Tells))]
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

    // One for a key that is hidden from the agent could never be saved.
    private bool TakesValue => Ask is { For: AskedFor.Add, HiddenKeyExists: false };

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
    internal bool OffersOther => Value is not null && Ask.AlsoIn is not null && _question.OtherValue is not null;

    /// <summary>The first answer, which gives nothing.</summary>
    internal string DenyLabel => Ask.For switch
    {
        AskedFor.Add when TakesValue => "Not now",
        AskedFor.Pick or AskedFor.PickToRead => "None",
        AskedFor.SwitchOn => Strings.KeepItOff,
        _ => "Deny",
    };

    /// <summary>Whether the first answer refuses, and so is drawn in the danger colour, rather than leaving a question for later.</summary>
    internal bool IsRefusal => !TakesValue && Ask.For != AskedFor.SwitchOn;

    /// <summary>Whether the second answer gives what was asked. Where only a setting could, it opens that setting.</summary>
    internal bool OffersAllow => !Ask.HiddenKeyExists && Ask.For != AskedFor.SwitchOn;

    /// <summary>The answer for this one time.</summary>
    internal string OnceLabel => Ask.For switch
    {
        AskedFor.Add or AskedFor.Save => Ask.IsOverAKey ? Strings.Replace : Strings.Save,
        _ => Strings.Allow,
    };

    /// <summary>Whether that answer stands out, which it does only for a tool that is recognized.</summary>
    internal bool IsPrimary => IsRecognized;

    /// <summary>Whether opening the settings stands out as what the card is for, and not as the way around a key the agent can't see.</summary>
    internal bool OpensToSwitchOn => Ask.For == AskedFor.SwitchOn;

    /// <summary>Whether the program is a tool the person connected, or one they let use its name.</summary>
    internal bool IsRecognized => _question.IsRecognized;

    /// <summary>What the card reaches beside its answers, or null where it stands without the app.</summary>
    internal CardSettings? Settings { get; init; }

    /// <summary>Opens the settings that decide the request, which goes on waiting.</summary>
    internal RelayCommand OpenSettingsCommand { get; }

    /// <summary>Opens the sheet that connects the tool, while the request goes on waiting.</summary>
    internal RelayCommand ConnectCommand { get; }

    /// <summary>Whether the foot leads to the settings: where the second answer already does, it says what the first one does instead.</summary>
    internal bool OffersConfigure => OffersAllow && IsRecognized;

    /// <summary>Whether the foot leads to connecting the tool.</summary>
    internal bool OffersConnect => OffersAllow && !IsRecognized;

    /// <summary>What stands in the foot where neither does, or nothing.</summary>
    internal string FootWords => Ask.For == AskedFor.SwitchOn ? Strings.KeepItOffAndItWontAskAgain : Ask.HiddenKeyExists ? UseText.IsntToldYouHaveIt(AskWords.AgentInSentence(Ask)) : string.Empty;

    /// <summary>Whether it does.</summary>
    internal bool HasFootWords => FootWords.Length > 0;

    /// <summary>Whether the foot says that the answer is for this time only, as the word Allow alone doesn't.</summary>
    internal bool IsForThisTimeOnly => OffersAllow && OnceLabel == Strings.Allow;

    /// <summary>The row that refuses the tool from now on, in Details, for one that isn't recognized; none otherwise.</summary>
    internal IReadOnlyList<AgentSettingRow> WhenItAsks { get; }

    /// <summary>Whether it shows.</summary>
    internal bool ShowsWhenItAsks => ShowsDetails && WhenItAsks.Count > 0;

    /// <summary>Why Never wasn't set, or nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNeverProblem), nameof(Tells))]
    internal partial string NeverProblem { get; private set; } = string.Empty;

    /// <summary>Whether it wasn't.</summary>
    internal bool HasNeverProblem => NeverProblem.Length > 0;

    private bool CanNever => !IsRecognized && (Ask.Who.Name is not null || IsForEveryUnnamed);

    private bool IsForEveryUnnamed => Ask.Who.Kind == AskerKind.Unnamed;

    /// <summary>Whether the person has begun to answer: typed, or pressed Generate. From then the card waits for them.</summary>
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

    /// <inheritdoc/>
    protected override string Asks =>
        string.Join(' ', ((string[])[$"{Agent}:", MakerSaid, Words.Question, Word.Join(FirstLine), Word.Join(SecondLine), Words.HintText, ReasonSaid, HasExposure ? $"{Word.Join(Words.Exposure)}." : string.Empty, UseText.Marked(FirstLine) is { Length: > 0 } marked ? $"{marked}." : string.Empty, HasWarning ? $"{Word.Join(Words.Warning)}." : string.Empty, HasExpiry ? $"{Word.Join(ExpiryWords)}." : string.Empty]).Where(part => part.Length > 0));

    // Who signed it is on the card alone; that nobody or somebody else did is a warning, which is told with the request.
    private string MakerSaid => Ask.Maker.Check == MakerCheck.Matches || HasNoName ? string.Empty : Maker;

    private string ReasonSaid => Words.Reason.Length == 0 ? string.Empty : $"Says, not verified: “{ShownName.Cut(Words.Reason, 200)}”";

    /// <inheritdoc/>
    internal override string Wants => string.Empty;

    /// <inheritdoc/>
    internal override bool HasDetails => Facts.Count > 0;

    /// <summary>What stands under Details when not all of it is in view, with how many values a yes gives.</summary>
    internal string MoreBelow => Ask.For == AskedFor.Read ? UseText.ValuesAskedFor(Ask.Keys.Count) : Strings.ScrollForTheRest;

    /// <summary>Whether Details shows.</summary>
    internal bool ShowsDetails => HasDetails && DetailsOpen;

    /// <inheritdoc/>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        switch (e.PropertyName)
        {
            case nameof(DetailsOpen):
                OnPropertyChanged(nameof(ShowsDetails));
                OnPropertyChanged(nameof(ShowsWhenItAsks));
                break;
            case nameof(CutsName):
                OnPropertyChanged(nameof(Facts));
                OnPropertyChanged(nameof(HasDetails));
                OnPropertyChanged(nameof(ShowsDetails));
                OnPropertyChanged(nameof(OffersDetails));
                OnPropertyChanged(nameof(HasFooter));
                break;
            case nameof(IsExpired):
                OnPropertyChanged(nameof(HasTimer));
                break;
            default:
                break;
        }
    }

    /// <inheritdoc/>
    protected override void OnAllowsChanged()
    {
        GenerateCommand.NotifyCanExecuteChanged();
        UseOtherCommand.NotifyCanExecuteChanged();
        OpenSettingsCommand.NotifyCanExecuteChanged();
        ConnectCommand.NotifyCanExecuteChanged();
    }

    /// <inheritdoc/>
    protected override bool CanAllow => OffersAllow && (!HasOptions || Picked is not null) && (Value is null || Value.HasValue);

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
            new GeneratorUse(new GeneratorPlace(ShownName.Of(key), UseText.InVault($"{Word.Join(FirstLine)}, for {Agent}’s request", generator.Generators.VaultName(generator.Session)), IsMachineName: true), GeneratorUse.Into(value))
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

    /// <inheritdoc/>
    protected override ApprovalAnswer Refusal => Ask.For == AskedFor.SwitchOn ? ApprovalAnswer.KeptOff : base.Refusal;

    // A card hidden behind another in the line leads nowhere.
    private void Reach(Action<AgentQuestion>? open)
    {
        if (IsShown?.Invoke() != false)
        {
            open?.Invoke(_question);
        }
    }

    private AgentSettingWords WhenItAsksWords() => new("when-it-asks", [new Word(Strings.WhenItAsks)], SettingWords.Answer(AccessRule.Ask))
    {
        Signs = AnswerSigns.Of([AccessRule.Ask]),
        Choices =
        [
            new AgentSettingChoice(SettingWords.Answer(AccessRule.Ask), true, new RelayCommand(() => { })) { Signs = AnswerSigns.Of([AccessRule.Ask]), Under = Strings.ItAsksYouEachTime },
            new AgentSettingChoice(SettingWords.Answer(AccessRule.Block), false, new AsyncRelayCommand(NeverAsync)) { Signs = AnswerSigns.Of([AccessRule.Block]), Under = IsForEveryUnnamed ? Strings.RefusesThisAndEveryToolThatGivesNoName : Strings.RefusesThisAndEverythingUsingThisName },
            AgentSettingChoice.Rule,
            AgentSettingChoice.Ends(Strings.YouCanChangeItInAgents),
        ],
    };

    // The change refuses this request too, as it does everything else that waits and is held by it.
    private async Task NeverAsync()
    {
        if (Settings is { } settings && !IsAnswered && IsShown?.Invoke() != false)
        {
            NeverProblem = await settings.Never(_question) ?? string.Empty;
        }
    }

    private void UseOther()
    {
        if (_question.OtherValue?.Invoke() is { } value)
        {
            Value?.Replace(value);
        }
    }

    // One key found with several values, which their names can't tell apart.
    private static bool IsOneKey(AgentAsk ask) => ask.For == AskedFor.Pick && ask.Keys.Count > 1 && ask.Keys.All(key => string.Equals(key.Name, ask.Keys[0].Name, StringComparison.Ordinal));

    private string LastUsed(AskedKey key) => SettingWords.Used(key.LastUsed, _clock.GetLocalNow());
}
