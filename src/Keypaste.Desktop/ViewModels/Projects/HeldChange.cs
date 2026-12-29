using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A change to a project's table with its value held apart, so it is cleared as every held secret is.</summary>
/// <param name="Shape">The change, without its value.</param>
internal sealed record HeldChange(ProjectTableChange Shape) : IDisposable
{
    /// <summary>The value it writes, or null.</summary>
    internal SecretField? Value { get; private init; }

    /// <summary>What writes the value again where the item this puts back no longer holds it, or null where the value was a login's.</summary>
    private HeldChange? Instead { get; init; }

    /// <summary>Whether it writes a value whose own item can't come back, so its field's type and what was set for agents on that item don't either.</summary>
    internal bool Recreates { get; private set; }

    /// <summary>A change that writes a value, held as every typed secret is.</summary>
    internal static HeldChange Writing(ProjectTableChange shape, string value, ClipboardCountdown clipboard)
    {
        var held = new HeldChange(shape) { Value = new SecretField(clipboard) { TakesLines = true } };
        held.Value.Load(value);
        return held;
    }

    /// <summary>A change that writes a copy of a value.</summary>
    internal static HeldChange Writing(ProjectTableChange shape, SecretField value, ClipboardCountdown clipboard)
    {
        var held = new HeldChange(shape) { Value = new SecretField(clipboard) { TakesLines = true } };
        held.Value.TakeFrom(value);
        return held;
    }

    internal ProjectTableChange Compose() => Value is { } value ? Shape with { Value = value.ComposeForWrite() } : Shape;

    public void Dispose()
    {
        Value?.Dispose();
        Instead?.Dispose();
        _marks?.Dispose();
    }

    // How the vault had what this takes back once the save had written it, with each value as a mark alone. Null for a change that takes nothing back.
    private string? _left;

    // On the first of those one save answers, for all of them.
    private ValueMarks? _marks;

    /// <summary>Notes how a save left what these take back, so that only what still stands so is taken back.</summary>
    internal static void Note(Vault vault, string project, IReadOnlyList<HeldChange> undo)
    {
        if (undo.Count == 0)
        {
            return;
        }

        var marks = undo[0]._marks = new ValueMarks();
        var table = ProjectTable.Read(vault, project, marks, TimeProvider.System);

        foreach (var change in undo)
        {
            change._left = change.Look(vault, table, marks);
        }
    }

    /// <summary>The changes whose place in the vault is as their save left it: what the person, an agent or another copy changed since stays.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="changes">The changes.</param>
    /// <param name="clashing">The keys an item can't come back for, since its tag would now clash with another value.</param>
    internal static IReadOnlyList<HeldChange> Standing(Vault vault, string project, IReadOnlyList<HeldChange> changes, out IReadOnlyList<string> clashing)
    {
        HashSet<string> clashes = new(StringComparer.Ordinal);
        clashing = [];
        List<HeldChange> all = [.. changes];

        if (all.Find(change => change._marks is not null)?._marks is not { } marks)
        {
            return all;
        }

        var table = ProjectTable.Read(vault, project, marks, TimeProvider.System);
        List<HeldChange> standing = [.. all.Where(change => change._left is null || change._left == change.Look(vault, table, marks))];
        standing.RemoveAll(change => change.Shape.Kind == ProjectTableChangeKind.RemoveKey && !TakesAllOf(change.Shape.Key));

        // Each cell that can't take its item back stays whole, which can leave another of that item's cells unable to.
        while (standing.Find(change => IsReturn(change.Shape) && !ProjectTableEdit.CanReturn(vault, project, change.Shape, [.. standing.Select(each => each.Shape).Where(IsReturn)])) is { } blocked)
        {
            var at = standing.FindIndex(change => change.IsOfCell(blocked.Shape.Key, blocked.Shape.Environment));
            standing.RemoveAll(change => change.IsOfCell(blocked.Shape.Key, blocked.Shape.Environment));

            if (blocked.Instead is { } instead && ProjectTableViewModel.ReadField(vault, blocked.Shape.Login!) is null)
            {
                standing.Insert(at, instead);
            }
            else
            {
                clashes.Add(blocked.Shape.Key);
            }
        }

        clashing = [.. clashes];
        return standing;

        static bool IsReturn(ProjectTableChange shape) => shape.Kind is ProjectTableChangeKind.ReturnLogin or ProjectTableChangeKind.ReturnItem;

        // A key the save added goes only with all its values, one given to it since stays.
        bool TakesAllOf(string key) =>
            table.Keys.Where(held => held.Name == key).SelectMany(held => held.Cells).Where(cell => cell.HasValue)
                .All(cell => standing.Exists(change => change.Shape is { Kind: ProjectTableChangeKind.RemoveValue } shape && shape.Key == key && shape.Environment == cell.Environment));
    }

    private bool IsOfCell(string key, string? environment) =>
        string.Equals(Shape.Key, key, StringComparison.Ordinal) && string.Equals(Shape.Environment, environment, StringComparison.Ordinal);

    // Stands where a cell's value could not be read, as while several items give it different ones; only the items' own return can undo it.
    private bool IsUnread { get; init; }

    /// <summary>
    /// Has what takes a save back follow what the save took out: an item comes back as itself, by its tag, from the recycle bin or with its removed
    /// field, and a value whose one item can't is written again. A key several items gave, not all of which can come back, can't be put back as it was.
    /// </summary>
    /// <param name="undo">What <see cref="Reversing"/> read before the save, which this takes over.</param>
    /// <param name="taken">What the save took out.</param>
    /// <param name="stuck">The keys that can't be put back, for which nothing is.</param>
    internal static IReadOnlyList<HeldChange> Following(IReadOnlyList<HeldChange> undo, IReadOnlyList<ProjectTaken> taken, out IReadOnlyList<string> stuck)
    {
        List<HeldChange> following = [];
        HashSet<string> unable = new(StringComparer.Ordinal);

        foreach (var change in undo)
        {
            var from = change.RestoresCell ? taken.Where(item => change.IsOfCell(item.Key, item.Environment)).ToList() : [];

            if (from.Count > 0 && from.TrueForAll(item => item.CanReturn))
            {
                following.Add(new(new ProjectTableChange(ProjectTableChangeKind.RemoveValue, change.Shape.Key, change.Shape.Environment)));
                var instead = from.Count == 1 && change.Value is not null ? change : null;
                following.AddRange(from.Select(item => new HeldChange(item.Return()) { Instead = instead }));

                if (instead is null)
                {
                    change.Dispose();
                }
                else
                {
                    instead.Recreates = true;
                }

                continue;
            }

            if (from.Count > 1 || change.IsUnread)
            {
                unable.Add(change.Shape.Key);
            }

            change.Recreates = from.Count > 0;
            following.Add(change);
        }

        stuck = [.. unable];

        if (unable.Count > 0)
        {
            Dispose(following);
            return [];
        }

        return following;
    }

    private bool RestoresCell => IsUnread || Shape is { Kind: ProjectTableChangeKind.SetValue, Login: null } or { Kind: ProjectTableChangeKind.UseLogin };

    private string Look(Vault vault, ProjectTable table, ValueMarks marks)
    {
        if (Shape is { Kind: ProjectTableChangeKind.SetValue, Login: { } login })
        {
            return ProjectTableViewModel.ReadField(vault, login) is { } value ? marks.Of(value) : string.Empty;
        }

        if (Shape.Kind == ProjectTableChangeKind.RemoveEnvironment)
        {
            return string.Empty;
        }

        var key = table.Keys.FirstOrDefault(key => string.Equals(key.Name, Shape.Key, StringComparison.Ordinal));

        if (Shape.Environment is not { } environment)
        {
            return $"{key is not null} {key?.IsNotSecret}";
        }

        var cell = key?.Cells.FirstOrDefault(cell => string.Equals(cell.Environment, environment, StringComparison.Ordinal));
        return $"{table.Environments.Contains(environment, StringComparer.Ordinal)} {cell?.HasValue ?? false} {(cell?.Login is { } from ? $"{from.Item.Uuid} {from.Field}" : cell?.Mark)}";
    }

    /// <inheritdoc/>
    public override string ToString() => Shape.ToString();

    internal static void Dispose(IEnumerable<HeldChange> changes)
    {
        foreach (var change in changes)
        {
            change.Dispose();
        }
    }

    /// <summary>What takes changes back, read from the vault before they are written; none where a value they replace can't be read, since part of a save is never taken back.</summary>
    internal static IReadOnlyList<HeldChange> Reversing(Vault vault, string project, IReadOnlyList<HeldChange> changes, ClipboardCountdown clipboard)
    {
        List<HeldChange> undo = [];
        var isWhole = false;

        try
        {
            isWhole = TryReverse(vault, project, [.. changes.Select(change => change.Shape)], clipboard, undo);
            return isWhole ? undo : [];
        }
        finally
        {
            if (!isWhole)
            {
                Dispose(undo);
            }
        }
    }

    private static bool TryReverse(Vault vault, string project, IReadOnlyList<ProjectTableChange> changes, ClipboardCountdown clipboard, List<HeldChange> undo)
    {
        using var marks = new ValueMarks();
        var table = ProjectTable.Read(vault, project, marks, TimeProvider.System);

        // A login's value is the login's, whatever becomes of the key it was typed for.
        foreach (var change in changes)
        {
            if (change is not { Kind: ProjectTableChangeKind.SetValue, Login: { } written })
            {
                continue;
            }

            if (ProjectTableViewModel.ReadField(vault, written) is not { } value)
            {
                return false;
            }

            undo.Add(Writing(change, value, clipboard));
        }

        foreach (var name in changes.Where(change => change.Key.Length > 0).Select(change => change.Key).Distinct(StringComparer.Ordinal))
        {
            if (table.Keys.FirstOrDefault(key => string.Equals(key.Name, name, StringComparison.Ordinal)) is not { } key)
            {
                undo.AddRange(changes.Where(change => string.Equals(change.Key, name, StringComparison.Ordinal) && change.Environment is not null).Select(change => change.Environment).Distinct(StringComparer.Ordinal)
                    .Select(environment => new HeldChange(new ProjectTableChange(ProjectTableChangeKind.RemoveValue, name, environment))));
                undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.RemoveKey, name)));
                continue;
            }

            var mine = changes.Where(change => string.Equals(change.Key, name, StringComparison.Ordinal)).ToList();

            if (!key.IsNotSecret && mine.Exists(change => change.Kind == ProjectTableChangeKind.MarkNotSecret))
            {
                undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.MakeSecret, name)));
            }

            var changed = mine.Exists(change => change.Kind == ProjectTableChangeKind.RemoveKey) ? key.Cells
                : mine.Where(change => change is { Environment: not null } and not { Kind: ProjectTableChangeKind.SetValue, Login: not null })
                    .Select(change => key.Cells.FirstOrDefault(cell => cell.Environment == change.Environment) ?? new ProjectTableCell(change.Environment!));

            foreach (var cell in changed)
            {
                if (!cell.HasValue)
                {
                    undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.RemoveValue, name, cell.Environment)));
                }
                else if (cell.Login is { } login)
                {
                    undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.UseLogin, name, cell.Environment, Login: login)));
                }
                else if (ProjectTable.ReadValue(vault, project, name, cell.Environment) is { } value)
                {
                    undo.Add(Writing(new(ProjectTableChangeKind.SetValue, name, cell.Environment), value, clipboard));
                }
                else
                {
                    undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.SetValue, name, cell.Environment)) { IsUnread = true });
                }
            }

            // After the values are back, so it shows them.
            if (key.IsNotSecret && mine.Exists(change => change.Kind is ProjectTableChangeKind.RemoveKey or ProjectTableChangeKind.MakeSecret))
            {
                undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.MarkNotSecret, name)));
            }

            if (!key.Cells.Any(cell => cell.HasValue))
            {
                undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.KeepName, name)));
            }
        }

        // An environment goes with what was put in it; one added empty has nothing to take back, and a project's first ones stay with it.
        if (undo.Count > 0 && table.Environments.Count > 0)
        {
            undo.AddRange(changes.Where(change => change.Kind == ProjectTableChangeKind.AddEnvironment && !table.Environments.Contains(change.Environment, StringComparer.Ordinal))
                .Select(change => new HeldChange(change with { Kind = ProjectTableChangeKind.RemoveEnvironment })));
        }

        return true;
    }
}
