using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One condition being edited: its rule and its value, a pop-up of kinds for "Kind is".</summary>
internal sealed partial class SmartConditionRow : ObservableObject
{
    private readonly Action<SmartConditionRow> _remove;

    internal SmartConditionRow(SmartCondition condition, Action changed, Action<SmartConditionRow> remove)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(remove);

        _rule = SmartRuleChoice.All.Single(choice => choice.Rule == condition.Rule);
        _value = condition.Value;
        Changed = changed;
        _remove = remove;
    }

    private Action Changed { get; }

    public static IReadOnlyList<SmartRuleChoice> Rules => SmartRuleChoice.All;

    public static IReadOnlyList<SmartKindChoice> Kinds => SmartKindChoice.All;

    /// <summary>What the condition asks.</summary>
    internal SmartRuleChoice Rule
    {
        get => _rule;
        set
        {
            if (value is null || !SetProperty(ref _rule, value))
            {
                return;
            }

            Value = value.Rule == SmartRule.KindIs ? Kinds[0].Kind : string.Empty;
            OnPropertyChanged(nameof(IsKind));
            OnPropertyChanged(nameof(IsTyped));
            OnPropertyChanged(nameof(Kind));
            Changed();
        }
    }

    private SmartRuleChoice _rule;

    /// <summary>What it asks about, typed; for "Kind is" the kind chosen.</summary>
    internal string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(Kind));
                Changed();
            }
        }
    }

    private string _value;

    /// <summary>Whether the value is chosen from the kinds rather than typed.</summary>
    internal bool IsKind => Rule.Rule == SmartRule.KindIs;

    /// <summary>Whether the value is typed: neither a kind chosen nor a rule that takes none.</summary>
    internal bool IsTyped => !IsKind && !SmartGroups.TakesNoValue(Rule.Rule);

    /// <summary>The kind a "Kind is" condition names.</summary>
    internal SmartKindChoice? Kind
    {
        get => Kinds.FirstOrDefault(kind => string.Equals(kind.Kind, Value, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value is not null)
            {
                Value = value.Kind;
            }
        }
    }

    internal SmartCondition Condition => new(Rule.Rule, Value.Trim());

    [RelayCommand]
    private void Remove() => _remove(this);
}
