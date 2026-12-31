using System.Windows.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One line of a setting's menu: a choice, one that can't be chosen now, why it can't, a heading, or the rule between two groups.</summary>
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

    /// <summary>What the menu draws the line as where it is neither a choice nor a heading, which its theme reads.</summary>
    internal string Line { get; init; } = string.Empty;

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
    internal string Spoken => Off is not null ? $"{Label}. {Off}" : Count.Length > 0 ? $"{Label}, {Count}" : Label;

    string IMenuChoice.Spoken => Spoken;

    /// <summary>Whether it can be chosen.</summary>
    internal bool IsChoice => Command is not null;
}
