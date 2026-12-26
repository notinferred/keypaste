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

    /// <summary>What wasn't saved in an open project of a vault still unlocked.</summary>
    /// <param name="Session">The project's vault.</param>
    /// <param name="Changes">What wasn't saved.</param>
    /// <param name="Saving">The save writing them, which answers whether it landed, or null.</param>
    /// <param name="About">What the notice names where no table can take them.</param>
    internal sealed record HandedTable(AppVaultSession Session, TableChanges Changes, Task<bool>? Saving, DroppedEdit? About);

    private HandedTable? HandOverTable()
    {
        if ((Content as EnvSetsViewModel)?.OpenProject is not { IsLockedOut: false, Table: var table })
        {
            return null;
        }

        var saving = table.SaveUnderWay;
        return table.HandOver() is { } changes ? new HandedTable(_itemsVault.Session, changes, saving, table.DroppedEdit) : null;
    }

    /// <summary>Opens the project again with its changes unsaved as they were, or as saved once a save under way has written them.</summary>
    private async Task TakeOverAsync(HandedTable handed)
    {
        var changes = handed.Changes;
        ShowProject(changes.Project, SectionOf(handed.Session));

        if (handed.Saving is { } saving && await saving.ConfigureAwait(true))
        {
            changes.Clear();
            ShowChangeInView();
            return;
        }

        if (!_disposed && ReferenceEquals(_itemsVault.Session, handed.Session)
            && (Content as EnvSetsViewModel)?.OpenProject is { IsLockedOut: false, Table: { HoldsWork: false } table } && table.Project == changes.Project)
        {
            table.TakeBack(changes);
        }
        else
        {
            changes.Clear();

            if (handed.About is { } about)
            {
                Keep(about);
            }

            if (!_disposed)
            {
                ShowDroppedEdits();
            }
        }
    }

    /// <summary>Changes the lock of the table's own vault loses, or null.</summary>
    private DroppedEdit? TableDroppedByLock => (Content as EnvSetsViewModel)?.OpenProject is { IsLockedOut: true, Table: { HoldsUnwritten: true } table } ? table.DroppedEdit : null;
}
