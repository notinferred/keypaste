using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// Type and rules, the popover from a field's or a variable's ⋯ menu (DESIGN, Menu and popover; final F2-8): its type as a dropdown, whether
/// it starts hidden, its type's default for agents in plain words, the rule that applies, and a link to the agents' rules.
/// </summary>
/// <remarks>
/// Whether a value starts hidden follows its type, so the switch shows it and the type changes it; a Note starts readable and the switch hides it. A type chosen here
/// is saved and recorded on this computer as the person's own; a rule that gives agents more is set only in Agents, with its confirmation.
/// </remarks>
internal sealed class TypeAndRulesViewModel
{
    private readonly Action<FieldType> _retype;
    private readonly Action _close;

    /// <param name="field">The field's name as the pane draws it.</param>
    /// <param name="type">Its type.</param>
    /// <param name="guessed">Whether its type is keypaste's guess.</param>
    /// <param name="rules">The agents' rules, or null when they can't be read, so only the type's default is said.</param>
    /// <param name="projects">The projects the item is in, whose rules count.</param>
    /// <param name="retypes">Whether the type can be changed here.</param>
    /// <param name="retype">Saves another type.</param>
    /// <param name="close">Closes the popover.</param>
    /// <param name="limits">Opens the agents' rules.</param>
    internal TypeAndRulesViewModel(string field, FieldType type, bool guessed, AgentRules? rules, IReadOnlyList<string> projects, bool retypes, Action<FieldType> retype, Action close, Action limits)
    {
        ArgumentNullException.ThrowIfNull(projects);

        Field = field;
        Type = type;
        IsGuessed = guessed;
        CanRetype = retypes;
        _retype = retype;
        _close = close;
        Menu = new FieldTypeMenu(type, guessed, Choose, retypes ? null : _ => false);
        var target = new RuledType(type);

        // The agent the rules give the most, so a rule for one agent is never hidden behind the rule for every agent.
        var (decided, agent) = rules?.LoosestFor(target, projects) ?? (new DecidedRule(target.Default, RuleLevel.Default, target, target.Release), null);
        AgentsRule = Word(decided.Rule);
        AgentsWhy = decided.By is { } by
            ? UseText.YourRuleFor(EntryNameSanitizer.Sanitize(by.Scope).Text)
            : UseText.TypeDefault(FieldTypeWords.Name(type));
        AgentLine = agent is null || decided.Rule == AccessRule.Block ? null
            : decided.Rule == AccessRule.Allow
                ? UseText.GetsWithoutAsking(EntryNameSanitizer.Sanitize(agent, AgentNames.MaximumLength).Text, FieldTypes.Gives(decided.Release))
                : UseText.IsAsked(EntryNameSanitizer.Sanitize(agent, AgentNames.MaximumLength).Text, FieldTypes.Gives(decided.Release));
        Gives = type == FieldType.Reference ? Strings.AReferenceFollowsTheRuleOfItsSource
            : decided.Release != ReleaseForm.Value && decided.Rule != AccessRule.Block ? UseText.AReleaseGives(FieldTypes.Gives(decided.Release))
            : null;
        CloseCommand = new RelayCommand(close);
        LimitsCommand = new RelayCommand(() =>
        {
            close();
            limits();
        });
    }

    /// <summary>What it was opened from, which it is placed under.</summary>
    internal object? Anchor { get; init; }

    /// <summary>The field's name, the popover's heading.</summary>
    internal string Field { get; }

    internal FieldType Type { get; }

    internal string TypeName => FieldTypeWords.Name(Type);

    /// <summary>Whether its type is keypaste's guess, which the dropdown marks "guessed" until the person chooses.</summary>
    internal bool IsGuessed { get; }

    internal bool CanRetype { get; }

    /// <summary>The grouped type menu the dropdown opens.</summary>
    internal FieldTypeMenu Menu { get; }

    /// <summary>Whether the value starts hidden, as its type says, and for a Note as the person chose.</summary>
    internal required bool StartsHidden { get; init; }

    /// <summary>Hides a Note, or shows it again; null for every other type.</summary>
    internal RelayCommand? HideCommand { get; init; }

    internal bool CanHide => HideCommand is not null;

    /// <summary>Whether a later version of keypaste keeps which notes are hidden in a form this one can't change.</summary>
    internal bool HideKeptByNewer { get; init; }

    /// <summary>Why the switch can't be pressed, or null where it can, and where only Edit or a vault that can't be written stops it.</summary>
    internal string? HiddenTip => HideKeptByNewer ? Strings.UpdateKeypasteToChangeWhatIsHidden
        : Type == FieldType.Note ? null
        : Strings.ItsTypeDecidesWhetherItStartsHidden;

    /// <summary>What answers an agent's request for the field: Asked, Allowed or Blocked.</summary>
    internal string AgentsRule { get; }

    /// <summary>What decides it, such as "the Secret default" or "your rule for secrets for every agent".</summary>
    internal string AgentsWhy { get; }

    /// <summary>The agent a rule gives the most, and what it gets, such as "claude-code gets the value without asking"; null when the rule for every agent says it.</summary>
    internal string? AgentLine { get; }

    internal bool HasAgentLine => AgentLine is not null;

    /// <summary>What a release carries, when the type gives less than the value or is ruled by another field; null otherwise.</summary>
    internal string? Gives { get; }

    internal bool HasGives => Gives is not null;

    internal RelayCommand CloseCommand { get; }

    /// <summary>Opens the agents' rules, where a rule for the type is changed.</summary>
    internal RelayCommand LimitsCommand { get; }

    private void Choose(FieldType type)
    {
        if (!CanRetype)
        {
            return;
        }

        _close();
        _retype(type);
    }

    private static string Word(AccessRule rule) => rule switch
    {
        AccessRule.Allow => Strings.AllowedLogged,
        AccessRule.Block => Strings.Blocked,
        _ => Strings.AskedEachTime,
    };
}
