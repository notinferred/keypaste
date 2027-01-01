using System.Collections.ObjectModel;
using Keypaste.Access;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One row of an agent's settings, which stays the same row as what it says changes, so the keyboard stays on it.</summary>
internal sealed partial class AgentSettingRow : ObservableObject
{
    /// <param name="words">What it says.</param>
    internal AgentSettingRow(AgentSettingWords words)
    {
        Words = words;
        PressCommand = new RelayCommand(() => Words.Press?.Invoke());
        TurnCommand = new RelayCommand(() => Words.Turn?.Invoke());
    }

    /// <summary>What it says.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Beside), nameof(Value), nameof(Signs), nameof(HasSigns), nameof(Until), nameof(HasUntil), nameof(Except), nameof(HasExcept), nameof(CanPress), nameof(Choices), nameof(HasMenu), nameof(Spoken), nameof(IsOpen), nameof(IsPart), nameof(Icon), nameof(Level), nameof(Turns), nameof(NamesItself), nameof(FullName), nameof(MenuName), nameof(ShowsParts), nameof(IsMarked), nameof(Help))]
    internal partial AgentSettingWords Words { get; set; }

    /// <summary>What it is about.</summary>
    internal IReadOnlyList<Word> Name => Words.Name;

    /// <summary>What its answer does, beside its name.</summary>
    internal string Beside => Words.Beside;

    /// <summary>The icon before its name, or null for none.</summary>
    internal string? Icon => Words.Icon;

    /// <summary>How many levels it stands inside other rows.</summary>
    internal int Level => Words.Level;

    /// <summary>Its answer.</summary>
    internal string Value => Words.Value;

    /// <summary>The signs before the answer.</summary>
    internal AnswerSigns Signs => Words.Signs;

    /// <summary>Whether it has a sign.</summary>
    internal bool HasSigns => Signs.IsShown;

    /// <summary>Until when.</summary>
    internal string Until => Words.Until;

    /// <summary>Whether it says until when.</summary>
    internal bool HasUntil => Until.Length > 0;

    /// <summary>What gets another answer.</summary>
    internal string Except => Words.Except;

    /// <summary>Whether something does.</summary>
    internal bool HasExcept => Except.Length > 0;

    /// <summary>Whether a press does anything.</summary>
    internal bool CanPress => HasMenu || Words.Press is not null;

    /// <summary>What its menu offers.</summary>
    internal IReadOnlyList<AgentSettingChoice> Choices => Words.Choices;

    /// <summary>Whether it opens a menu.</summary>
    internal bool HasMenu => Words.HasMenu;

    /// <summary>Whether it is a part of the row above it.</summary>
    internal bool IsPart => Words.IsPart;

    /// <summary>Whether it is marked as what decides a request.</summary>
    internal bool IsMarked => Words.IsMarked;

    /// <summary>What a screen reader adds to a marked row, whose mark is only drawn.</summary>
    internal string? Help => IsMarked ? Strings.DecidesTheRequest : null;

    /// <summary>Whether its parts or the rows inside it show under it.</summary>
    internal bool IsOpen => Words.ShowsParts == true;

    /// <summary>Whether the button of its answer turns its chevron as its parts show.</summary>
    internal bool ShowsParts => IsOpen && !Turns;

    /// <summary>Whether it opens to the rows inside it, on a button that holds its name.</summary>
    internal bool Turns => Words.Turn is not null;

    /// <summary>Whether its name stands on the button of its answer.</summary>
    internal bool NamesItself => !Turns;

    /// <summary>Its name after the place it is in.</summary>
    internal string FullName => Words.Inside.Count == 0 ? Word.Join(Name) : $"{Word.Join(Words.Inside)} {Word.Join(Name)}";

    /// <summary>What a screen reader says as its menu opens: what the answers cover, where the menu says so, or its name.</summary>
    internal string MenuName => Choices is [{ Line: AgentSettingChoice.SaysLine } covers, ..] ? covers.Label : FullName;

    /// <summary>Opens or closes the rows inside it.</summary>
    internal RelayCommand TurnCommand { get; }

    /// <summary>Does what a press does where it opens no menu.</summary>
    internal RelayCommand PressCommand { get; }

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken
    {
        get
        {
            var words = $"{FullName}: {Value}{(Beside.Length > 0 ? $", {Beside}" : string.Empty)}{(HasExcept ? $", {Except}" : string.Empty)}{(HasUntil ? $", {Until}" : string.Empty)}";
            return Words.ShowsParts is { } show && !Turns ? UseText.WithParts(words, show) : words;
        }
    }

    /// <summary>Makes a list's rows say these, keeping each that stays as the row it is.</summary>
    /// <param name="rows">The rows shown.</param>
    /// <param name="next">What they are to say.</param>
    internal static void Show(ObservableCollection<AgentSettingRow> rows, IReadOnlyList<AgentSettingWords> next)
    {
        var stays = next.Select(words => words.Key).ToHashSet(StringComparer.Ordinal);

        for (var index = rows.Count - 1; index >= 0; index--)
        {
            if (!stays.Contains(rows[index].Words.Key))
            {
                rows.RemoveAt(index);
            }
        }

        foreach (var (index, words) in next.Index())
        {
            var from = index;
            while (from < rows.Count && rows[from].Words.Key != words.Key)
            {
                from++;
            }

            if (from == rows.Count)
            {
                rows.Insert(index, new AgentSettingRow(words));
                continue;
            }

            if (from != index)
            {
                rows.Move(from, index);
            }

            rows[index].Words = words;
        }

        while (rows.Count > next.Count)
        {
            rows.RemoveAt(rows.Count - 1);
        }
    }
}
