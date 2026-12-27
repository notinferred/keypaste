using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.ViewModels.Shell;

// What is done to a project from outside its page: from its sidebar row's menu, or a search that found it.
internal sealed partial class ShellViewModel
{
    /// <summary>Whether <paramref name="row"/>'s vault is open and still has its project, one just made and still empty included.</summary>
    internal bool Holds(ProjectRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return OnScreen(row) is not null || (!row.Vault.IsLocked && row.Vault.Projects?.Any(project => string.Equals(project.Name, row.Name, StringComparison.Ordinal)) == true);
    }

    /// <summary>The environments of <paramref name="row"/>'s project, in the order its page lists them; none once its vault is locked.</summary>
    internal IReadOnlyList<string> EnvironmentsOf(ProjectRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return OnScreen(row) is { } open ? open.Table.Environments
            : row.Vault.IsLocked ? []
            : [.. row.Vault.Projects?.FirstOrDefault(project => string.Equals(project.Name, row.Name, StringComparison.Ordinal))?.Environments.Select(environment => environment.Name) ?? []];
    }

    /// <summary>
    /// Does <paramref name="act"/> on <paramref name="row"/>'s project, opening it first where another is in view, since its page holds what
    /// the act asks; nothing once the vault is locked or no longer has it.
    /// </summary>
    internal void OnProjectOf(ProjectRow row, Action<EnvProjectViewModel>? act = null)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (OnScreen(row) is { } shown)
        {
            act?.Invoke(shown);
            return;
        }

        Leave(() =>
        {
            // The question about unsaved work may have waited past a lock.
            if (!Holds(row))
            {
                return;
            }

            Search = string.Empty;
            ShowProject(row.Name, row.Vault);

            if (OnScreen(row) is { } opened)
            {
                act?.Invoke(opened);
            }
        });
    }

    private EnvProjectViewModel? OnScreen(ProjectRow row) =>
        row.Vault == _itemsVault && !row.Vault.IsLocked && Content is EnvSetsViewModel { ShowsProject: true, OpenProject: { } open } && string.Equals(open.Name, row.Name, StringComparison.Ordinal) ? open : null;
}
