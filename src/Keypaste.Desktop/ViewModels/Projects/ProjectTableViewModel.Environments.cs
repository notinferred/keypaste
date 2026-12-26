using Keypaste.Core;
using Keypaste.Core.Projects;

namespace Keypaste.Desktop.ViewModels.Projects;

// The menu of environments: which have a column, and adding one.
internal sealed partial class ProjectTableViewModel
{
    /// <summary>What the project's screen adds to an environment's menu, such as copying it as a .env.</summary>
    internal Func<string, IReadOnlyList<TableMenuChoice>> EnvironmentMenu { get; init; } = _ => [];

    internal IReadOnlyList<EnvironmentToggle> Toggles =>
        [.. Environments.Select(environment => new EnvironmentToggle(
            EntryNameSanitizer.Sanitize(environment).Text,
            !IsColumnHidden(environment),
            new RelayCommand(() => ShowOnly(environment)),
            new RelayCommand(() => ToggleColumn(environment))))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersNewEnvironment))]
    internal partial bool IsNamingEnvironment { get; set; }

    partial void OnIsNamingEnvironmentChanged(bool value)
    {
        NewEnvironment = string.Empty;
        NewEnvironmentProblem = null;
    }

    internal bool OffersNewEnvironment => !IsNamingEnvironment;

    [ObservableProperty]
    internal partial string NewEnvironment { get; set; } = string.Empty;

    partial void OnNewEnvironmentChanged(string value) => NewEnvironmentProblem = null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewEnvironmentProblem))]
    internal partial string? NewEnvironmentProblem { get; private set; }

    internal bool HasNewEnvironmentProblem => NewEnvironmentProblem is not null;

    [RelayCommand(CanExecute = nameof(VaultTakesChanges))]
    private void NameEnvironment() => IsNamingEnvironment = true;

    /// <summary>Adds the environment typed, or says what is wrong with its name.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private void ConfirmEnvironment()
    {
        if (NewEnvironment.Trim().Length == 0)
        {
            return;
        }

        if (AddEnvironment(NewEnvironment) is { } problem)
        {
            NewEnvironmentProblem = problem;
        }
        else
        {
            IsNamingEnvironment = false;
        }
    }

    internal IReadOnlyList<LoginChoice> LoginsFor(TableCell cell) => _session.Read(vault => LoginChoice.For(vault, Project, cell.Row.Name), []) ?? [];
}
