using Keypaste.Core.Approval;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>
/// Settings › This vault: the person's own runs this computer lets through unasked, each with Remove, and whether every run asks instead.
/// </summary>
internal sealed partial class OwnRunsViewModel : ObservableObject
{
    private readonly AppVaultSession _session;

    internal OwnRunsViewModel(AppVaultSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        _session = session;
        AskRemoveCommand = new RelayCommand<OwnRunItem>(row => row?.IsConfirmingRemove = true, row => row is not null);
        CancelRemoveCommand = new RelayCommand<OwnRunItem>(row => row?.IsConfirmingRemove = false, row => row is not null);
        RemoveCommand = new AsyncRelayCommand<OwnRunItem>(RemoveAsync, row => row is not null);
        AskEveryRunCommand = new AsyncRelayCommand(() => ChangeAsync(folders => folders.TrySetAsksEveryRun(!AsksEveryRun, out var why) ? null : why, Strings.EveryRunAsksNotChanged));
        Refresh();
    }

    /// <summary>Asks in the row before removing its Yes.</summary>
    internal RelayCommand<OwnRunItem> AskRemoveCommand { get; }

    internal RelayCommand<OwnRunItem> CancelRemoveCommand { get; }

    /// <summary>Removes one Yes, having been confirmed, so the next run like it asks.</summary>
    internal AsyncRelayCommand<OwnRunItem> RemoveCommand { get; }

    /// <summary>Turns asking at every run on, which forgets every Yes, or off.</summary>
    internal AsyncRelayCommand AskEveryRunCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    internal partial IReadOnlyList<OwnRunItem> Rows { get; private set; } = [];

    internal bool HasRows => Rows.Count > 0;

    [ObservableProperty]
    internal partial bool AsksEveryRun { get; private set; }

    /// <summary>Whether the vault's folder decisions can be read here.</summary>
    [ObservableProperty]
    internal partial bool IsAvailable { get; private set; }

    /// <summary>Where a change that failed is said: the window's floating notice.</summary>
    internal Action<string, ToastTone>? Toast { get; init; }

    /// <summary>Reads what this computer holds again, since a run asked in a card adds to it.</summary>
    internal void Refresh()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault || _session.FoldersOf(vault) is not { } folders)
        {
            (IsAvailable, AsksEveryRun, Rows) = (false, false, []);
            return;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AsksEveryRun = folders.AsksEveryRun();
        Rows = [.. folders.Runs()
            .Select(run => new OwnRunItem(run, ProjectRecords.FindById(vault, run.ProjectId)?.Name ?? run.ProjectId, FolderAllowPrompt.ShownFolder(run.Folder, home)))
            .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.Summary, StringComparer.CurrentCultureIgnoreCase)];
        IsAvailable = true;
    }

    private Task RemoveAsync(OwnRunItem? row) =>
        row is null ? Task.CompletedTask
            : ChangeAsync(folders => folders.TryForgetRuns(held => held == row.Run, out var why) ? null : why, $"Runs of {row.Name} are still allowed");

    private async Task ChangeAsync(Func<FolderAllowances, string?> change, string failed)
    {
        if (_session.Lifetime is not { } lifetime)
        {
            return;
        }

        var problem = await _session.WritingAsync(() => _session.FoldersFor(lifetime) is { } folders ? change(folders) : Strings.FolderLinkChanged).ConfigureAwait(true);

        if (!lifetime.IsLive)
        {
            return;
        }

        if (problem is not null)
        {
            Toast?.Invoke($"{failed}: {problem.TrimEnd('.')}.", ToastTone.Warning);
        }

        Refresh();
        OnPropertyChanged(nameof(AsksEveryRun));
    }
}
