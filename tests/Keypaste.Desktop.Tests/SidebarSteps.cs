using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Tests;

/// <summary>What a person does in the sidebar before a test's step: open the vault's Environments or choose one of its places.</summary>
internal static class SidebarSteps
{
    /// <summary>One of the vault in view's places.</summary>
    internal static PlaceRow Place(this ShellViewModel shell, ItemPlace place) =>
        shell.SidebarRows.OfType<PlaceRow>().Single(row => row.Vault == shell.VaultInView && row.Place == place);

    /// <summary>Opens the vault's Environments, which lists its projects in the sidebar under it.</summary>
    internal static ShellViewModel ShowEnvironments(this ShellViewModel shell)
    {
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Environments);
        return shell;
    }

    /// <summary>The environment named <paramref name="name"/>, as the shell knows it, Environments opened first; choosing it opens it.</summary>
    internal static ProjectRow ProjectRowNamed(this ShellViewModel shell, string name) =>
        shell.ShowEnvironments().Projects.Single(row => row.Name == name);
}
