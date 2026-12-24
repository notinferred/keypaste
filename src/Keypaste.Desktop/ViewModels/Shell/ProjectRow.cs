using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A project in the sidebar, beneath its vault's Environments while that is in view, with how many entries are tagged into it.</summary>
internal sealed record ProjectRow(string Name, int Count)
{
    /// <summary>The project while its new name is typed in this row, or null.</summary>
    internal EnvProjectViewModel? Renaming { get; init; }

    internal bool IsRenaming => Renaming is not null;

    /// <summary>The row's name for a screen reader.</summary>
    internal string Title => Name;

    internal string AutomationId => $"Project:{Name}";

    /// <summary>How many entries it holds, as the sidebar shows it: nothing for a project being made, which holds none yet.</summary>
    internal string CountText => UseText.Count(Count, hideZero: true);

    /// <summary>Whether an agent holds access to one of the project's items, as Agents says of the whole vault.</summary>
    internal bool HasAgentMark { get; init; }

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() =>
        string.Join(", ", new[] { Name, HasAgentMark ? Strings.AnAgentHasAccess : string.Empty, CountText }.Where(part => part.Length > 0));
}
