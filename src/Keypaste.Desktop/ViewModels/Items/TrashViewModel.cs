using System.Collections.ObjectModel;
using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// The Trash screen: what deleting put in the vault's recycle bin, the way back out, and the
/// second deliberate act that erases what is chosen or all of it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Simpler than the history pane, because an identity does not go stale.</b>
/// <see cref="EntryHistoryViewModel"/> re-reads and checks a revision still sits at the index its
/// row was built from; a <see cref="RecycledEntryId"/> names one entry for as
/// long as that entry is in the bin, so a row whose entry has gone is answered by
/// <see cref="RestoreOutcome.NothingMatched"/> rather than by acting on the wrong one.
/// </para>
/// <para>
/// <b>Nothing here survives a lock</b>, by the shell's rule rather than by one of its own:
/// <see cref="ShellViewModel"/> disposes its content on every navigation and on every lock, and
/// <see cref="Dispose"/> empties the list, the selection, the confirmations, the offer and the outcome line.
/// The properties keep answering afterwards, because a getter that throws after a lock cannot be
/// told apart from a screen that held nothing, which is what <c>SecretHygieneTests</c> refuses.
/// </para>
/// </remarks>
internal sealed partial class TrashViewModel : ObservableObject, IDisposable
{
    internal const string RecycledNote =
        "Deleted items wait here until you delete them forever, and KeePassXC shows them as its Recycle Bin.";

    internal const string NoBinNote =
        "This vault's Trash is switched off in KeePassXC, so deleting removes an item and "
        + "its history for good. Nothing can arrive here until that setting is turned back on.";

    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;

    private TrashRow? _selected;
    private IReadOnlyList<TrashRow> _asked = [];
    private bool _sorting;

    /// <summary>The rows selected in the list, which Restore and Delete forever take together when there are several.</summary>
    internal ObservableCollection<object> SelectedRows { get; } = [];

    internal TrashViewModel(AppVaultSession session, ClipboardCountdown clipboard, TableState? table = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);

        _session = session;
        _clipboard = clipboard;
        Table = table ?? TableStates.NewTrash();
        Table.OrderChanged += OnOrderChanged;

        RestoreCommand = new AsyncRelayCommand(RestoreAsync, () => _selected is not null && !IsConfirming);
        SelectedRows.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasSeveralSelected));
            OnPropertyChanged(nameof(ShowsItem));
            OnPropertyChanged(nameof(SeveralSelected));

            // A confirmation is armed for the rows it listed, as in Selected.
            if (!_sorting)
            {
                OpenItem();
                IsConfirmingPurge = false;
            }
        };
        PurgeCommand = new RelayCommand(AskPurge, () => _selected is not null && !IsConfirming);
        ConfirmPurgeCommand = new AsyncRelayCommand(PurgeAsync, () => IsConfirmingPurge);
        CancelPurgeCommand = new RelayCommand(() => IsConfirmingPurge = false, () => IsConfirmingPurge);
        EmptyCommand = new RelayCommand(() => IsConfirmingEmpty = true, () => Rows.Count > 0 && !IsConfirming);
        ConfirmEmptyCommand = new AsyncRelayCommand(EmptyAsync, () => IsConfirmingEmpty);
        CancelEmptyCommand = new RelayCommand(() => IsConfirmingEmpty = false, () => IsConfirmingEmpty);

        Load();
    }

    /// <summary>How the list is sorted and sized.</summary>
    internal TableState Table { get; }

    /// <summary>What is in the bin, most recently deleted first until another order is chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(EmptyPrompt), nameof(OffersChoice), nameof(CountText))]
    [NotifyCanExecuteChangedFor(nameof(EmptyCommand))]
    internal partial IReadOnlyList<TrashRow> Rows { get; private set; } = [];

    /// <summary>The row a restore or a permanent deletion would act on, or null.</summary>
    internal TrashRow? Selected
    {
        get => _selected;
        set
        {
            if (_sorting)
            {
                return;
            }

            // A confirmation is armed for one row; moving the selection while it shows would leave its button pointing at another entry.
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(ShowsItem));
                OnPropertyChanged(nameof(OffersChoice));
                OnPropertyChanged(nameof(DetailTitle));
                OnPropertyChanged(nameof(IsMachineTitle));
                OpenItem();
                RestoreCommand.NotifyCanExecuteChanged();
                PurgeCommand.NotifyCanExecuteChanged();
                IsConfirmingPurge = false;
            }
        }
    }

    /// <summary>The chosen row's item, open to read, or null while none or several are chosen.</summary>
    [ObservableProperty]
    internal partial RecycledItemViewModel? Item { get; private set; }

    private void OpenItem()
    {
        var row = HasSeveralSelected ? null : _selected;

        if (row is not null && Item?.Row == row)
        {
            return;
        }

        var closed = Item;
        Item = row is null ? null : RecycledItemViewModel.Open(_session, _clipboard, row);
        closed?.Dispose();
    }

    /// <summary>How many items the bin holds, beside the list's title.</summary>
    internal string CountText => Rows.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Whether there is nothing to recover.</summary>
    internal bool IsEmpty => Rows.Count == 0;

    /// <summary>Whether the bin holds entries but none is picked, so Restore and Delete wait on one.</summary>
    internal bool HasSelection => _selected is not null;

    /// <summary>Whether the detail invites a choice: something is in the bin and nothing is picked.</summary>
    internal bool OffersChoice => !IsEmpty && !HasSelection;

#pragma warning disable CA1822
    internal string ListTitle => Strings.Trash;
#pragma warning restore CA1822

    /// <summary>Whether more than one row is picked, which Restore and Delete forever take together.</summary>
    internal bool HasSeveralSelected => SelectedRows.Count > 1;

    /// <summary>Whether the detail shows one item: exactly one row is picked.</summary>
    internal bool ShowsItem => HasSelection && !HasSeveralSelected;

    /// <summary>What the detail says in an item's place while several are picked: how many.</summary>
    internal string SeveralSelected => UseText.ItemsSelected(SelectedRows.Count);

    /// <summary>What the detail is headed with: the picked row's name.</summary>
    internal string DetailTitle => _selected?.DisplayTitle ?? string.Empty;

    /// <summary>Whether <see cref="DetailTitle"/> is a machine name, drawn in the monospace as the item pane draws it.</summary>
    internal bool IsMachineTitle => EntryRow.IsMachineTitle(DetailTitle);

    /// <summary>The list's sorts: each of its columns, and which way the one in force runs.</summary>
    internal IReadOnlyList<SortChoice> SortChoices => [.. Table.SortChoices.Select(choice => choice with { Command = SortByCommand })];

    internal string SortName => SortChoices.FirstOrDefault(choice => choice.IsChosen) is { } current
        ? $"{Strings.SortThisList}, {current.Spoken}"
        : Strings.SortThisList;

    /// <summary>A sort's choice from the list's header: its column, and again to reverse.</summary>
    [RelayCommand]
    private void SortBy(string column) => Table.Press(column);

    /// <summary>The way back from the detail that stands in a narrow list's place.</summary>
    [RelayCommand]
    private void CloseDetail()
    {
        SelectedRows.Clear();
        Selected = null;
    }

    /// <summary>Whether this vault recycles a deleted entry at all.</summary>
    internal bool RecyclesDeletedEntries => _session.Read(vault => vault.RecyclesDeletedEntries, false);

    /// <summary>What the screen says about this vault's bin, above the list.</summary>
    internal string Note => RecyclesDeletedEntries ? RecycledNote : NoBinNote;

    /// <summary>What the screen says when the bin holds nothing.</summary>
    internal string EmptyNote => RecyclesDeletedEntries
        ? Resources.Strings.TrashIsEmpty
        : "Nothing can be recovered from this vault.";

    /// <summary>Whether the permanent deletion is waiting to be confirmed.</summary>
    /// <remarks>
    /// The second of the two deliberate acts, and with <see cref="IsConfirmingEmpty"/> where
    /// <c>KpDanger</c> appears on this screen: a restore is ordinary, and erasing a value is not.
    /// </remarks>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand), nameof(PurgeCommand), nameof(ConfirmPurgeCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelPurgeCommand), nameof(EmptyCommand))]
    [NotifyPropertyChangedFor(nameof(IsConfirming), nameof(PurgePrompt), nameof(ConfirmTitle), nameof(ConfirmStatement), nameof(ConfirmRows), nameof(ConfirmMore), nameof(LeavesLookAlike), nameof(ConfirmAction), nameof(ConfirmCommand), nameof(CancelConfirmCommand))]
    internal partial bool IsConfirmingPurge { get; private set; }

    // The items a closed question listed are no one's to erase.
    partial void OnIsConfirmingPurgeChanged(bool value)
    {
        if (!value)
        {
            _asked = [];
            LeavesLookAlike = false;
        }
    }

    /// <summary>What the delete-for-good confirmation asks: DESIGN's confirmation form titles the action.</summary>
    internal string PurgePrompt => _asked switch
    {
        [] => string.Empty,
        [var row] => $"Delete {row.DisplayTitle} forever?",
        var several => UseText.DeleteItemsForeverQuestion(several.Count),
    };

    /// <summary>Holds the chosen rows the question lists, in the list's order, so its answer erases those and no others.</summary>
    private void AskPurge()
    {
        _asked = HasSeveralSelected ? [.. Rows.Where(SelectedRows.Contains)] : _selected is { } row ? [row] : [];
        LeavesLookAlike = StaysLookingLike([.. _asked.Select(asked => asked.Id)]);
        IsConfirmingPurge = _asked.Count > 0;
    }

    /// <summary>Whether the bin, read again since a terminal may have added to it, keeps an item that reads the same as one that goes.</summary>
    private bool StaysLookingLike(HashSet<RecycledEntryId> going)
    {
        using var read = _session.Read();
        var held = read.Vault is { } vault ? TrashRow.Of(vault.ReadRecycled(), _session.Clock.GetUtcNow()) : [];

        return held.Any(stays => !going.Contains(stays.Id) && held.Any(goes => going.Contains(goes.Id) && goes.LooksLike(stays)));
    }

    /// <summary>Whether emptying the whole bin is waiting to be confirmed.</summary>
    /// <remarks>The same second act as <see cref="IsConfirmingPurge"/>, for every row at once.</remarks>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand), nameof(PurgeCommand), nameof(EmptyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmEmptyCommand), nameof(CancelEmptyCommand))]
    [NotifyPropertyChangedFor(nameof(IsConfirming), nameof(ConfirmTitle), nameof(ConfirmStatement), nameof(ConfirmRows), nameof(ConfirmMore), nameof(LeavesLookAlike), nameof(ConfirmAction), nameof(ConfirmCommand), nameof(CancelConfirmCommand))]
    internal partial bool IsConfirmingEmpty { get; private set; }

    /// <summary>What that confirmation asks, naming how many items go.</summary>
    internal string EmptyPrompt => Rows.Count switch
    {
        0 => string.Empty,
        var count => UseText.DeleteItemsForeverQuestion(count),
    };

    /// <summary>Whether either deletion waits on DESIGN's confirmation form, drawn as a sheet over the Trash.</summary>
    internal bool IsConfirming => IsConfirmingPurge || IsConfirmingEmpty;

    /// <summary>The form's title: the purge's or the emptying's question.</summary>
    internal string ConfirmTitle => IsConfirmingEmpty ? EmptyPrompt : PurgePrompt;

    /// <summary>The form's one boxed statement of exactly what goes.</summary>
    internal string ConfirmStatement => UseText.ErasedForever(
        ConfirmedRows.Count,
        EntryNameSanitizer.Sanitize(Path.GetFileNameWithoutExtension(_session.VaultPath) ?? string.Empty).Text);

    /// <summary>Up to three of the items that go, by name, what tells one from another of its name, and age, as DESIGN's confirmation form lists them.</summary>
    internal IReadOnlyList<TrashRow> ConfirmRows => [.. ConfirmedRows.Take(3)];

    /// <summary>"and 4 more" past the three items, or null.</summary>
    internal string? ConfirmMore => ConfirmedRows.Count > 3 ? $"and {UseText.Count(ConfirmedRows.Count - 3)} more" : null;

    /// <summary>Whether an item that stays in Trash reads the same as one the question erases.</summary>
    internal bool LeavesLookAlike { get; private set; }

    /// <summary>The action button, named for the action.</summary>
    internal string ConfirmAction => UseText.DeleteItemsForever(ConfirmedRows.Count);

    private IReadOnlyList<TrashRow> ConfirmedRows => IsConfirmingEmpty ? Rows : _asked;

    /// <summary>The form's action: the emptying's while it asks, else the purge's.</summary>
    internal ICommand ConfirmCommand => IsConfirmingEmpty ? ConfirmEmptyCommand : ConfirmPurgeCommand;

    /// <summary>The form's Cancel, its default.</summary>
    internal ICommand CancelConfirmCommand => IsConfirmingEmpty ? CancelEmptyCommand : CancelPurgeCommand;

    /// <summary>What the last action did, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    internal partial string? Notice { get; private set; }

    internal bool HasNotice => Notice is not null;

    /// <summary>A calm sentence when something did not work, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    internal partial string? Error { get; private set; }

    internal bool HasError => Error is not null;

    [RelayCommand]
    private void DismissError() => Error = null;

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    /// <summary>Puts the selected entry back where it was deleted from.</summary>
    internal AsyncRelayCommand RestoreCommand { get; }

    /// <summary>Puts every selected entry back in one save; one that cannot go back stays in the bin and is named.</summary>
    private async Task RestoreSeveralAsync(IReadOnlyList<TrashRow> rows)
    {
        var write = await _session.WriteAsync(
            vault => rows.ToLookup(row => vault.RestoreRecycled(row.Id)),
            restored => restored.Contains(RestoreOutcome.Restored) || restored.Contains(RestoreOutcome.RestoredToRoot),
            DroppedEdit.Of(_session.Identity, UseText.Items(rows.Count))).ConfigureAwait(true);

        if (write.Problem("restore these again") is { } problem)
        {
            Report(null, problem);
            return;
        }

        List<TrashRow> back = [];
        List<TrashRow> withoutFolder = [];
        List<TrashRow> left = [];

        foreach (var restored in write.Value ?? Enumerable.Empty<IGrouping<RestoreOutcome, TrashRow>>())
        {
            (restored.Key switch { RestoreOutcome.Restored => back, RestoreOutcome.RestoredToRoot => withoutFolder, _ => left }).AddRange(restored);
        }

        List<string> said = [];

        if (back.Count > 0)
        {
            said.Add(UseText.ItemsAreBack(back.Count));
        }

        if (withoutFolder.Count > 0)
        {
            said.Add(UseText.RestoredWithoutFolder([.. withoutFolder.Select(row => row.DisplayName)]));
        }

        Report(
            said.Count == 0 ? null : string.Join(' ', said),
            left.Count == 0 ? null : $"Not restored: {string.Join(", ", left.Select(row => row.DisplayName))}. Restore each one alone to see why.");
        SelectedRows.Clear();
        Load();
    }

    /// <summary>Asks for confirmation. It deletes nothing.</summary>
    internal RelayCommand PurgeCommand { get; }

    /// <summary>Erases the entries the question listed, having been confirmed.</summary>
    internal AsyncRelayCommand ConfirmPurgeCommand { get; }

    internal RelayCommand CancelPurgeCommand { get; }

    /// <summary>Asks for confirmation to empty the whole bin. It deletes nothing.</summary>
    internal RelayCommand EmptyCommand { get; }

    /// <summary>Erases everything in the bin, having been confirmed.</summary>
    internal AsyncRelayCommand ConfirmEmptyCommand { get; }

    internal RelayCommand CancelEmptyCommand { get; }

    /// <summary>Whether either permanent deletion is waiting to be confirmed, which holds every other action.</summary>

    /// <summary>Reads the bin again, keeping the selection if its entry is still in there.</summary>
    internal void Load()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Rows = [];
            Selected = null;
            return;
        }

        var wanted = _selected?.Id;

        Rows = [.. Arranged(TrashRow.Of(vault.ReadRecycled(), _session.Clock.GetUtcNow()))];

        Selected = wanted is { } id ? Rows.FirstOrDefault(row => row.Id == id) : null;

        OnPropertyChanged(nameof(RecyclesDeletedEntries));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(EmptyNote));
    }

    private IEnumerable<TrashRow> Arranged(IEnumerable<TrashRow> rows) => TableSorting.Sorted(
        rows,
        Table.Order,
        static (row, column) => column switch
        {
            TableStates.Title => new SortValue(row.DisplayTitle),
            TableStates.DeletedFrom => new SortValue(row.Where),
            _ => SortValue.At(row.DeletedUtc.Ticks),
        },
        static (left, right) =>
        {
            var compared = right.DeletedUtc.CompareTo(left.DeletedUtc);
            return compared != 0 ? compared : string.CompareOrdinal(left.Title, right.Title);
        });

    /// <summary>A sort moves rows and nothing else: the list lets go of its selection as its rows change, and takes it back, so a confirmation armed for a row stays armed for it.</summary>
    private void OnOrderChanged()
    {
        var chosen = SelectedRows.ToList();

        _sorting = true;
        Rows = [.. Arranged(Rows)];
        SelectedRows.Clear();
        chosen.ForEach(SelectedRows.Add);
        _sorting = false;

        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(SortChoices));
        OnPropertyChanged(nameof(SortName));
    }

    /// <summary>Nothing read out of the vault outlives this.</summary>
    public void Dispose()
    {
        Table.OrderChanged -= OnOrderChanged;
        Rows = [];
        SelectedRows.Clear();
        Selected = null;
        IsConfirmingPurge = false;
        IsConfirmingEmpty = false;
        Notice = null;
        Error = null;
    }

    private async Task RestoreAsync()
    {
        if (SelectedRows.Count > 1)
        {
            await RestoreSeveralAsync([.. SelectedRows.OfType<TrashRow>()]).ConfigureAwait(true);
            return;
        }

        if (_selected is not { } row)
        {
            return;
        }

        var write = await _session.WriteAsync(
            vault => vault.RestoreRecycled(row.Id),
            outcome => outcome is RestoreOutcome.Restored or RestoreOutcome.RestoredToRoot,
            DroppedEdit.Of(_session.Identity, row.DisplayTitle)).ConfigureAwait(true);

        if (write.Problem("restore this again") is { } problem)
        {
            Report(null, problem);
            return;
        }

        switch (write.Value)
        {
            case RestoreOutcome.Restored:
                Report($"{row.DisplayNameBesideFolder} is back in {row.Where}.", null);
                break;

            case RestoreOutcome.RestoredToRoot:
                Report(UseText.RestoredWithoutFolder([row.DisplayName]), null);
                break;

            case RestoreOutcome.DestinationOccupied:
                Report(null, $"Something else is called {row.DisplayTitle} in {row.Where} now, so this cannot go back under its own name. Rename or delete that one first.");
                break;

            default:
                Report(null, $"{row.DisplayName} is not in the Trash any more. Check the list.");
                break;
        }

        Load();
    }

    private async Task PurgeAsync()
    {
        var asked = _asked;
        var write = await _session.WriteAsync(
            vault => asked.ToLookup(row => vault.PurgeRecycled(row.Id)),
            erased => erased.Contains(true),
            DroppedEdit.Of(_session.Identity, asked is [var only] ? only.DisplayTitle : UseText.Items(asked.Count))).ConfigureAwait(true);

        if (write.Problem(asked.Count == 1 ? "delete this forever again" : "delete these forever again") is { } problem)
        {
            Report(null, problem);
            return;
        }

        List<TrashRow> gone = [.. write.Value![true]];
        List<TrashRow> absent = [.. write.Value[false]];

        Report(
            gone switch
            {
                [] => null,
                [var row] => $"{row.DisplayName} and its history are gone.",
                _ => UseText.ItemsGoneForever(gone.Count),
            },
            absent switch
            {
                [] => null,
                [var row] => $"{row.DisplayName} is not in the Trash any more. Check the list.",
                _ => $"{UseText.Items(absent.Count)} are not in the Trash any more. Check the list.",
            });

        IsConfirmingPurge = false;
        SelectedRows.Clear();
        Load();
    }

    /// <summary>Erases everything in the bin, having been confirmed with how many items go.</summary>
    /// <remarks>
    /// Only the items the confirmation counted: one a terminal's <c>keypaste rm</c> recycled through this app since the
    /// list was read was never agreed to, so the bin is emptied only while it holds exactly the rows shown.
    /// </remarks>
    private async Task EmptyAsync()
    {
        var shown = Rows.Select(row => row.Id).ToHashSet();
        var write = await _session.WriteAsync(
            vault => shown.SetEquals(vault.ReadRecycled().Select(recycled => recycled.Id)) ? vault.EmptyRecycleBin() : (int?)null,
            removed => removed > 0,
            DroppedEdit.Of(_session.Identity, Resources.Strings.Trash)).ConfigureAwait(true);

        if (write.Problem("empty the Trash again") is { } problem)
        {
            Report(null, problem);
            return;
        }

        switch (write.Value)
        {
            case null:
                Report(null, "The Trash changed after you asked, so nothing was deleted. Check what is in it and empty it again.");
                break;

            case int removed:
                Report(UseText.TrashEmptied(removed), null);
                break;
        }

        IsConfirmingEmpty = false;
        Load();
    }

    private void Report(string? notice, string? error)
    {
        Notice = notice;
        Error = error;
    }
}
