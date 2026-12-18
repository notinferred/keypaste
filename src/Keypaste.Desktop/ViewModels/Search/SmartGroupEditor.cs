using System.Collections.ObjectModel;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>The smart group editor over the window: a name, conditions every listed item meets, and how many items meet them now.</summary>
internal sealed partial class SmartGroupEditor : ObservableObject
{
    private readonly SmartGroup? _editing;
    private readonly IReadOnlyList<SmartItem> _items;
    private readonly DateTimeOffset _now;
    private readonly TimeZoneInfo _zone;
    private readonly Func<SmartGroupEditor, Task> _save;
    private readonly Func<SmartGroupEditor, Task> _delete;
    private readonly Action _cancel;

    /// <param name="vault">The vault keeping the group, whose items it lists.</param>
    /// <param name="editing">The group changed, or null for a new one.</param>
    /// <param name="items">The vault's items as the conditions read them, for the count.</param>
    /// <param name="now">The time an expiry or a change counts from.</param>
    /// <param name="zone">The person's time zone, whose midnight a change today counts from.</param>
    /// <param name="save">Saves the group the editor holds.</param>
    /// <param name="delete">Deletes the group edited.</param>
    /// <param name="cancel">Closes the editor.</param>
    /// <param name="draft">What a new group starts as, such as the search Save this search keeps; ignored while editing.</param>
    internal SmartGroupEditor(VaultSection vault, SmartGroup? editing, IReadOnlyList<SmartItem> items, DateTimeOffset now, TimeZoneInfo zone, Func<SmartGroupEditor, Task> save, Func<SmartGroupEditor, Task> delete, Action cancel, SmartGroup? draft = null)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(items);

        Vault = vault;
        _editing = editing;
        _items = items;
        _now = now;
        _zone = zone;
        _save = save;
        _delete = delete;
        _cancel = cancel;
        var start = editing ?? draft;
        _name = start?.Name ?? string.Empty;

        foreach (var condition in start?.Conditions is { Count: > 0 } conditions ? conditions : [new SmartCondition(SmartRule.TagIs, string.Empty)])
        {
            Conditions.Add(new SmartConditionRow(condition, Recount, RemoveCondition));
        }
    }

    /// <summary>The vault keeping the group.</summary>
    internal VaultSection Vault { get; }

    /// <summary>The group changed, or null for a new one.</summary>
    internal SmartGroup? Editing => _editing;

    internal string Heading => _editing is null ? $"New saved search in {Vault.Title}" : "Edit saved search";

    /// <summary>Whether the editor offers Delete: only for a group already saved.</summary>
    internal bool CanDelete => _editing is not null;

    /// <summary>What the sidebar calls the group.</summary>
    internal string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                Problem = null;
            }
        }
    }

    private string _name;

    /// <summary>The conditions every listed item meets.</summary>
    internal ObservableCollection<SmartConditionRow> Conditions { get; } = [];

    /// <summary>How many of the vault's items meet the conditions as they stand.</summary>
    internal string MatchCount
    {
        get
        {
            var count = _items.Count(item => SmartGroups.Matches(Group(), item, _now, _zone));
            return string.Create(CultureInfo.CurrentCulture, $"{count} {(count == 1 ? "item matches" : "items match")}");
        }
    }

    /// <summary>Why Save was refused, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string? Problem { get; set; }

    internal bool HasProblem => Problem is not null;

    /// <summary>The group as the editor holds it, keeping the id of the one edited.</summary>
    internal SmartGroup Group() =>
        new(_editing?.Id ?? _newId, Name.Trim(), [.. Conditions.Select(row => row.Condition)]);

    private readonly string _newId = SmartGroups.New(string.Empty, []).Id;

    [RelayCommand]
    private void AddCondition()
    {
        Conditions.Add(new SmartConditionRow(new SmartCondition(SmartRule.WebsiteContains, string.Empty), Recount, RemoveCondition));
        Recount();
    }

    private void RemoveCondition(SmartConditionRow row)
    {
        Conditions.Remove(row);
        Recount();
    }

    private void Recount()
    {
        Problem = null;
        OnPropertyChanged(nameof(MatchCount));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!SmartGroups.IsValid(Group(), out var error))
        {
            Problem = error;
            return;
        }

        await _save(this).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task DeleteAsync() => _delete(this);

    [RelayCommand]
    private void Cancel() => _cancel();
}
