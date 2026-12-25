using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>Values a cell can take, its earlier ones or those of several items: secrets as dots until shown, each with where it comes from.</summary>
internal sealed partial class ValueChoicesViewModel : ObservableObject
{
    private readonly IReadOnlyList<ValueChoice> _values;
    private readonly Action _close;
    private readonly VaultChanges _changes;

    internal ValueChoicesViewModel(string kind, TableCell cell, IReadOnlyList<ValueChoice> values, Action close)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(close);

        _values = values;
        _close = close;
        HoldsSecrets = cell.IsHidden;
        Kind = kind;
        Title = UseText.KeyIn(cell.Row.ShownName, cell.ShownEnvironment);
        CanUse = cell.TakesValues;
        _changes = cell.VaultChanges;
        Rows = Read();
    }

    /// <summary>What a screen reader calls the list.</summary>
    internal string Kind { get; }

    internal string Title { get; }

    internal bool CanUse { get; }

    [ObservableProperty]
    internal partial IReadOnlyList<ValueChoiceRow> Rows { get; private set; }

    internal bool HoldsSecrets { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RevealLabel), nameof(RevealIcon))]
    internal partial bool Reveals { get; set; }

    partial void OnRevealsChanged(bool value) => Rows = Read();

    internal string RevealLabel => Reveals ? Strings.Hide : Strings.Reveal;

    internal string RevealIcon => Reveals ? "eye-off" : "eye";

    [RelayCommand]
    private void ToggleReveal() => Reveals = !Reveals;

    private IReadOnlyList<ValueChoiceRow> Read() =>
        [.. _values.Select(value => new ValueChoiceRow(TableValue.Of(value.Value, HoldsSecrets, Reveals), value.From, _changes.Command(() =>
        {
            _close();
            value.Use();
        })))];
}
