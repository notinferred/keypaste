using System.Windows.Input;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// One entry of a When it asks menu or of a saved rule's menu, the one that holds checked; kept for the menu's life, since a menu shows the
/// entries it first opened with.
/// </summary>
internal sealed partial class RuleChoice : ObservableObject, IMenuChoice
{
    /// <param name="kind">The type it sets, or null for every type at once.</param>
    /// <param name="rule">The agent's own rule, or null for the default Every agent sets.</param>
    /// <param name="scope">The saved rule it changes, whose null <paramref name="rule"/> forgets it; null for an entry of a When it asks menu.</param>
    /// <param name="command">What choosing it in a menu of its own runs, given this entry, or null where another menu carries it.</param>
    internal RuleChoice(RuledType? kind, AccessRule? rule, TypeRule? scope = null, ICommand? command = null)
    {
        Kind = kind;
        Rule = rule;
        Scope = scope;
        Command = command;
    }

    internal RuledType? Kind { get; }

    internal AccessRule? Rule { get; }

    /// <summary>The saved rule it changes, or null.</summary>
    internal TypeRule? Scope { get; }

    public ICommand? Command { get; }

    public object Parameter => this;

    public string Label => Words;

    public string Spoken => Words;

    /// <summary>What the menu says.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(Spoken))]
    internal partial string Words { get; set; } = string.Empty;

    /// <summary>Whether it holds now.</summary>
    [ObservableProperty]
    internal partial bool IsChosen { get; set; }
}
