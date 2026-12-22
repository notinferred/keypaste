using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Settings;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A folder choice and its own terminal setting. The setup box uses the same switch before the first save.</summary>
internal sealed partial class AllowedFolderRow : ObservableObject
{
    private readonly Func<bool, Task<bool>> _change;
    private readonly Func<bool> _needsLink;

    internal AllowedFolderRow(string folder, bool automatic, Action remove, Func<bool, Task<bool>> change, Func<bool> needsLink)
    {
        Folder = folder;
        AutomaticLoading = automatic;
        RemoveCommand = new RelayCommand(remove);
        _change = change;
        _needsLink = needsLink;
    }

    internal string Folder { get; }

    internal string Shown => ProjectFolderViewModel.ShownPath(Folder);

    internal string SwitchName => UseText.LoadAutomaticallyIn(Shown);

    internal RelayCommand RemoveCommand { get; }

    [ObservableProperty]
    internal partial bool AutomaticLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstructions))]
    internal partial string? Instructions { get; private set; }

    internal bool HasInstructions => Instructions is not null;

    [RelayCommand]
    private async Task ToggleLoadingAsync()
    {
        var enabled = !AutomaticLoading;

        if (!await _change(enabled).ConfigureAwait(true))
        {
            OnPropertyChanged(nameof(AutomaticLoading));
            return;
        }

        AutomaticLoading = enabled;
        ShowInstructions();
    }

    internal void ShowInstructions() => Instructions = AutomaticLoading ? Setup() : null;

    private string Setup()
    {
        if (_needsLink())
        {
            return Strings.HookNeedsSettingsLink;
        }

        var shell = ShellHookLine.Current(Environment.GetEnvironmentVariable("SHELL"), OperatingSystem.IsWindows());
        return $"{UseText.ShellHookNote(ShellHookLine.File(shell))}\n{ShellHookLine.For(shell)}";
    }
}
