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

    public void Dispose() => Value?.Dispose();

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
                    return false;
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
