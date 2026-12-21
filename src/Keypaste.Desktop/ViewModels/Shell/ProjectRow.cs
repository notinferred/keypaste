using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A project in the sidebar, beneath its vault's Environments while that is in view, with how many entries are tagged into it.</summary>
internal sealed record ProjectRow(string Name, int Count)
{
    /// <summary>The row's name for a screen reader.</summary>
    internal string Title => Name;

    internal string AutomationId => $"Project:{Name}";

    /// <summary>How many entries it holds, as the sidebar shows it: nothing for a project being made, which holds none yet.</summary>
    internal string CountText => UseText.Count(Count, hideZero: true);

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => CountText.Length > 0 ? $"{Name}, {CountText}" : Name;
}
