using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// The selected entry's KeePass history: what it held before, and the way back to one of them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Its own object rather than more properties on <see cref="EntryDetailViewModel"/>.</b> A
/// revision is addressed by an index that is only good for one reading, and every reveal, copy and
/// restore re-checks it; the pane addresses one current entry and has none of that to do.
/// </para>
/// <para>
/// <b>History is read when somebody asks for it, not when they select an entry.</b>
/// <see cref="Vault.ReadHistory"/> answers with every revision's fields, so each reading
/// materialises every superseded password as a string the runtime will not let anyone wipe
/// (THREATS.md T-18). Core's API has no narrower shape, so the cost is paid on the toggle and on
/// each reveal rather than on every click in the list.
/// </para>
/// <para>
/// <b>An index is only good for the reading that produced it.</b> Every use
/// re-reads and checks the reading still agrees about that position — the same count, time, title
/// and length — and refuses rather than acting on a number that now names a different revision.
/// </para>
/// </remarks>
internal sealed partial class EntryHistoryViewModel : ObservableObject, IDisposable
{
    private const string _stale =
        "This item changed since its history was read. The list has been refreshed — choose again.";

    private readonly AppVaultSession _session;
    private readonly EntryDetailViewModel _owner;
    private readonly Action<EntryName> _restored;

    private EntryRevisionRow? _selected;
    private bool _read;
    private int _countAtRead;

    internal EntryHistoryViewModel(
        AppVaultSession session,
        EntryDetailViewModel owner,
        Action<EntryName> restored)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(restored);

        _session = session;
        _owner = owner;
        _restored = restored;

        RestoreRowCommand = session.Changes.Command<EntryRevisionRow>(RestoreRowAsync);
        RestoreCommand = session.Changes.Command(() => RestoreAsync(_selected, confirmed: null), () => _selected is not null);
        ConfirmRestoreCommand = new AsyncRelayCommand(ConfirmRestoreAsync, () => Asking is not null);
        CancelRestoreCommand = new RelayCommand(() => Asking = null, () => Asking is not null);
    }

    /// <summary>The item as it is now, which each revision is compared with.</summary>
    internal EntryDetailViewModel Current => _owner;

    /// <summary>Whether the history section is showing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleLabel), nameof(ShowsEmptyNote))]
    internal partial bool IsOpen { get; private set; }

    /// <summary>What the toggle says.</summary>
    internal string ToggleLabel => IsOpen ? "Hide history" : "Show history";

    /// <summary>The revisions, newest first, in the order the vault answered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsEmptyNote), nameof(Heading), nameof(ShowsCurrent))]
    internal partial IReadOnlyList<EntryRevisionRow> Rows { get; private set; } = [];

    /// <summary>The history's label in the item pane, with how many versions there are, the current one counted.</summary>
    internal string Heading => _read ? UseText.HistoryHeading(Rows.Count + 1) : Resources.Strings.History;

    /// <summary>When the item became what it is now and what was changed, or null before a reading.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsCurrent))]
    internal partial VersionWords? CurrentVersion { get; private set; }

    /// <summary>Whether the current version stands over the earlier ones.</summary>
    internal bool ShowsCurrent => CurrentVersion is not null && Rows.Count > 0;

    /// <summary>A row's own Restore: chooses that revision, then restores it as Restore does, asking first where it changes the item's projects.</summary>
    internal AsyncRelayCommand<EntryRevisionRow> RestoreRowCommand { get; }

    private Task RestoreRowAsync(EntryRevisionRow? row)
    {
        if (row is null)
        {
            return Task.CompletedTask;
        }

        Selected = row;
        return RestoreAsync(row, confirmed: null);
    }

    /// <summary>The revision being compared with the current values, or null.</summary>
    internal EntryRevisionRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                RestoreCommand.NotifyCanExecuteChanged();
                Asking = null;
            }
        }
    }

    /// <summary>Whether a revision is being compared.</summary>
    internal bool HasSelection => _selected is not null;

    /// <summary>
    /// Whether a restore waits for the person to confirm what it does to the projects the item is in, because the
    /// revision's project tags differ from the item's and a restore puts them back.
    /// </summary>
    internal bool IsConfirmingRestore => Asking is not null;

    /// <summary>What the waiting restore does to the item's projects, in the sentences a tag change shows; names only, never a value.</summary>
    internal IReadOnlyList<string> RestoreLines => Asking?.Lines ?? [];

    /// <summary>
    /// Whether to say the entry has never been changed.
    /// </summary>
    /// <remarks>
    /// Only after a reading that succeeded. <see cref="Vault.ReadHistory"/> tells an entry with no
    /// history apart from an entry that is not there, and a refused reading must not read as
    /// "nothing here".
    /// </remarks>
    internal bool ShowsEmptyNote => IsOpen && _read && Rows.Count == 0;

    /// <summary>What the note says when the entry has no earlier values.</summary>
    internal string EmptyNote => KeepsNext
        ? $"No earlier values yet. When you change {_owner.DisplayTitle}, the value it replaces is kept here."
        : HistoryWords.WontKeepSentence;

    /// <summary>Whether the item's next change, a restore included, keeps the version it has now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyNote))]
    internal partial bool KeepsNext { get; private set; } = true;

    /// <summary>Which revision is revealed, named by its time. Never by its value.</summary>
    internal string RevealedWhen => Revealed?.When ?? string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RevealedWhen))]
    private partial EntryRevisionRow? Revealed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingRestore), nameof(RestoreLines))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRestoreCommand), nameof(CancelRestoreCommand))]
    private partial RestoreQuestion? Asking { get; set; }

    /// <summary>Makes the selected revision the entry's current values, first asking when that changes the item's projects.</summary>
    internal AsyncRelayCommand RestoreCommand { get; }

    /// <summary>Restores the revision the waiting question is about.</summary>
    internal AsyncRelayCommand ConfirmRestoreCommand { get; }

    /// <summary>Drops the waiting question, restoring nothing.</summary>
    internal RelayCommand CancelRestoreCommand { get; }

    /// <summary>Reads again if the section is open, and reads nothing if it is not.</summary>
    /// <remarks>
    /// What an edit elsewhere on the pane calls. Reading while the section is closed would put
    /// every superseded password of the entry in memory for a list nobody is looking at.
    /// </remarks>
    internal void Refresh()
    {
        if (IsOpen)
        {
            Load();
        }
    }

    /// <summary>Reads the entry's history again.</summary>
    internal void Load()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Forget();
            return;
        }

        IReadOnlyList<EntryRevision>? revisions;
        IReadOnlyList<ItemVersion>? versions;
        try
        {
            revisions = vault.ReadHistory(_owner.Name);
            versions = vault.ReadVersions(_owner.Name);
            KeepsNext = vault.KeepsNextRevision(_owner.Name);
        }
        catch (VaultException e)
        {
            Forget();
            _owner.Report(e.Message);
            return;
        }

        if (revisions is null || versions is null)
        {
            var gone = Gone();
            Forget();
            _owner.Report(gone);
            return;
        }

        var now = _owner.Now;
        Revealed = null;
        _countAtRead = revisions.Count;
        _read = true;
        Selected = null;
        var password = vault.Find(_owner.Name)?.Password;
        CurrentVersion = VersionWords.Of(versions[0], now);
        Rows = [.. revisions.Zip(versions.Skip(1), (revision, version) => new EntryRevisionRow(this, revision, VersionWords.Of(version, now), !string.Equals(revision.Fields.Password, password, StringComparison.Ordinal)))];
    }

    /// <summary>Hands a row its password, and takes it away from whichever row had it.</summary>
    internal string? Reveal(EntryRevisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        Revealed = row;
        return Read(row);
    }

    /// <summary>Notes that a row's value was hidden.</summary>
    internal void Conceal(EntryRevisionRow row)
    {
        if (ReferenceEquals(Revealed, row))
        {
            Revealed = null;
        }
    }

    internal Task CopyNotes(EntryRevisionRow row, string notes) =>
        _owner.CopyCountedAsync(() => _owner.Clipboard.CopyAsync(notes, $"Notes from {row.When}"));

    /// <summary>
    /// Copies a revision's password with the countdown every other secret copy uses.
    /// </summary>
    /// <remarks>
    /// Re-read and re-checked like a reveal, so a list read before an edit elsewhere cannot put a
    /// different revision's password on the clipboard. Its placeholders fill in from that revision's
    /// own fields, not the item's current ones, and only while the revision at its position
    /// still holds the password just read, checked under the lock the fields are read under, so an
    /// edit saved between the two reads copies nothing.
    /// </remarks>
    internal async Task Copy(EntryRevisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _owner.Report("That password could not be read. The vault may have locked: unlock it, then try again.");
            return;
        }

        if (Read(row) is not { Length: > 0 } stored)
        {
            _owner.Report(_stale);
            Refresh();
            return;
        }

        PlaceholderFill? fill;
        try
        {
            fill = vault.FillPlaceholders(_owner.Name, row.Index, stored);
        }
        catch (VaultException e)
        {
            _owner.Report(e.Message);
            return;
        }

        if (fill is null)
        {
            _owner.Report(_stale);
            Refresh();
            return;
        }

        if (_owner.Leaving(fill, $"The password from {row.When}", "copied") is { } password)
        {
            await _owner.CopyCountedAsync(() => _owner.Clipboard.CopyAsync(password, $"Password from {row.When}")).ConfigureAwait(true);
        }
    }

    /// <summary>Nothing read out of the vault outlives this.</summary>
    public void Dispose()
    {
        IsOpen = false;
        Forget();
    }

    /// <summary>Opens and closes the section.</summary>
    [RelayCommand]
    private void Toggle()
    {
        if (IsOpen)
        {
            IsOpen = false;
            Forget();
            return;
        }

        IsOpen = true;
        Load();
    }

    private async Task ConfirmRestoreAsync()
    {
        if (Asking is not { } asked)
        {
            return;
        }

        Asking = null;
        await RestoreAsync(asked.Row, asked).ConfigureAwait(true);
    }

    /// <summary>Restores a revision, or holds the question a change to the item's projects needs first.</summary>
    /// <param name="row">The revision.</param>
    /// <param name="confirmed">The question the person confirmed for it, or null when none was asked yet.</param>
    private async Task RestoreAsync(EntryRevisionRow? row, RestoreQuestion? confirmed)
    {
        if (row is null)
        {
            return;
        }

        // The revision's own title: restoring one from before a rename renames the entry back.
        var restored = new EntryName(_owner.GroupPath, row.Title) { Uuid = _owner.Name.Uuid };
        var owner = _owner.Name;
        ReplacedVersions? replaced = null;
        var write = await _session.WriteAsync(
            vault =>
            {
                replaced = ReplacedVersions.Of(vault, owner);
                return TryRestore(vault, owner, row, confirmed);
            },
            attempt => attempt.Outcome == RevisionRestore.Restored, DroppedEdit.Of(_session.Identity, owner)).ConfigureAwait(true);

        if (write.Problem("restore this again") is { } problem)
        {
            _owner.Report(problem);
            return;
        }

        if (write.Value.Outcome == RevisionRestore.Asks)
        {
            _owner.Report(null);
            Asking = write.Value.Question;
            return;
        }

        if (write.Value.Outcome == RevisionRestore.Stale)
        {
            _owner.Report(_stale);
            Refresh();
            return;
        }

        if (write.Value.Outcome == RevisionRestore.Gone)
        {
            var gone = Gone();
            Forget();
            _owner.Report(gone);
            return;
        }

        Revealed = null;
        Selected = null;
        _owner.Report(null);

        if (_session.HasLost(replaced))
        {
            _owner.TellHistoryLost();
        }

        // Last, because the screen answers a restored title by rebuilding this pane, which disposes
        // the object this call is running on.
        _restored(restored);
    }

    /// <summary>
    /// Restores the revision unless its project tags differ from the item's, which a restore puts back, and the person
    /// has not confirmed what that does with the item carrying the tags it carries now.
    /// </summary>
    private RestoreAttempt TryRestore(Vault vault, EntryName name, EntryRevisionRow row, RestoreQuestion? confirmed)
    {
        try
        {
            if (vault.ReadHistory(name) is not { } fresh || vault.Tags(name) is not { } held)
            {
                return new RestoreAttempt(RevisionRestore.Gone);
            }

            if (!Agrees(fresh, row))
            {
                return new RestoreAttempt(RevisionRestore.Stale);
            }

            if (confirmed is null || !confirmed.Held.SequenceEqual(held, StringComparer.Ordinal))
            {
                var changes = ProjectTagChange.Restoring(vault, name, fresh[row.Index]);

                if (changes.Count > 0)
                {
                    return new RestoreAttempt(RevisionRestore.Asks, new RestoreQuestion(row, held, [.. changes.SelectMany(change => change.Describe())]));
                }
            }

            return new RestoreAttempt(vault.RestoreRevision(name, row.Index) ? RevisionRestore.Restored : RevisionRestore.Gone);
        }
        catch (ArgumentOutOfRangeException)
        {
            return new RestoreAttempt(RevisionRestore.Stale);
        }
    }

    /// <summary>Reads one revision's password out of the open vault, for a reveal.</summary>
    private string? Read(EntryRevisionRow row)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return null;
        }

        IReadOnlyList<EntryRevision>? fresh;
        try
        {
            fresh = vault.ReadHistory(_owner.Name);
        }
        catch (VaultException)
        {
            return null;
        }

        return fresh is not null && Agrees(fresh, row) ? fresh[row.Index].Fields.Password : null;
    }

    /// <summary>Whether a fresh reading still holds this row's revision at this row's index.</summary>
    private bool Agrees(IReadOnlyList<EntryRevision> fresh, EntryRevisionRow row) =>
        fresh.Count == _countAtRead
        && row.Index >= 0
        && row.Index < fresh.Count
        && fresh[row.Index].ModifiedUtc == row.ModifiedUtc
        && string.Equals(fresh[row.Index].Fields.Title, row.Title, StringComparison.Ordinal)
        && fresh[row.Index].Fields.Password.Length == row.MaskedLength;

    private string Gone() => $"'{_owner.DisplayPath}' is no longer in this vault. Choose another item.";

    private void Forget()
    {
        Revealed = null;
        _read = false;
        _countAtRead = 0;
        Selected = null;
        CurrentVersion = null;
        Rows = [];
    }

    private enum RevisionRestore
    {
        Gone,
        Stale,
        Asks,
        Restored,
    }

    /// <summary>What one try at a restore came to, and the question it holds when it asks first.</summary>
    private readonly record struct RestoreAttempt(RevisionRestore Outcome, RestoreQuestion? Question = null);

    /// <summary>A restore waiting for the person, asked while the item carried <paramref name="Held"/>.</summary>
    /// <param name="Row">The revision to restore.</param>
    /// <param name="Held">The item's own tags when it was asked, so a confirmation answers only that change.</param>
    /// <param name="Lines">What the restore does to the item's projects.</param>
    private sealed record RestoreQuestion(EntryRevisionRow Row, IReadOnlyList<string> Held, IReadOnlyList<string> Lines);
}
