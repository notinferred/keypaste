using Keypaste.Core.Agents;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One row of the card's second step: a value with a menu, or a switch. It stays the same row as its words change, so the keyboard stays on it.</summary>
internal sealed partial class AgentCardRow : ObservableObject
{
    private const int _room = 35;

    private readonly Action<bool>? _turn;

    /// <param name="row">What it says.</param>
    /// <param name="choices">What its menu offers; none for a switch.</param>
    /// <param name="turn">Turns the switch, or null for a row that isn't one.</param>
    internal AgentCardRow(YesRow row, IReadOnlyList<AgentCardChoice> choices, Action<bool>? turn)
    {
        (Row, Choices, _turn) = (row, choices, turn);
    }

    /// <summary>What it says.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Value), nameof(Shown), nameof(Except), nameof(HasExcept), nameof(Was), nameof(HasWas), nameof(IsOn), nameof(Spoken), nameof(Label))]
    internal partial YesRow Row { get; private set; }

    /// <summary>What its menu offers.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMenu), nameof(IsFact))]
    internal partial IReadOnlyList<AgentCardChoice> Choices { get; private set; }

    /// <summary>Its heading.</summary>
    internal string Label => Row.Label;

    /// <summary>Its value.</summary>
    internal IReadOnlyList<Word> Value => Row.Value;

    /// <summary>Its value as a row of the card has room for it, with the environment in sight.</summary>
    internal IReadOnlyList<Word> Shown => ShownName.Fitted(Value, _room);

    /// <summary>What it leaves out, after the value.</summary>
    internal string Except => Row.Except;

    /// <summary>Whether it leaves anything out.</summary>
    internal bool HasExcept => Except.Length > 0;

    /// <summary>The answer it changes, or empty.</summary>
    internal string Was => Row.Was;

    /// <summary>Whether it changes an answer.</summary>
    internal bool HasWas => Was.Length > 0;

    /// <summary>The sign of the answer it changes to; nothing for a row about something else.</summary>
    internal AnswerSigns Signs => Row.Answer is { } answer ? AnswerSigns.Of([answer]) : AnswerSigns.None;

    /// <summary>Whether it only says something.</summary>
    internal bool IsFact => !IsSwitch && !HasMenu;

    /// <summary>Whether it is a switch.</summary>
    internal bool IsSwitch => _turn is not null;

    /// <summary>Whether it opens a menu, which one choice alone would not be.</summary>
    internal bool HasMenu => Choices.Count > 1;

    /// <summary>Whether the switch is on.</summary>
    internal bool IsOn
    {
        get => Row.IsOn == true;
        set
        {
            if (value != IsOn)
            {
                _turn?.Invoke(value);
            }
        }
    }

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => IsSwitch ? Label : HasWas ? $"{Label}: {Word.Join(Value)}, was {Was}" : HasExcept ? $"{Label}: {Word.Join(Value)}, {Except}" : $"{Label}: {Word.Join(Value)}";

    /// <summary>Whether it is the same row as another, whatever each says.</summary>
    internal bool IsSame(AgentCardRow other) => Row.Part == other.Row.Part && Row.Action == other.Row.Action;

    /// <summary>Says what another says.</summary>
    internal void Take(AgentCardRow other) => (Choices, Row) = (other.Choices, other.Row);
}
