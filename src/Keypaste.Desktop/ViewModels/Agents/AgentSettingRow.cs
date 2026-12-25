using Keypaste.Core.Agents;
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
    }

    /// <summary>What it says.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Value), nameof(Signs), nameof(HasSigns), nameof(Until), nameof(HasUntil), nameof(Except), nameof(HasExcept), nameof(CanPress), nameof(Choices), nameof(HasMenu), nameof(Spoken), nameof(IsOpen), nameof(IsPart))]
    internal partial AgentSettingWords Words { get; set; }

    /// <summary>What it is about.</summary>
    internal IReadOnlyList<Word> Name => Words.Name;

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
    internal bool HasMenu => Choices.Count > 0;

    /// <summary>Whether it is a part of the row above it.</summary>
    internal bool IsPart => Words.IsPart;

    /// <summary>Whether its parts show under it.</summary>
    internal bool IsOpen => Words.ShowsParts == true;

    /// <summary>Does what a press does where it opens no menu.</summary>
    internal RelayCommand PressCommand { get; }

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken
    {
        get
        {
            var words = $"{Word.Join(Name)}: {Value}{(HasExcept ? $", {Except}" : string.Empty)}{(HasUntil ? $", {Until}" : string.Empty)}";
            return Words.ShowsParts is { } show ? UseText.WithParts(words, show) : words;
        }
    }

    /// <summary>Makes a list's rows say these, keeping each that stays as the row it is.</summary>
    /// <param name="rows">The rows shown.</param>
    /// <param name="next">What they are to say.</param>
    internal static void Show(IList<AgentSettingRow> rows, IReadOnlyList<AgentSettingWords> next)
    {
        for (var index = rows.Count - 1; index >= 0; index--)
        {
            if (!next.Any(words => words.Key == rows[index].Words.Key))
            {
                rows.RemoveAt(index);
            }
        }

        for (var index = 0; index < next.Count; index++)
        {
            if (index < rows.Count && rows[index].Words.Key == next[index].Key)
            {
                rows[index].Words = next[index];
            }
            else
            {
                rows.Insert(index, new AgentSettingRow(next[index]));
            }
        }
    }
}
