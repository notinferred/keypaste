using Keypaste.Desktop.Clipboard;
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

    /// <summary>What leaves a project's table, which decides whether it waits for a save under way.</summary>
    internal enum TableLeave
    {
        /// <summary>Another place in the window, which waits for the save.</summary>
        Elsewhere,

        /// <summary>A lock, which waits for none: a change being written still lands, and the notice after the unlock names one that didn't.</summary>
        Lock,

        /// <summary>A quit that asks about none under way, as a logout, which gives it a moment itself.</summary>
        Quit,

        /// <summary>The person's quit once it waited long enough, which asks about a save that still hasn't ended.</summary>
        QuitAfterWait,
    }

    /// <summary>Asks whether to save the table's changes before <paramref name="then"/>, which a lock or a quit does to them.</summary>
    /// <param name="then">What leaves.</param>
    /// <param name="stayed">Told when the person stays.</param>
    /// <param name="leave">What kind of leaving it is.</param>
    /// <returns>Whether it asks, so <paramref name="then"/> waits for the answer.</returns>
    internal bool AsksBeforeDroppingTable(Action then, Action? stayed = null, TableLeave leave = TableLeave.Elsewhere)
    {
        if (UnsavedTable is not { } table
            || (table.IsSaving && (leave == TableLeave.Lock || (leave == TableLeave.Quit && !table.HoldsUnwritten))))
        {
            return false;
        }

        if (_disposed || HasDiscardPrompt)
        {
            stayed?.Invoke();
            return true;
        }

        if (table.IsSaving && leave != TableLeave.Elsewhere)
        {
            AskAboutSave();
            return true;
        }

        // Discard can't take back what is being written, so leaving waits for the save and asks only about what it left.
        if (table.IsSaving)
        {
            Forget(LeaveAfterAsync(table.WriteEnded));
            return true;
        }

        _saveDraft = async () =>
        {
            var saving = table.SaveAllAsync();

            // A lock or a quit goes on once the changes are in the file, before the table has read them again.
            if (leave != TableLeave.Elsewhere && !await EndsInTimeAsync(table.IsSaving ? Task.WhenAny(saving, table.WriteEnded) : saving).ConfigureAwait(true))
            {
                if (leave == TableLeave.Lock)
                {
                    then();
                }
                else
                {
                    AskAboutSave();
                }

                return true;
            }

            if (leave != TableLeave.Elsewhere && !saving.IsCompleted ? table.HoldsWork : !await saving.ConfigureAwait(true))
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

        void AskAboutSave() => AskDiscard(Resources.UseText.YourChangesTo(table.DisplayName), then, stayed);

        // The clipboard is given back meanwhile, so a quit never adds its wait to this one.
        async Task<bool> EndsInTimeAsync(Task saving)
        {
            if (leave != TableLeave.Lock)
            {
                Clipboard.BeginQuit();
            }

            await saving.WaitAsync(ClipboardCountdown.QuitWaits, _clock).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            return saving.IsCompleted;
        }

        async Task LeaveAfterAsync(Task written)
        {
            await written.ConfigureAwait(true);

            if (!AsksBeforeDroppingTable(then, stayed))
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

    /// <summary>Changes the lock of the table's own vault loses, or null.</summary>
    private DroppedEdit? TableDroppedByLock => (Content as EnvSetsViewModel)?.OpenProject is { IsLockedOut: true, Table: { HoldsUnwritten: true } table } ? table.DroppedEdit : null;
}
