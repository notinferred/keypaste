using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A project in the sidebar, beneath its vault's Environments while that is in view.</summary>
internal sealed record ProjectRow(string Name)
{
    /// <summary>The project while its new name is typed in this row, or null.</summary>
    internal EnvProjectViewModel? Renaming { get; init; }

    /// <summary>Whether another copy of the vault has other values for it, which wait for the person.</summary>
    internal bool HasOtherValues { get; init; }

    internal bool IsRenaming => Renaming is not null;

    /// <summary>The row's name for a screen reader.</summary>
    internal string Title => HasOtherValues ? Resources.UseText.ProjectWithOtherValues(Name) : Name;

    internal string AutomationId => $"Project:{Name}";

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => Title;
}
