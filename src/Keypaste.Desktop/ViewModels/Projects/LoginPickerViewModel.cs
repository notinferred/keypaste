using Keypaste.Core.Projects;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>Use one from a login: the vault's logins, the one for this key open by itself, and its fields to choose from.</summary>
internal sealed partial class LoginPickerViewModel : ObservableObject
{
    private readonly ProjectTableViewModel _table;
    private readonly TableCell _cell;
    private readonly Action _close;
    private readonly IReadOnlyList<LoginRow> _all;

    internal LoginPickerViewModel(ProjectTableViewModel table, TableCell cell, Action close)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(close);

        _table = table;
        _cell = cell;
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
        _table.UseLogin(_cell, login);
    }
}
