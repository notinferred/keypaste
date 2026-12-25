using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One key's unsaved changes, or an environment to be added, as the bar lists them.</summary>
/// <param name="Name">The key's or the environment's name, fit to show.</param>
/// <param name="Kind">New or Removed, or null for a key whose values change.</param>
/// <param name="IsHidden">Whether its values are secrets.</param>
/// <param name="Lines">Old and new, a line for each environment.</param>
/// <param name="Undo">Puts it back as the vault has it.</param>
internal sealed record TableChangeGroup(string Name, string? Kind, bool IsHidden, IReadOnlyList<TableChangeLine> Lines, RelayCommand Undo)
{
    internal bool HasKind => Kind is not null;

    internal string UndoLabel => UseText.UndoKey(Name);
}
