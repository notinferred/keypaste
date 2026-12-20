using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>One of a vault's folders under its kinds: a group, one level deep, a nested one named by its path.</summary>
/// <param name="Vault">The vault the folder is in.</param>
/// <param name="GroupPath">The group's path in the file.</param>
/// <param name="Name">What it is called, such as "Work / AWS".</param>
/// <param name="Items">How many items it holds itself.</param>
internal sealed record FolderRow(VaultSection Vault, string GroupPath, string Name, int Items)
{
    internal string Title => Name;

    /// <summary>Its count as the sidebar shows it: none for an empty folder.</summary>
    internal string Count => UseText.Count(Items, hideZero: true);

    internal static string AutomationId => "Folder";

    public override string ToString() => Count.Length > 0 ? $"{Name}, {Count}" : Name;
}
