namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One choice of the scope pill's menu.</summary>
internal sealed record SearchScopeChoice(SearchScope Scope, string Label, string Detail, bool IsChosen, IRelayCommand Command)
{
    internal string? Mark => IsChosen ? "check" : null;
}
