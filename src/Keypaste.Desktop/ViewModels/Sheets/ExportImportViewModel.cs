using System.Collections.ObjectModel;
using Keypaste.Core;
using Keypaste.Core.Import;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>
/// The export import dialog: another password manager's export, read, reviewed as what comes in by kind and the folder it all goes
/// into, copied in all or nothing, and then what was imported, everything that was not and that the file is to be deleted.
/// </summary>
/// <remarks>
/// <para>
/// The file goes through the same <see cref="ExportImport"/> and <see cref="ExportSource"/> as <c>keypaste import</c>, so
/// both front ends read, place and copy an export the same way. It is read once, off the UI thread, and its items are
/// held only by the <see cref="ExportSource"/>, which goes, its attachments zeroed, on cancel, once imported and on lock.
/// Nothing here writes, moves or deletes the file.
/// </para>
/// <para>
/// Nothing here names a value: rows carry the export's item names and where they land, and what does not land is named
/// by its part and why, once the import is done.
/// </para>
/// </remarks>
internal sealed partial class ExportImportViewModel : ObservableObject, IDisposable
{
    /// <summary>The folder every export's items go into, so an export imported again meets the items it brought before.</summary>
    public const string Folder = "imports";

    private readonly AppVaultSession _session;
    private readonly string _path;
    private readonly IReadOnlyList<IExportReader> _readers;
    private readonly Action<string> _announce;
    private readonly Func<Task>? _chooseAnother;
    private readonly Action<Action>? _post;
    private readonly Action? _back;

    private Task? _reading;
    private ExportSource? _source;

    /// <summary>Waits for <see cref="ReadAsync"/> to read the file.</summary>
    /// <param name="session">The session whose vault the export is copied into.</param>
    /// <param name="path">The export.</param>
    /// <param name="announce">Says what was imported, once the dialog closes on it.</param>
    /// <param name="readers">The formats read; null for every one keypaste reads.</param>
    /// <param name="chooseAnother">Asks for another file when this one cannot be read; null where nothing can ask.</param>
    /// <param name="post">Runs an action on the UI thread, where a lock, which may run on another, closes the dialog; null closes it where the lock runs.</param>
    /// <param name="back">Returns to the sheet that chose the file, with it still chosen; null where there is none to return to.</param>
    internal ExportImportViewModel(
        AppVaultSession session,
        string path,
        Action<string> announce,
        IReadOnlyList<IExportReader>? readers = null,
        Func<Task>? chooseAnother = null,
        Action<Action>? post = null,
        Action? back = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(announce);

        _session = session;
        _path = System.IO.Path.GetFullPath(path);
        _readers = readers ?? ExportImport.Readers;
        _announce = announce;
        _chooseAnother = chooseAnother;
        _post = post;
        _back = back;

        CancelCommand = new RelayCommand(Dispose, () => !IsImporting);
        ChooseAnotherCommand = new AsyncRelayCommand(() => _chooseAnother!(), () => CanChooseAnother);

        _session.Locked += OnLocked;
    }

    /// <summary>Raised once, when the dialog is done: cancelled, closed after an import or dropped by a lock.</summary>
    internal event EventHandler? Closed;

    internal string FileName => Show(System.IO.Path.GetFileName(_path));

    /// <summary>Where the items came, said under the title once imported: the vault by its name.</summary>
    internal string CameInto => Resources.UseText.ItemsCameInto(Show(System.IO.Path.GetFileNameWithoutExtension(_session.VaultPath ?? string.Empty)));

    /// <summary>Where the export is on disk, so the person can find it to delete it.</summary>
    internal string FilePath => DisplayTextSanitizer.Sanitize(_path).Text;

    internal bool IsReading => State == ExportDialogState.Reading;

    /// <summary>Whether the file was refused: the card says why, and only another file or Cancel is offered.</summary>
    internal bool IsUnreadable => State == ExportDialogState.Unreadable;

    /// <summary>Whether the preview shows: the file is read and nothing is imported yet.</summary>
    internal bool IsPreviewing => State == ExportDialogState.Previewing;

    /// <summary>Whether the import is done and the dialog says what it did.</summary>
    internal bool IsImported => State == ExportDialogState.Imported;

    /// <summary>Whether the sheet is the review, before anything is imported: while the file is read, and once what comes in shows.</summary>
    internal bool IsReviewing => IsReading || IsPreviewing;

    internal bool CanChooseAnother => IsUnreadable && _chooseAnother is not null;

    /// <summary>Asks for another file in place of one that cannot be read.</summary>
    internal AsyncRelayCommand ChooseAnotherCommand { get; }

    /// <summary>The format, as its reader names it, such as <c>Bitwarden JSON</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardDetail))]
    internal partial string Format { get; private set; } = string.Empty;

    /// <summary>How many items the export holds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardDetail))]
    internal partial int ItemCount { get; private set; }

    /// <summary>The file card's second line.</summary>
    internal string CardDetail => State switch
    {
        ExportDialogState.Reading => "Reading…",
        ExportDialogState.Previewing or ExportDialogState.Imported => $"{Format} · {UseText.Items(ItemCount)}",
        _ => string.Empty,
    };

    /// <summary>What comes in: how many items land of each kind, named as the app's kinds are, the most first.</summary>
    internal IReadOnlyList<ImportCountRow> Kinds => Plan is { } plan
        ? [.. ItemPlaces.InOrder
            .Select(place => (Place: place, Count: plan.Rows.Count(row => row.Lands is not null && ItemPlaces.Of(EntryKinds.Of(row.Kind)) == place)))
            .Where(kind => kind.Count > 0)
            .OrderByDescending(kind => kind.Count)
            .Select(kind => new ImportCountRow(ItemPlaces.Title(kind.Place), UseText.Count(kind.Count)))]
        : [];

    /// <summary>The review's one line on where it all goes, <c>All 234 items go into the folder imports.</c>, before and after the folder's name.</summary>
    internal string GoesIntoBefore => UseText.ItemsGoIntoFolder(Plan?.Landing ?? 0).Before;

    internal string GoesIntoAfter => UseText.ItemsGoIntoFolder(Plan?.Landing ?? 0).After;

    /// <summary>Whether the review has anything to count: a kind that comes in, or names the vault already has.</summary>
    internal bool HasCounts => Kinds.Count > 0 || HasHeld;

    /// <summary>Whether <see cref="GoesIntoBefore"/> shows: something lands.</summary>
    internal bool HasLanding => IsPreviewing && Plan is { Refusal: null, Landing: > 0 };

    /// <summary>Everything that does not land, each with why: skipped items, parts of items and records that are no item.</summary>
    internal ObservableCollection<ExportLossRow> NotImported { get; } = [];

    /// <summary>How many items have a name the vault already has.</summary>
    internal int HeldCount => Plan?.Rows.Count(row => row.Collision == ExportCollision.VaultItem) ?? 0;

    /// <summary>Whether the choice between keeping both and skipping shows.</summary>
    internal bool HasHeld => IsPreviewing && HeldCount > 0;

    /// <summary>How many of them there are, as its row shows it.</summary>
    internal string HeldText => UseText.Count(HeldCount);

    /// <summary>What can be done with them: Keep both, beside the vault's under a numbered name, or Skip them.</summary>
    internal IReadOnlyList<string> HeldChoices { get; } = [Strings.KeepBoth, Strings.SkipThem];

    /// <summary>What is done with them, as <see cref="HeldChoices"/> words it; keeping both is the default.</summary>
    internal string HeldChoice
    {
        get => HeldChoices[SkipHeld ? 1 : 0];
        set => SkipHeld = value == HeldChoices[1];
    }

    /// <summary>
    /// Whether an item whose name the vault already has is skipped, as <c>keypaste import --skip-existing</c> skips it. An
    /// item the export holds twice is kept beside the other either way, since neither copy is in the vault yet.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeldChoice))]
    internal partial bool SkipHeld { get; set; }

    partial void OnSkipHeldChanged(bool value)
    {
        if (IsPreviewing)
        {
            Lay();
        }
    }

    internal string NotImportedLabel => $"Not imported ({UseText.Count(NotImported.Count)})";

    /// <summary>Whether what is left out shows: once imported, and in a review where nothing would land, as the reason Import is unavailable.</summary>
    internal bool HasNotImported => (IsImported || NothingLands) && NotImported.Count > 0;

    /// <summary>Whether the review holds nothing to import, though nothing in the vault stops it.</summary>
    internal bool NothingLands => IsPreviewing && Plan is { Refusal: null, Landing: 0 };

    /// <summary>What stops the import, or why it failed, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage), nameof(HasTrailingMessage))]
    internal partial string Message { get; private set; } = string.Empty;

    internal bool HasMessage => Message.Length > 0;

    /// <summary>Whether the message shows below the dialog's body rather than on the card, which says why a file is refused.</summary>
    internal bool HasTrailingMessage => HasMessage && !IsUnreadable;

    /// <summary><c>Import 142 items</c>, counting the items that land.</summary>
    internal string ConfirmText => $"Import {UseText.Items(Plan?.Landing ?? 0)}";

    /// <summary>False while the plan is refused, nothing lands or the vault is locked.</summary>
    internal bool CanConfirm => IsPreviewing && Plan is { Refusal: null, Landing: > 0 } && _session.IsUnlocked;

    /// <summary>Closes the dialog: before an import, nothing is copied; after it, the dialog says what it did as it goes.</summary>
    internal RelayCommand CancelCommand { get; }

    /// <summary>Whether Back shows: the review can return to the sheet that chose the file.</summary>
    internal bool CanGoBack => IsReviewing && _back is not null;

    /// <summary>Returns to the sheet that chose the file; nothing is copied.</summary>
    [RelayCommand(CanExecute = nameof(MayGoBack))]
    private void Back()
    {
        Dispose();
        _back!();
    }

    private bool MayGoBack => CanGoBack && !IsImporting;

    /// <summary>True while Confirm's write is queued or running; the write reads the export, so Cancel waits for it and a close lets the export go only once it ends.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand), nameof(BackCommand))]
    internal partial bool IsImporting { get; private set; }

    /// <summary>How many items the import copied.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportedText))]
    internal partial int Imported { get; private set; }

    /// <summary>To delete the file now, the part of <see cref="DeleteWarning"/> that stands out.</summary>
    internal string DeleteNow => UseText.DeleteExportNow(FileName);

    /// <summary>To delete the file, and why.</summary>
    internal string DeleteWarning => $"{DeleteNow} {Strings.ExportHoldsYourPasswords}";

    internal string ImportedText => $"Imported {UseText.Items(Imported)} into {Folder}";

    /// <summary>The export while it is held. A test seam for when its attachments go.</summary>
    internal ExportSource? Source => _source;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReading), nameof(IsUnreadable), nameof(IsPreviewing), nameof(IsImported), nameof(CanChooseAnother))]
    [NotifyPropertyChangedFor(nameof(CardDetail), nameof(HasTrailingMessage), nameof(HasHeld), nameof(HasCounts), nameof(NothingLands), nameof(HasNotImported), nameof(CanConfirm), nameof(IsReviewing), nameof(HasLanding), nameof(CanGoBack))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(ChooseAnotherCommand), nameof(ConfirmCommand))]
    private partial ExportDialogState State { get; set; } = ExportDialogState.Reading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeldCount), nameof(NotImportedLabel), nameof(HasNotImported), nameof(ConfirmText), nameof(CanConfirm))]
    [NotifyPropertyChangedFor(nameof(HasHeld), nameof(HeldText), nameof(Kinds), nameof(HasCounts), nameof(NothingLands), nameof(GoesIntoBefore), nameof(GoesIntoAfter), nameof(HasLanding))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private partial ExportPlan? Plan { get; set; }

    /// <summary>The formats as one list a sentence can end on: <c>A, B or C</c>.</summary>
    internal static string Either(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        return names.Count <= 1 ? string.Concat(names) : $"{string.Join(", ", names.Take(names.Count - 1))} or {names[^1]}";
    }

    /// <summary>Reads the file off the UI thread and lays out its preview, once however often it is asked.</summary>
    internal Task ReadAsync() => _reading ??= ReadOnceAsync();

    /// <summary>Drops the export and whatever was shown of it; after an import, says what it copied.</summary>
    public void Dispose()
    {
        if (State == ExportDialogState.Closed)
        {
            return;
        }

        var imported = IsImported;
        State = ExportDialogState.Closed;
        _session.Locked -= OnLocked;

        if (!IsImporting)
        {
            _source?.Dispose();
            _source = null;
        }

        Plan = null;
        NotImported.Clear();

        if (imported && _session.IsUnlocked)
        {
            _announce($"Imported {UseText.Items(Imported)} from {FileName}");
        }

        Closed?.Invoke(this, EventArgs.Empty);
    }

    private async Task ReadOnceAsync()
    {
        ExportSource? opened;

        try
        {
            opened = await Task.Run(() => ExportImport.Open(_path, _readers)).ConfigureAwait(true);
        }
        catch (VaultException ex)
        {
            Refuse(Why(ex.Message));
            return;
        }

        if (!IsReading || !_session.IsUnlocked)
        {
            opened?.Dispose();
            return;
        }

        if (opened is null)
        {
            Refuse($"This file is not an export keypaste reads: {Either([.. _readers.Select(reader => reader.Format)])}. Choose another file.");
            return;
        }

        _source = opened;
        Format = Show(opened.Format);
        ItemCount = opened.Items.Count;
        State = ExportDialogState.Previewing;
        Lay();
    }

    private void Refuse(string why)
    {
        if (IsReading)
        {
            Message = why;
            State = ExportDialogState.Unreadable;
        }
    }

    /// <summary>Plans where every item lands under <see cref="Folder"/> and shows what comes in.</summary>
    private void Lay()
    {
        using var read = _session.Read();

        if (_source is not { } source || read.Vault is not { } vault)
        {
            return;
        }

        var plan = source.Plan(vault, Folder);

        if (SkipHeld)
        {
            plan = source.Plan(
                vault,
                plan.Into,
                plan.Rows.Where(row => row.Collision == ExportCollision.VaultItem).ToDictionary(row => row.Index, _ => CollisionDecision.Skip));
        }

        NotImported.Clear();

        foreach (var row in plan.Rows)
        {
            if (row.Lands is null)
            {
                NotImported.Add(new ExportLossRow(Show(row.Item), $"skipped: {Prose(row.Note ?? string.Empty)}"));
            }
        }

        foreach (var loss in plan.Losses)
        {
            NotImported.Add(new ExportLossRow(loss.Index < 0 ? string.Empty : Show(loss.Item), $"{Prose(loss.Part)}: {Prose(loss.Reason)}"));
        }

        Message = plan switch
        {
            { RepeatedGroup: { } repeated } => UseText.FolderNamedMoreThanOnce(Show(repeated.Path), repeated.Count),
            { Refusal: { } refusal } => $"Nothing can be imported: {Prose(refusal)}. Choose another file.",
            { Rows.Count: 0 } => Strings.ThisExportHasNoItems,
            _ => string.Empty,
        };
        Plan = plan;
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        if (!CanConfirm || _source is not { } source || Plan is not { } plan)
        {
            return;
        }

        IsImporting = true;

        try
        {
            var write = await _session.WriteWholeAsync((vault, save) => source.Commit(vault, plan, save), DroppedEdit.Import(_session.Identity, FileName)).ConfigureAwait(true);

            if (State == ExportDialogState.Closed)
            {
                // Closed by a lock or another import while the write ran: what it did is still said.
                if (write.Outcome == WriteOutcome.Saved)
                {
                    _announce($"Imported {UseText.Items(write.Value!.Entries)} from {FileName}");
                }

                return;
            }

            switch (write.Outcome)
            {
                case WriteOutcome.Locked:
                    return;
                case WriteOutcome.Saved:
                    _source = null;
                    source.Dispose();
                    Imported = write.Value!.Entries;
                    Message = string.Empty;
                    State = ExportDialogState.Imported;
                    return;
                case WriteOutcome.Failed when write.FileCantBeRead:
                    Message = $"{write.Reason} {Strings.NothingImportedUntilThen}";
                    return;
                case WriteOutcome.ChangedOnDisk:
                    Message = $"{write.Problem("import again")} Nothing was imported.";
                    return;
                default:
                    // Commit took back whatever it added, so the vault holds what it held before; a vault changed
                    // since the preview is laid out again, for the person to look at before importing.
                    var reason = Prose(write.Reason ?? string.Empty);
                    Lay();
                    Message = UseText.ImportNotDone(reason, refused: write.Refusal is ImportRefusedException);
                    return;
            }
        }
        finally
        {
            IsImporting = false;

            if (State == ExportDialogState.Closed)
            {
                _source?.Dispose();
                _source = null;
            }
        }
    }

    /// <summary>The import's refusal of this file, without the file name the card already shows.</summary>
    private string Why(string error)
    {
        var named = System.IO.Path.GetFileName(_path) + " ";
        var why = error.StartsWith(named, StringComparison.Ordinal) ? "This file " + error[named.Length..] : error;
        why = Prose(why);
        return why.EndsWith('.', StringComparison.Ordinal) ? why : why + ".";
    }

    private void OnLocked(object? sender, VaultLockReason reason)
    {
        if (_post is { } post)
        {
            post(Dispose);
        }
        else
        {
            Dispose();
        }
    }

    private static string Show(string name) => EntryNameSanitizer.SanitizePath(name).Text;

    private static string Prose(string text) => DisplayTextSanitizer.Sanitize(text).Text;
}
