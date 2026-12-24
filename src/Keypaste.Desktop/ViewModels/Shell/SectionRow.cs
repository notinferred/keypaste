using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A group's label in the sidebar: Projects, which opens the Projects place, or Folders, which only names the folders under it.</summary>
/// <param name="Place">What it heads: <see cref="ItemPlace.Environments"/> or <see cref="ItemPlace.Folder"/>.</param>
internal sealed record SectionRow(ItemPlace Place)
{
    internal string Title => Place == ItemPlace.Environments ? Strings.Projects : Strings.Folders;

    internal string Icon => Place == ItemPlace.Environments ? "box" : "folder";

    /// <summary>Whether choosing it goes somewhere: Projects opens the vault's first project, or the place to make one; Folders is a label.</summary>
    internal bool IsPlace => Place == ItemPlace.Environments;

    /// <summary>Whether a + beside it starts a new project: Projects' does.</summary>
    internal bool OffersNew => Place == ItemPlace.Environments;

    /// <summary>Whether a line sets it apart from the rows above it: Projects from the vault's own places.</summary>
    internal bool HasDivider => Place == ItemPlace.Environments;

    internal string AutomationId => Place == ItemPlace.Environments ? "PlaceEnvironments" : "Folders";

    /// <summary>Whether an agent holds access to an item of one of the projects it stands for, where the rail folds them into its icon.</summary>
    internal bool HasAgentMark { get; init; }

    public override string ToString() => HasAgentMark ? $"{Title}, {Strings.AnAgentHasAccess}" : Title;
}
