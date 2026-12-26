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

    /// <summary>What takes changes back, read from the vault before they are written.</summary>
    internal static IReadOnlyList<HeldChange> Reversing(Vault vault, string project, IReadOnlyList<HeldChange> changes, ClipboardCountdown clipboard)
    {
        using var marks = new ValueMarks();
        var table = ProjectTable.Read(vault, project, marks, TimeProvider.System);
        List<HeldChange> undo = [];

        foreach (var name in changes.Where(change => change.Shape.Key.Length > 0).Select(change => change.Shape.Key).Distinct(StringComparer.Ordinal))
        {
            if (table.Keys.FirstOrDefault(key => string.Equals(key.Name, name, StringComparison.Ordinal)) is not { } key)
            {
                undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.RemoveKey, name)));
                continue;
            }

            var mine = changes.Where(change => string.Equals(change.Shape.Key, name, StringComparison.Ordinal)).ToList();

            if (!key.IsNotSecret && mine.Exists(change => change.Shape.Kind == ProjectTableChangeKind.MarkNotSecret))
            {
                undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.MakeSecret, name)));
            }

            foreach (var cell in key.Cells.Where(cell => mine.Exists(change => change.Shape.Kind == ProjectTableChangeKind.RemoveKey || change.Shape.Environment == cell.Environment)))
            {
                var writesLogin = mine.Exists(change => change.Shape is { Kind: ProjectTableChangeKind.SetValue, Login: not null } shape && shape.Environment == cell.Environment);

                if (!cell.HasValue)
                {
                    undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.RemoveValue, name, cell.Environment)));
                }
                else if (cell.Login is { } login && !writesLogin)
                {
                    undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.UseLogin, name, cell.Environment, Login: login)));
                }
                else if (ProjectTable.ReadValue(vault, project, name, cell.Environment) is { } value)
                {
                    undo.Add(Writing(new(ProjectTableChangeKind.SetValue, name, cell.Environment, Login: cell.Login), value, clipboard));
                }
            }

            // After the values are back, so it shows them.
            if (key.IsNotSecret && mine.Exists(change => change.Shape.Kind is ProjectTableChangeKind.RemoveKey or ProjectTableChangeKind.MakeSecret))
            {
                undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.MarkNotSecret, name)));
            }

            if (!key.Cells.Any(cell => cell.HasValue))
            {
                undo.Add(new(new ProjectTableChange(ProjectTableChangeKind.KeepName, name)));
            }
        }

        return undo;
    }
}
