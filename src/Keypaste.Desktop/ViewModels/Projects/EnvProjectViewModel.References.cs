using Keypaste.Core;
using Keypaste.Core.Projects;

namespace Keypaste.Desktop.ViewModels.Projects;

// The linked folders' reference files, which follow a rename of the project or one of its stages.
internal sealed partial class EnvProjectViewModel
{
    private delegate int PlansReferences(Vault vault, string path, out string text, out string problem);

    /// <summary>Points every linked folder's file at the new name, sealed again where it was sealed.</summary>
    /// <param name="folders">The folders linked when the rename was saved, since a lock forgets them.</param>
    /// <param name="plan">Reads what the rename changes in one file.</param>
    /// <returns>Each file left with the old name and why, or null.</returns>
    private string? FollowInFolders(IReadOnlyList<string> folders, PlansReferences plan)
    {
        List<string> problems = [];

        foreach (var path in folders.Select(folder => Path.Combine(folder, EnvReferenceFile.FileName)))
        {
            using var read = _session.Read();
            var problem = "the vault locked first";

            if (read.Vault is { } vault && plan(vault, path, out var text, out problem) > 0)
            {
                ProjectReferenceRename.TryWrite(path, text, out problem);
            }

            if (problem.Length > 0)
            {
                problems.Add($"{ProjectFolderViewModel.ShownPath(path)} was not updated: {problem.TrimEnd('.')}.");
            }
        }

        return problems.Count > 0 ? string.Join(" ", problems) : null;
    }

    private List<string> LinkedFolders() => [.. Seal.AllowedFolders.Select(row => row.Folder)];
}
