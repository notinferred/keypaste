
namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One folder this computer allowed to use the project, with Remove.</summary>
/// <param name="folder">The folder.</param>
/// <param name="remove">Removes its allow.</param>
internal sealed class AllowedFolderRow(string folder, Action remove)
{
    internal string Folder { get; } = folder;

    internal string Shown => ProjectFolderViewModel.ShownPath(Folder);

    internal RelayCommand RemoveCommand { get; } = new(remove);
}
