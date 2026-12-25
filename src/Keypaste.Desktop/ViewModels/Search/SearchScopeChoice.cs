using System.Windows.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One choice of the scope pill's menu, ending in how much it searches.</summary>
internal sealed record SearchScopeChoice(SearchScope Scope, string Label, string Detail, bool IsChosen, ICommand Command) : IMenuChoice
{
    public string Spoken => Detail.Length > 0 ? $"{Label}, {Detail}" : Label;

    public object Parameter => Scope;
}
