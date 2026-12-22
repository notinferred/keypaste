using System.Windows.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One choice of the scope pill's menu.</summary>
internal sealed record SearchScopeChoice(SearchScope Scope, string Label, string Detail, bool IsChosen, ICommand Command) : IMenuChoice
{
    public object Parameter => Scope;
}
