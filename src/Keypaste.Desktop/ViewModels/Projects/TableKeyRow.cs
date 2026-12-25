using Keypaste.Core;
using Keypaste.Core.Projects;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One key of a project's table, with a cell for each environment.</summary>
internal sealed class TableKeyRow : ObservableObject
{
    private readonly bool _savedHidden;

    internal TableKeyRow(ProjectTableViewModel table, ProjectTableKey key, bool isNew = false)
    {
        Name = key.Name;
        IsNew = isNew;
        _savedHidden = key.IsHidden;
        Cells = [.. key.Cells.Select(cell => new TableCell(table, this, cell))];
        Judge();
    }

    internal string Name { get; }

    internal string ShownName => EntryNameSanitizer.Sanitize(Name).Text;

    /// <summary>The icon that says what kind of thing the name is for.</summary>
    internal string Icon => TableKeyIcon.For(Name);

    /// <summary>Whether the vault doesn't have the key yet.</summary>
    internal bool IsNew { get; }

    /// <summary>Whether saving takes the key out of the project.</summary>
    internal bool IsRemoved { get; private set; }

    /// <summary>Whether its values are secrets: the vault's type says so, or a value typed here is one.</summary>
    internal bool IsHidden { get; private set; }

    internal IReadOnlyList<TableCell> Cells { get; }

    internal bool IsChanged => IsNew || IsRemoved || Cells.Any(cell => cell.Draft is not null);

    internal TableCell this[string environment] => Cells.First(cell => string.Equals(cell.Environment, environment, StringComparison.Ordinal));

    internal void Remove(bool removed)
    {
        IsRemoved = removed;
        Say();
    }

    internal void Say()
    {
        Judge();
        OnPropertyChanged(string.Empty);

        foreach (var cell in Cells)
        {
            cell.Say();
        }
    }

    private void Judge() => IsHidden = _savedHidden || Cells.Any(cell => cell.Login is not null || cell.Draft?.Value is { } value && ProjectTable.IsSecret(Name, value.Compose()));
}
