using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

// Values another copy of the vault has. The one in use stays until the person chooses, and a choice waits for Save.
internal sealed partial class ProjectTableViewModel
{
    private List<OtherValueRow> _others = [];

    /// <summary>The keys with another value that the search leaves, chosen or not.</summary>
    internal IReadOnlyList<OtherValueRow> OtherRows { get; private set; } = [];

    internal bool HasOthers => _others.Count > 0;

    /// <summary>How many still wait for a choice.</summary>
    internal int OtherCount => _others.Count(row => row.IsOpen);

    internal bool HasOpenOthers => OtherCount > 0;

    internal string OtherLabel => HasOpenOthers ? UseText.OtherValuesWait(OtherCount) : Strings.OtherValue;

    internal bool ShowsOther => Filter == TableFilter.OtherValue;

    internal bool ShowsOtherRows => ShowsOther && OtherRows.Count > 0;

    /// <summary>What waits for a cell, chosen or not, or null.</summary>
    internal OtherValueRow? OtherOf(TableCell cell) => _others.Find(row => row.Key.Key == cell.Row.Name && row.Key.Environments.Contains(cell.Environment, StringComparer.Ordinal));

    private IEnumerable<TableCell> CellsOf(OtherValueRow row) => Find(row.Key.Key)?.Cells.Where(cell => row.Key.Environments.Contains(cell.Environment, StringComparer.Ordinal)) ?? [];

    internal bool ShowsInUse(OtherValueRow row) => CellsOf(row).FirstOrDefault() is { Saved: { HasValue: true, IsHidden: false }, Row.IsNotSecret: true };

    internal string? ReadSide(OtherValueRow row, OtherValue? other) =>
        _session.Read(vault => other is null ? OtherValues.ReadInUse(vault, row.Key) : OtherValues.ReadOther(vault, row.Key, other), null);

    /// <summary>Marks what to do with a key's values, unsaved. Another copy's value replaces what was typed over the one in use.</summary>
    internal void ChooseValue(OtherValueRow row, OtherValueSide side)
    {
        if (IsSaving || !_others.Contains(row))
        {
            return;
        }

        EndEdit();
        Mark(row, side);
        Arrange();
    }

    private void Mark(OtherValueRow row, OtherValueSide? side)
    {
        row.Put(side);

        foreach (var cell in CellsOf(row).ToList())
        {
            if (row.TakesOther)
            {
                cell.Put(null);
                cell.Row.Remove(false);
            }

            cell.Row.Say();
        }
    }

    /// <summary>A value typed or chosen in a cell replaces a choice to use another copy's there.</summary>
    private void LeaveOther(TableCell cell)
    {
        if (OtherOf(cell) is { TakesOther: true } row)
        {
            Mark(row, null);
        }
    }

    /// <summary>Keeps every value in use that is listed.</summary>
    [RelayCommand]
    internal void KeepAll() => ChooseAll(row => row.InUse);

    /// <summary>Uses the other copy's value for every listed key that has one; of several the person picks.</summary>
    [RelayCommand]
    internal void UseAll() => ChooseAll(row => row.Others is [var one] ? one : row.Chosen);

    private void ChooseAll(Func<OtherValueRow, OtherValueSide?> side)
    {
        if (IsSaving)
        {
            return;
        }

        EndEdit();

        foreach (var row in OtherRows)
        {
            Mark(row, side(row));
        }

        Arrange();
    }

    /// <summary>Hides every value an eye showed here.</summary>
    internal void HideOthers() => _others.ForEach(row => row.Hide());

    // What was chosen stays where the same values still wait.
    private void LoadOthers(Core.Vault vault)
    {
        var before = _others;
        _others = [.. OtherValues.Read(vault).Where(key => string.Equals(key.Project, Project, StringComparison.Ordinal)).Select(key => new OtherValueRow(this, key))];

        foreach (var row in _others)
        {
            if (before.Find(old => old.Key.Id == row.Key.Id) is { Chosen: { } chosen } same && same.Key.Others.SequenceEqual(row.Key.Others))
            {
                row.Put(row.Sides.First(side => side.Other == chosen.Other));
            }
        }

        if (_keys.Count == 0 && HasOthers)
        {
            Filter = TableFilter.OtherValue;
        }
        else if (!HasOthers && ShowsOther)
        {
            Filter = TableFilter.All;
        }
    }

    // A key that is being removed takes its choice with it.
    private IEnumerable<OtherValueRow> ChosenOthers => _others.Where(row => !row.IsOpen && Find(row.Key.Key) is not { IsRemoved: true });

    private List<(KeyWithOtherValues Key, OtherValue? Use)> Choices() => [.. ChosenOthers.Select(row => (row.Key, row.Chosen!.Other))];

    // Each as the change of a value it is, which Undo after Save puts back. A kept value has nothing to put back.
    private IEnumerable<HeldChange> Taken() =>
        ChosenOthers.Where(row => row.TakesOther).SelectMany(row => row.Key.Environments.Select(environment => new HeldChange(new ProjectTableChange(
            row.Chosen!.Other!.IsRemoval ? ProjectTableChangeKind.RemoveValue : ProjectTableChangeKind.SetValue, row.Key.Key, environment))));

    private TableChangeGroup ChangeOf(OtherValueRow row) => new(
        row.ShownName,
        row.TakesOther ? Strings.OtherCopy : UseText.KeptIn(row.ShownEnvironments),
        row.TakesOther,
        !row.TakesOther ? [] :
        [
            new TableChangeLine(row.ShownEnvironments, ShownSide(row.InUse, row.Key.IsHere), ShownSide(row.Chosen!, !row.Chosen!.Other!.IsRemoval)),
        ],
        new RelayCommand(
            () =>
            {
                Mark(row, null);
                Arrange();
                ShowsChanges &= HasChanges;
                ReadChanges();
            },
            () => !IsSaving));

    private TableValue ShownSide(OtherValueSide side, bool hasValue) => !hasValue ? TableValue.Missing
        : RevealsChanges ? TableValue.Of(ReadSide(side.Row, side.Other), isSecret: true, reveals: true)
        : new TableValue(Presentation.Mask.Stored, 0, true, false);
}
