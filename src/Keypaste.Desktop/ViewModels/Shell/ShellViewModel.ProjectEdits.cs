using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.ViewModels.Shell;

// Unsaved changes in a project's table: asked about before the person leaves them, and named after a lock that didn't ask.
internal sealed partial class ShellViewModel
{
    private Func<Task<bool>>? _saveDraft;

    /// <summary>The open project's table while something in it isn't saved, with what is being typed counted in.</summary>
    private ProjectTableViewModel? UnsavedTable
    {
        get
        {
            var table = (Content as EnvSetsViewModel)?.OpenProject?.Table;
            table?.EndEdit();
            return table is { HoldsWork: true } ? table : null;
        }
    }

    /// <summary>Whether the question over the window can be answered with Save.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OnlyDiscards))]
    internal partial bool OffersSave { get; private set; }

    internal bool OnlyDiscards => !OffersSave;

    /// <summary>Asks whether to save the table's changes before <paramref name="then"/>, which a lock or a quit does to them.</summary>
    /// <returns>Whether it asks, so <paramref name="then"/> waits for the answer.</returns>
    internal bool AsksBeforeDroppingTable(Action then, Action? stayed = null)
    {
        if (UnsavedTable is not { } table)
        {
            return false;
        }

        if (_disposed || HasDiscardPrompt)
        {
            stayed?.Invoke();
            return true;
        }

        // Discard can't take back what is being written, so leaving waits for the save and asks only about what it left.
        if (table.IsSaving)
        {
            Forget(LeaveAfterAsync(table.SaveAllAsync()));
            return true;
        }

        _saveDraft = async () =>
        {
            if (!await table.SaveAllAsync().ConfigureAwait(true))
            {
                return false;
            }

            then();
            return true;
        };
        _discard = () =>
        {
            table.DropChanges();
            then();
        };
        _keep = stayed;
        OffersSave = true;
        DiscardPrompt = table.LeaveQuestion;
        return true;

        async Task LeaveAfterAsync(Task<bool> saving)
        {
            if (await saving.ConfigureAwait(true) || !AsksBeforeDroppingTable(then, stayed))
            {
                then();
            }
        }
    }

    [RelayCommand]
    private async Task SaveDraftAsync()
    {
        var (save, keep) = (_saveDraft, _keep);
        CloseDiscardPrompt();

        if (save is not null && !await save().ConfigureAwait(true))
        {
            keep?.Invoke();
        }
    }

    private ProjectTableViewModel? HandOverTable() =>
        (Content as EnvSetsViewModel)?.OpenProject is { IsLockedOut: false, Table.HoldsWork: true } project ? project.HandOverTable() : null;

    /// <summary>Opens the project of a table the shell before this one let go of, or names what is lost where its vault has locked too.</summary>
    private void TakeOver(ProjectTableViewModel table)
    {
        ShowProject(table.Project, SectionOf(table.Session), table);

        if (ReferenceEquals((Content as EnvSetsViewModel)?.OpenProject?.Table, table))
        {
            return;
        }

        if (table is { HoldsUnwritten: true, DroppedEdit: { } lost })
        {
            Keep(lost);
            ShowDroppedEdits();
        }

        table.Dispose();
    }

    /// <summary>Changes the lock of the table's own vault loses, or null.</summary>
    private DroppedEdit? TableDroppedByLock => (Content as EnvSetsViewModel)?.OpenProject is { IsLockedOut: true, Table: { HoldsUnwritten: true } table } ? table.DroppedEdit : null;
}
