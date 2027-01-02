using System.Windows.Input;
using Keypaste.Access;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One line of a setting's menu: a choice, one that can't be chosen now, why it can't, a heading, a sentence, or the rule between two groups.</summary>
/// <param name="Label">What it says.</param>
/// <param name="IsChosen">Whether it is in effect.</param>
/// <param name="Command">What choosing it runs, or null for a line nothing chooses.</param>
internal sealed record AgentSettingChoice(string Label, bool IsChosen, ICommand? Command) : IMenuChoice
{
    /// <summary>The rule between two groups, which a menu draws for a line that says "-".</summary>
    internal static AgentSettingChoice Rule { get; } = new("-", false, null);

    /// <summary>A line over the choices.</summary>
    internal static AgentSettingChoice Heading(string label) => new(label, false, null);

    /// <summary>A line of its own for more words than a heading holds, whole on as many lines as it needs.</summary>
    internal static AgentSettingChoice Why(string words) => new(words, false, null) { Line = "why" };

    /// <summary>The line of <see cref="Says"/>.</summary>
    internal const string SaysLine = "says";

    /// <summary>The line of an action the menu offers beside its answers.</summary>
    internal const string LinkLine = "link";

    /// <summary>A sentence of the menu, such as what its answers cover, whole on as many lines as it needs.</summary>
    /// <param name="words">The sentence.</param>
    /// <param name="strong">The part of it that stands out, or nothing.</param>
    internal static AgentSettingChoice Says(IReadOnlyList<Word> words, string strong = "") => new(Word.Join(words), false, null) { Line = SaysLine, Words = words, Strong = strong };

    /// <summary>The end of a menu whose Without asking leaves places that ask, because the person chose so there: which they are, and the one action that stops it.</summary>
    /// <param name="places">The places, each by its name.</param>
    /// <param name="stop">Stops asking there too.</param>
    internal static IReadOnlyList<AgentSettingChoice> StillAsks(IReadOnlyList<IReadOnlyList<Word>> places, ICommand stop)
    {
        var named = UseText.FirstPlaces(places);
        return
        [
            Rule,
            Says([new Word(Strings.StillAsksBecauseYouChoseAsksThere + "\n"), .. named], Strings.StillAsksBecauseYouChoseAsksThere),
            new(Strings.StopAskingThereToo, false, stop) { Line = LinkLine, Help = Word.Join(named) },
        ];
    }

    /// <summary>The last line of a menu, under the words of its choices.</summary>
    internal static AgentSettingChoice Ends(string words) => new(words, false, null) { Line = "ends" };

    /// <summary>The words of a sentence, with the names in them apart.</summary>
    internal IReadOnlyList<Word> Words { get; init; } = [];

    /// <summary>The part of a sentence that stands out.</summary>
    internal string Strong { get; init; } = string.Empty;

    /// <summary>What stands under a choice, such as how long it lasts.</summary>
    internal string Under { get; init; } = string.Empty;

    /// <summary>Whether something stands under it.</summary>
    internal bool HasUnder => Under.Length > 0;

    /// <summary>What a screen reader adds to a choice, where a sentence of the menu tells what choosing it does.</summary>
    internal string? Help { get; init; }

    /// <summary>What the menu draws the line as where it is not a choice of one line or a heading, which its theme reads.</summary>
    internal string Line { get => HasUnder ? "two" : field; init; } = string.Empty;

    /// <summary>Why it can't be chosen now, for a choice that is off, or null.</summary>
    internal string? Off { get; init; }

    /// <summary>Whether it is drawn as a choice.</summary>
    internal bool IsRow => IsChoice || Off is not null;

    /// <summary>The sign before its words.</summary>
    internal AnswerSigns Signs { get; init; } = AnswerSigns.None;

    /// <summary>Whether it has a sign.</summary>
    internal bool HasSigns => Signs.IsShown;

    /// <summary>What stands at its end, such as how many items it shows.</summary>
    internal string Count { get; init; } = string.Empty;

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => Off is not null ? $"{Label}. {Off}" : Count.Length > 0 ? $"{Label}, {Count}" : HasUnder ? $"{Label}, {Under}" : Label;

    string IMenuChoice.Spoken => Spoken;

    /// <summary>Whether it can be chosen.</summary>
    internal bool IsChoice => Command is not null;
}
