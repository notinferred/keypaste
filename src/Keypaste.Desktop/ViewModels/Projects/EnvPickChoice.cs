using System.Windows.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One item a variable is on in a stage where several items hold it, and the command that picks it to answer.</summary>
/// <param name="Title">The item's title.</param>
/// <param name="Origin">Where its value came from, such as <c>supplied by claude-code; a model has seen it</c>, or empty.</param>
/// <param name="IsChosen">Whether it is the one that answers now.</param>
/// <param name="Pick">Picks it.</param>
internal sealed record EnvPickChoice(string Title, string Origin, bool IsChosen, IRelayCommand Pick) : IMenuChoice
{
    string IMenuChoice.Label => Shown;

    ICommand IMenuChoice.Command => Pick;

    /// <summary>What the menu shows: the title, and the origin beside it where there is one.</summary>
    internal string Shown => Origin.Length > 0 ? $"{Title} · {Origin}" : Title;
}
