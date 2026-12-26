using System.Collections.ObjectModel;
using System.Windows.Input;
using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// The card's second step, which Always allow opens in the same card: what the yes covers, for whom and until when, each filled in and
/// each a menu or a switch. Nothing is given before its own Always allow is pressed, and the card arms again for it.
/// </summary>
internal sealed partial class AgentCardViewModel
{
    private AgentAsk? _asked;
    private AgentYes? _yes;
    private IReadOnlyList<YesSize> _sizes = [];
    private string _stepSaid = string.Empty;

    /// <summary>What Always allow would keep, or null where it isn't offered. Once the card is answered so, these are the sentences to keep.</summary>
    internal YesTerms? Terms { get; private set; }

    /// <summary>Whether a yes for later can be kept, which a vault opened to read only can't.</summary>
    internal bool CanKeep { get; }

    /// <summary>Whether the card offers Always allow.</summary>
    internal bool OffersChoosing => Terms is not null || (CanKeep && HasOptions && Picked is null && Ask.Who.Kind == AskerKind.Agent && _access.Current.MayBe.Count == 0);

    /// <summary>Whether the card is on its second step.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking), nameof(Question), nameof(HasSaid), nameof(HasDetails), nameof(ShowsDetails), nameof(HasNoteAbove), nameof(OffersDetails), nameof(HasFooter), nameof(Announced))]
    internal partial bool IsChoosing { get; private set; }

    /// <summary>Whether the card is on its first step.</summary>
    internal bool IsAsking => !IsChoosing;

    /// <summary>The second step's rows.</summary>
    internal ObservableCollection<AgentCardRow> Rows { get; } = [];

    /// <summary>Opens the second step.</summary>
    internal RelayCommand ChooseCommand { get; }

    /// <summary>Goes back to the first step, with nothing given.</summary>
    internal RelayCommand BackCommand { get; }

    /// <summary>Gives what the rows say.</summary>
    internal RelayCommand KeepCommand { get; }

    /// <summary>Told before the card goes to its other step, while the control that takes it there still has the keyboard.</summary>
    internal Action? Turning { get; set; }

    /// <summary>Starts the card's protections over, set by its window: the step opened, or what a yes covers changed.</summary>
    internal Action? AskedAnew { get; set; }

    /// <inheritdoc/>
    internal override bool OffersAlways => IsChoosing && Terms is not null;

    /// <inheritdoc/>
    internal override bool IsAllow(ICommand? command) => base.IsAllow(command) || (command is not null && (command == ChooseCommand || command == KeepCommand));

    /// <inheritdoc/>
    protected override void OnAllowsChanged()
    {
        ChooseCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        KeepCommand.NotifyCanExecuteChanged();
        GenerateCommand.NotifyCanExecuteChanged();
        UseOtherCommand.NotifyCanExecuteChanged();
    }

    /// <inheritdoc/>
    internal override void Escape()
    {
        if (IsChoosing && !IsSuggestion)
        {
            BackCommand.Execute(null);
        }
        else
        {
            base.Escape();
        }
    }

    /// <summary>What leaves the second step as it is: back to the request, or Deny for a suggested setting.</summary>
    internal string BackLabel => IsSuggestion ? "Deny" : "Back";

    /// <summary>The same as a command.</summary>
    internal RelayCommand LeaveCommand => IsSuggestion ? DenyCommand : BackCommand;

    /// <summary>What gives what the rows say.</summary>
    internal string KeepLabel => IsSuggestion ? "Change" : "Always allow";

    private string RowsSaid => string.Join(". ", Rows.Select(SaidOf));

    private static string SaidOf(AgentCardRow row) => row.IsSwitch ? $"{row.Label}: {(row.IsOn ? "on" : "off")}" : row.Spoken;

    // A yes starts filled in for the request, or for the key the person picked.
    private void Start(AgentAsk? ask)
    {
        var now = _clock.GetLocalNow();
        _asked = ask;
        _yes = ask is null || !CanKeep ? null : Suggestion?.Yes ?? AgentYes.First(ask, _access, now);
        _sizes = ask is null || _yes is null ? [] : Suggestion?.Sizes ?? AgentYes.Sizes(ask, _access, now);
        Terms = _yes is null ? null : YesTerms.Of(_yes, _access, now);
        ShowRows();
        OnPropertyChanged(nameof(OffersChoosing));
    }

    private void Choose()
    {
        if (InFrontToAllow())
        {
            _stepSaid = $"Always allow. {RowsSaid}.";
            Turning?.Invoke();
            HasBegun = true;
            IsChoosing = true;
            Refresh();
            AskedAnew?.Invoke();
        }
    }

    private void GoBack()
    {
        Turning?.Invoke();
        IsChoosing = false;
        Refresh();
        AskedAnew?.Invoke();
    }

    // A second click of a double click lands here too, so this answer waits for the card to arm, or to stand still a second, even when it is clicked.
    private void Keep()
    {
        if (IsArmed || LeavesKeyboard?.Invoke() == true)
        {
            AlwaysAllowCommand.Execute(null);
        }
    }

    private void Change(AgentYes yes)
    {
        if (IsAnswered)
        {
            return;
        }

        _yes = yes;
        Terms = YesTerms.Of(yes, _access, _clock.GetLocalNow());
        List<string> before = [.. Rows.Select(SaidOf)];
        ShowRows();
        _stepSaid = string.Join(". ", Rows.Select(SaidOf).Where(said => !before.Contains(said)));
        OnPropertyChanged(nameof(Question));
        OnPropertyChanged(nameof(Announced));
        AskedAnew?.Invoke();
    }

    // Rows that stay are kept as they are, since a row made again would drop the keyboard's place.
    private void ShowRows()
    {
        var next = MakeRows();

        foreach (var gone in Rows.Where(row => !next.Any(row.IsSame)).ToList())
        {
            Rows.Remove(gone);
        }

        for (var index = 0; index < next.Count; index++)
        {
            if (index < Rows.Count && Rows[index].IsSame(next[index]))
            {
                Rows[index].Take(next[index]);
            }
            else
            {
                Rows.Insert(index, next[index]);
            }
        }
    }

    private IReadOnlyList<AgentCardRow> MakeRows()
    {
        if (Terms is not { } terms || _yes is not { } yes || _asked is not { } ask)
        {
            return [];
        }

        var now = _clock.GetLocalNow();
        return
        [
            .. YesWords.Rows(terms, now).Select(row => row.Part switch
            {
                YesPart.Covers => new AgentCardRow(row, [.. _sizes.Select(size => yes with { Size = size }).Where(sized => !yes.ForAllAgents || sized.Answers(_access, now)).Select(sized => Sized(sized, sized.Size == yes.Size))], null),
                YesPart.Answer => new AgentCardRow(row, [], null),
                YesPart.PrivateKeys => new AgentCardRow(row, [], isOn => Change(yes with { WithPrivateKeys = isOn })),
                YesPart.For => new AgentCardRow(
                    row,
                    ask.Who.Kind == AskerKind.AllAgents || !(yes with { ForAllAgents = true }).Answers(_access, now) ? [] :
                    [
                        Choice([new Word(AskWords.AgentName(ask))], !yes.ForAllAgents, yes with { ForAllAgents = false }),
                        Choice([new Word("All agents")], yes.ForAllAgents, yes with { ForAllAgents = true }),
                    ],
                    null),
                _ => new AgentCardRow(row, [.. Ends(now).Select(end => Choice([new Word(SettingWords.Until(end, now))], end == yes.Until, yes with { Until = end }))], null),
            }),
        ];

        AgentCardChoice Sized(AgentYes changed, bool isChosen) => Choice(YesWords.Choice(YesTerms.Of(changed, _access, now)), isChosen, changed);

        AgentCardChoice Choice(IReadOnlyList<Word> words, bool isChosen, AgentYes changed) => new(words, isChosen, new RelayCommand(() => Change(changed)));
    }

    /// <summary>When a yes can end: at the lock, at the next 18:00 that is an hour away, or never by itself.</summary>
    internal static IReadOnlyList<AccessEnd?> Ends(DateTimeOffset now)
    {
        DateTimeOffset six = new(now.Date.AddHours(18), now.Offset);
        return [AccessEnd.AtLock, AccessEnd.At(now.AddHours(1) <= six ? six : six.AddDays(1)), null];
    }
}
