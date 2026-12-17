using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.Tests;

/// <summary>What a person does in the sidebar before a test's step: open the vault's Projects, choose one of its places, or narrow All items to a kind.</summary>
internal static class SidebarSteps
{
    /// <summary>One of the vault in view's places: All items or Trash, its Projects label, or Favorites and Shared with me, which list every open vault's.</summary>
    internal static object Place(this ShellViewModel shell, ItemPlace place) => place switch
    {
        ItemPlace.Environments => shell.SidebarRows.OfType<SectionRow>().Single(row => row.IsPlace),
        ItemPlace.Favorites or ItemPlace.Shared => shell.SidebarRows.OfType<PlaceRow>().Single(row => row.IsTop && row.Place == place),
        _ => shell.SidebarRows.OfType<PlaceRow>().Single(row => row.Vault == shell.VaultInView && row.Place == place),
    };

    /// <summary>All items narrowed to one kind from the list header's All kinds menu.</summary>
    internal static EntriesViewModel ShowKind(this ShellViewModel shell, ItemPlace kind)
    {
        shell.SelectedSidebarRow = shell.Place(ItemPlace.All);
        var entries = (EntriesViewModel)shell.Content!;
        entries.ChooseKindCommand.Execute(kind);
        return entries;
    }

    /// <summary>Opens the vault's Projects, which lists its projects in the sidebar under its label.</summary>
    internal static ShellViewModel ShowEnvironments(this ShellViewModel shell)
    {
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Environments);
        return shell;
    }

    /// <summary>The project named <paramref name="name"/>, as the shell knows it, Projects opened first; choosing it opens it.</summary>
    internal static ProjectRow ProjectRowNamed(this ShellViewModel shell, string name) =>
        shell.ShowEnvironments().Projects.Single(row => row.Name == name);
}
