using System.Windows.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A row of the vault menu over Agents' and Security's lists, the vault shown checked.</summary>
internal sealed record VaultMenuChoice(string Label, bool IsChosen, ICommand Command) : IMenuChoice
{
    /// <summary>The menu's rows for a screen's choices.</summary>
    /// <param name="choices">What the screen offers.</param>
    /// <param name="shown">The one it shows.</param>
    /// <param name="show">Shows another.</param>
    internal static IReadOnlyList<VaultMenuChoice> For(IReadOnlyList<VaultChoice> choices, VaultChoice? shown, Action<VaultChoice> show) =>
        [.. choices.Select(choice => new VaultMenuChoice(choice.Title, Equals(choice, shown), new RelayCommand(() => show(choice))))];
}
