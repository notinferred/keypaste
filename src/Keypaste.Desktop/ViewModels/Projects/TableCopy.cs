using Keypaste.Core.Projects;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A copy of a key's value offered from one environment to another, with what each held then: confirmed later, it is made only while both still do.</summary>
/// <param name="Key">The key.</param>
/// <param name="From">The environment copied from.</param>
/// <param name="To">The one that gets it.</param>
/// <param name="Source">What was offered.</param>
/// <param name="Replaced">What it would replace.</param>
internal sealed record TableCopy(string Key, string From, string To, TableCopy.Held Source, TableCopy.Held Replaced)
{
    /// <summary>What a cell held: in the vault, and as it shows with what isn't saved, its value's mark and what a copy of it is.</summary>
    internal sealed record Held(ProjectCellVersion Saved, string? Mark, ProjectCopy? Copy);

    internal static TableCopy Of(TableCell to, TableCell from) => new(to.Row.Name, from.Environment, to.Environment, HeldBy(from), HeldBy(to));

    internal static Held HeldBy(TableCell cell) => new(cell.Saved.Version, cell.Mark, cell.Copy);
}
