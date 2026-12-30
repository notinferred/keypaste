using Keypaste.Core.Projects;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>Use one from a login: the vault's logins, the one for this key open by itself, and its fields to choose from.</summary>
internal sealed partial class LoginPickerViewModel : ObservableObject
{
    private readonly ProjectTableViewModel _table;
    private readonly TableCell _cell;
    private readonly IReadOnlyList<TableCell> _takers;
    private readonly Action _close;
    private readonly IReadOnlyList<LoginRow> _all;

    /// <param name="table">The table.</param>
    /// <param name="cell">The cell it opens at.</param>
    /// <param name="takers">Every cell that takes the login's value.</param>
    /// <param name="close">Closes it.</param>
    internal LoginPickerViewModel(ProjectTableViewModel table, TableCell cell, IReadOnlyList<TableCell> takers, Action close)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(close);

        _table = table;
        _cell = cell;
        _takers = takers;
        _close = close;
        _all = [.. table.LoginsFor(cell).Select(choice => new LoginRow(choice, cell.Login, table.VaultChanges, Use))];
        Logins = _all;

        // Open where the name says so, or where the value already comes from; never one that only happens to be first.
        if ((_all.FirstOrDefault(row => row.IsChosen) ?? _all.FirstOrDefault(row => row.Fits)) is { } first)
        {
            first.IsOpen = true;
        }
    }

    internal string Subject => Resources.UseText.KeyIn(_cell.Row.ShownName, _cell.ShownEnvironment);

    [ObservableProperty]
    internal partial string Query { get; set; } = string.Empty;

    partial void OnQueryChanged(string value) => Logins = [.. _all.Where(row => row.Title.Contains(value.Trim(), StringComparison.CurrentCultureIgnoreCase))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNone))]
    internal partial IReadOnlyList<LoginRow> Logins { get; private set; }

    internal bool HasNone => Logins.Count == 0;

    /// <summary>Opens one login and closes the rest.</summary>
    /// <param name="login">The login.</param>
    [RelayCommand]
    private void Open(LoginRow? login)
    {
        foreach (var row in _all)
        {
            row.IsOpen = ReferenceEquals(row, login) && !row.IsOpen;
        }
    }

    private void Use(ProjectLogin login)
    {
        _close();

        foreach (var taker in _takers)
        {
            _table.UseLogin(taker, login);
        }
    }
}
