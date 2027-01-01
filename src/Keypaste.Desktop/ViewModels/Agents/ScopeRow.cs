using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One row of what an agent can find: a kind the person switches on or off, or a folder or item they picked and can remove.</summary>
/// <param name="icon">Its icon.</param>
/// <param name="name">What it is about.</param>
internal sealed partial class ScopeRow(string icon, string name) : ObservableObject
{
    /// <summary>What tells a picked one from the others.</summary>
    internal string Key { get; init; } = string.Empty;

    /// <summary>Its icon.</summary>
    internal string Icon => icon;

    /// <summary>What it is about.</summary>
    internal string Name => name;

    /// <summary>The line under its name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Help))]
    internal partial string About { get; set; } = string.Empty;

    /// <summary>Whether its switch is on; null where only a part is.</summary>
    [ObservableProperty]
    internal partial bool? IsOn { get; set; } = false;

    /// <summary>How much of its list is ticked, such as "2 of 3".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenerSpoken))]
    internal partial string Count { get; set; } = string.Empty;

    /// <summary>Whether its list shows under it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsList))]
    internal partial bool IsOpen { get; set; }

    /// <summary>Whether it is marked as what decides a request.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Help))]
    internal partial bool IsMarked { get; set; }

    /// <summary>What a screen reader adds to its switch: the line under its name, and its mark, which is only drawn.</summary>
    internal string Help => IsMarked ? string.Join(". ", new[] { About, Strings.DecidesTheRequest }.Where(words => words.Length > 0)) : About;

    /// <summary>Asks for its switch to change; null for a row without one.</summary>
    internal Action? Turn { get; init; }

    /// <summary>Takes it out of what the person picked; null for a row that stays.</summary>
    internal Action? Remove { get; init; }

    /// <summary>What it opens to, to tick; null for a row that opens to nothing.</summary>
    internal IReadOnlyList<SeenRow>? List { get; init; }

    /// <summary>Whether it has a switch.</summary>
    internal bool HasSwitch => Turn is not null;

    /// <summary>Whether it can be removed.</summary>
    internal bool CanRemove => Remove is not null;

    /// <summary>Whether it opens to a list.</summary>
    internal bool HasList => List is not null;

    /// <summary>Whether its list is drawn.</summary>
    internal bool ShowsList => IsOpen && HasList;

    /// <summary>What a screen reader says for the button that opens its list.</summary>
    internal string OpenerSpoken => $"{Name}: {Count}";

    /// <summary>Whether another row is for the same thing under the same name.</summary>
    internal bool IsSame(ScopeRow other) => (Key, Icon, Name) == (other.Key, other.Icon, other.Name);

    [RelayCommand]
    private void AskToTurn() => Turn?.Invoke();

    [RelayCommand]
    private void Open() => IsOpen = !IsOpen;

    [RelayCommand]
    private void TakeOut() => Remove?.Invoke();
}
