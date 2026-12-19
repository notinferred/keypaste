using System.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A heading in Items' list over one section's rows, which folds them away and cannot be chosen.</summary>
/// <param name="Key">What the section is, kept across rebuilds of the list so it stays folded: its grouping and its title.</param>
/// <param name="Title">What it says, such as Today or Work / AWS.</param>
/// <param name="Count">How many items it holds.</param>
/// <param name="IsCollapsed">Whether its rows are folded away.</param>
/// <param name="IsProject">Whether it is a project's own items, its name drawn in the monospace as a project's is (A12).</param>
internal sealed record ListSection(string Key, string Title, int Count, bool IsCollapsed, bool IsProject = false)
{
    internal string Chevron => IsCollapsed ? "chevron-right" : "chevron-down";

    internal string CountText => Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>What a screen reader says of its row: the title, how many items and whether it is folded.</summary>
    internal string Spoken => UseText.Fold(IsCollapsed, IsProject ? UseText.ProjectSection(Title) : Title, UseText.Items(CountText));

    /// <summary>Its fold's name and tooltip: what pressing it does.</summary>
    internal string FoldLabel => UseText.ShowOrHide(IsCollapsed, Title);

    public override string ToString() => Spoken;
}
