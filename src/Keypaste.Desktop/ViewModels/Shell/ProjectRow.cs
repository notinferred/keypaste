using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A project in the sidebar, beneath its vault's Environments while that is in view.</summary>
/// <param name="Vault">The vault the project is in.</param>
/// <param name="Name">The project's name, as the vault holds it.</param>
internal sealed record ProjectRow(VaultSection Vault, string Name)
{
    /// <summary>The project while its new name is typed in this row, or null.</summary>
    internal EnvProjectViewModel? Renaming { get; init; }

    internal bool IsRenaming => Renaming is not null;

    /// <summary>The row's name for a screen reader.</summary>
    internal string Title => Name;

    internal string AutomationId => $"Project:{Name}";

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => Name;
}
