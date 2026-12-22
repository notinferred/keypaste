using System.Windows.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>
/// One choice in one of the log's three menus: a whose or the refusals, by <see cref="Filter"/>, or an item, by <see cref="Item"/>; the menu's
/// words for it, the words the status states it in, so a filtered log never reads as the whole log, and whether it is the one chosen.
/// </summary>
internal sealed partial class LogChoice(LogFilter filter, string? item, string label, string words, Action<LogChoice> choose) : ObservableObject, IMenuChoice
{
    internal LogFilter Filter => filter;

    internal string? Item => item;

    public string Label => label;

    ICommand IMenuChoice.Command => ChooseCommand;

    internal string Words => words;

    [ObservableProperty]
    internal partial bool IsChosen { get; set; }

    [RelayCommand]
    private void Choose() => choose(this);

    public override string ToString() => label;
}
