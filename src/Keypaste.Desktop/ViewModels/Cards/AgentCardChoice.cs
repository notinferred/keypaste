using System.Windows.Input;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One choice in the menu a row of the card's second step opens.</summary>
/// <param name="Words">What it says.</param>
/// <param name="IsChosen">Whether it is the choice in effect.</param>
/// <param name="Command">What choosing it runs.</param>
internal sealed record AgentCardChoice(IReadOnlyList<Word> Words, bool IsChosen, ICommand Command) : IMenuChoice
{
    /// <inheritdoc/>
    public string Label => Word.Join(Words);

    ICommand? IMenuChoice.Command => Command;
}
