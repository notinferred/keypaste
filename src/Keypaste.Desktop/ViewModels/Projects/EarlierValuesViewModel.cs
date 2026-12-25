using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A cell's earlier values: secrets as dots until shown, each with when it was replaced.</summary>
internal sealed partial class EarlierValuesViewModel : ObservableObject
{
    private readonly IReadOnlyList<EarlierValue> _values;
    private readonly Func<EarlierValue, RelayCommand> _use;
    private readonly bool _hides;

    internal EarlierValuesViewModel(ProjectTableViewModel table, TableCell cell, IReadOnlyList<EarlierValue> values, Action close)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(close);

        _values = values;
        _hides = cell.IsHidden;
        Title = UseText.KeyIn(cell.Row.ShownName, cell.ShownEnvironment);
        CanUse = cell.TakesEdits;
        _use = value => new RelayCommand(() =>
        {
            close();
            table.UseEarlier(cell, value);
        });
        Rows = Read();
    }

    internal string Title { get; }

    internal bool CanUse { get; }

    [ObservableProperty]
    internal partial IReadOnlyList<EarlierValueRow> Rows { get; private set; }

    internal bool HoldsSecrets => _hides;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RevealLabel), nameof(RevealIcon))]
    internal partial bool Reveals { get; set; }

    partial void OnRevealsChanged(bool value) => Rows = Read();

    internal string RevealLabel => Reveals ? Strings.Hide : Strings.Reveal;

    internal string RevealIcon => Reveals ? "eye-off" : "eye";

    [RelayCommand]
    private void ToggleReveal() => Reveals = !Reveals;

    private IReadOnlyList<EarlierValueRow> Read() =>
        [.. _values.Select(value => new EarlierValueRow(
            TableValue.Of(value.Value, _hides, Reveals),
            PersonTime.DayOrClock(new DateTimeOffset(DateTime.SpecifyKind(value.Until, DateTimeKind.Utc)).ToLocalTime(), DateTimeOffset.Now),
            _use(value)))];
}
