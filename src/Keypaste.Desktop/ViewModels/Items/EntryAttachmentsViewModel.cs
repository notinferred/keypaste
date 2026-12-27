using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>An item's attachments in its pane: each one's name and size, with add, replace, remove and save.</summary>
/// <remarks>
/// <para>
/// No attachment's content is in this object or passes through it. Adding and replacing hand the vault a stream over the
/// file the person chose, and saving hands it the path they chose, so the bytes go between that file and the vault inside
/// core. Each edit is one core call and one save, so one revision in the item's history.
/// </para>
/// <para>
/// Nothing here opens or runs an attachment or the file one was saved to, reaches a launcher or starts a process;
/// the app's <c>BannedSymbols.txt</c> and <c>AttachmentSourceRulesTests</c> hold that.
/// </para>
/// </remarks>
internal sealed partial class EntryAttachmentsViewModel : ObservableObject, IDisposable
{
    /// <summary>Why an edit's revision is not in the item's history.</summary>
    private const string _notKept = "the item as it was is larger than this vault's history size limit, so history doesn't keep it.";

    private readonly AppVaultSession _session;
    private readonly EntryName _item;
    private readonly IVaultFilePicker? _picker;
    private readonly Action<string?> _report;
    private readonly Action<string, bool> _tell;
    private readonly Action _changed;
    private bool _picking;
    private bool _disposed;

    /// <param name="session">The session whose unlocked vault holds the item.</param>
    /// <param name="item">The item whose attachments these are.</param>
    /// <param name="picker">Where the person chooses a file, or null where there is no window to ask in.</param>
    /// <param name="report">Where a refusal goes: the screen's banner, cleared with null.</param>
    /// <param name="tell">Where what a save or an edit leaves the person to know goes: the window's floating notice.</param>
    /// <param name="changed">Called once an edit is a revision, so a history read before it is read again.</param>
    internal EntryAttachmentsViewModel(AppVaultSession session, EntryName item, IVaultFilePicker? picker, Action<string?> report, Action<string, bool> tell, Action changed)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(tell);
        ArgumentNullException.ThrowIfNull(changed);

        _session = session;
        _item = item;
        _picker = picker;
        _report = report;
        _tell = tell;
        _changed = changed;

        CancelRemoveCommand = new RelayCommand(() => Removing = null, () => IsRemoving);
        Changes.Follow(AddCommand);

        Read();
    }

    /// <summary>The item's attachments, in ordinal order of name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    internal partial IReadOnlyList<EntryAttachmentRow> Rows { get; private set; } = [];

    internal bool HasRows => Rows.Count > 0;

    /// <summary>Whether a file can be chosen here, which adding, replacing and saving all need.</summary>
    internal bool CanPick => _picker is not null;

    /// <summary>Whether the vault can be changed, and the commands here that change it.</summary>
    internal VaultChanges Changes => _session.Changes;

    private bool CanAdd => CanPick && Changes.Allowed;

    /// <summary>The attachment the remove confirmation is for, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemoving), nameof(RemovePrompt))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRemoveCommand), nameof(CancelRemoveCommand))]
    internal partial EntryAttachmentRow? Removing { get; private set; }

    internal bool IsRemoving => Removing is not null;

    internal string RemovePrompt =>
        $"Remove {Removing?.DisplayName} from this item? History keeps it unless the item is larger than this vault's history size limit.";

    internal RelayCommand CancelRemoveCommand { get; }

    /// <summary>Reads the item's attachments again, by name and size, closing a confirmation for one no longer there.</summary>
    internal void Read()
    {
        using var read = _session.Read();

        if (_disposed || read.Vault is not { } vault)
        {
            return;
        }

        try
        {
#pragma warning disable RS0030 // The item's attachments, read for their names and sizes.
            Rows = [.. (vault.Attachments(_item) ?? []).Select(attachment => new EntryAttachmentRow(this, attachment))];
#pragma warning restore RS0030
        }
        catch (VaultException e)
        {
            _report(e.Message);
            return;
        }

        if (Removing is { } removing && !Rows.Any(row => string.Equals(row.Name, removing.Name, StringComparison.Ordinal)))
        {
            Removing = null;
        }
    }

    /// <summary>Asks whether to remove one attachment.</summary>
    internal void BeginRemove(EntryAttachmentRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        Removing = row;
        _report(null);
    }

    /// <summary>Asks for another file and puts what it holds in place of what <paramref name="row"/> holds, keeping its name.</summary>
    internal async Task ReplaceAsync(EntryAttachmentRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (await PickAsync(picker => picker.PickAttachmentAsync()).ConfigureAwait(true) is { } path)
        {
            await AttachAsync(path, row.Name, replacing: true).ConfigureAwait(true);
        }
    }

    /// <summary>Asks where to save a copy of <paramref name="row"/>, and has the vault write it there only where nothing is.</summary>
    internal async Task SaveAsync(EntryAttachmentRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (await PickAsync(picker => picker.PickAttachmentDestinationAsync(row.SuggestedFileName)).ConfigureAwait(true) is not { } picked)
        {
            return;
        }

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        var path = Path.GetFullPath(picked);
        AttachmentSaveOutcome outcome;
        string failure;

        try
        {
#pragma warning disable RS0030 // Core writes the copy to the path the person chose.
            outcome = vault.SaveAttachment(_item, row.Name, path, out failure);
#pragma warning restore RS0030
        }
        catch (VaultException e)
        {
            _report(e.Message);
            return;
        }
        catch (ObjectDisposedException)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        switch (outcome)
        {
#pragma warning disable RS0030 // What the save came to, which holds no content.
            case AttachmentSaveOutcome.Saved:
#pragma warning restore RS0030
                var readers = OperatingSystem.IsWindows() ? "it has its folder's permissions" : "only you can read it";
                _tell($"Saved {row.DisplayName} to {Shown(path)}. The file isn't encrypted, and {readers}. Delete it when you're done: keypaste can't take it back.", true);
                break;

#pragma warning disable RS0030 // What the save came to, which holds no content.
            case AttachmentSaveOutcome.PathAlreadyExists:
#pragma warning restore RS0030
                _report("There's already a file there, and keypaste won't replace it. Save again and choose a name that isn't taken.");
                break;

#pragma warning disable RS0030 // What the save came to, which holds no content.
            case AttachmentSaveOutcome.NotFound:
#pragma warning restore RS0030
                _report($"{row.DisplayName} is no longer on this item. Check the list, then try again.");
                Read();
                break;

            default:
                _report($"keypaste couldn't save {row.DisplayName} there: {Shown(failure)} Choose another folder.");
                break;
        }
    }

    /// <summary>Lets go of what was read from the vault, on a new selection and on the lock.</summary>
    public void Dispose()
    {
        _disposed = true;
        Rows = [];
        Removing = null;
    }

    /// <summary>Why this item would refuse a file dropped on the window, known before the file is read, or null when it would attach it.</summary>
    internal string? RefusalOfDropped(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (Changes.ReadOnlyNote is { } readOnly)
        {
            return readOnly;
        }

        var name = Path.GetFileName(path);

#pragma warning disable RS0030 // The size limit, checked before the dropped file is read.
        if (HandedFile.LengthOf(path) > EntryAttachment.MaximumSize)
#pragma warning restore RS0030
        {
#pragma warning disable RS0030 // The size limit the refusal names.
            return $"{Shown(name)} is larger than {EntryAttachment.MaximumSize / (1024 * 1024)} MiB, the most keypaste attaches.";
#pragma warning restore RS0030
        }

        if (!VaultNameRules.IsValidAttachmentName(name, out var why))
        {
            return $"keypaste won't attach {Shown(name)}: {why}.";
        }

        return Rows.Any(row => row.Name == name) ? $"This item already has an attachment called {Shown(name)}. Replace it instead." : null;
    }

    /// <summary>Attaches a file dropped on the window under its own name, as Add does the one a picker gives.</summary>
    internal async Task AddDroppedAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (_disposed || _picking)
        {
            return;
        }

        Removing = null;
        _report(null);
        await AttachAsync(path, Path.GetFileName(path), replacing: false).ConfigureAwait(true);
    }

    /// <summary>Asks for a file and attaches it under its own name.</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        if (await PickAsync(picker => picker.PickAttachmentAsync()).ConfigureAwait(true) is { } path)
        {
            await AttachAsync(path, Path.GetFileName(path), replacing: false).ConfigureAwait(true);
        }
    }

    /// <summary>Opens one picker at a time, and answers null for one cancelled or answered after the vault locked.</summary>
    private async Task<string?> PickAsync(Func<IVaultFilePicker, Task<string?>> ask)
    {
        if (_disposed || _picking || _picker is not { } picker)
        {
            return null;
        }

        _picking = true;
        Removing = null;
        _report(null);

        try
        {
            var path = await ask(picker).ConfigureAwait(true);
            return _disposed ? null : path;
        }
        finally
        {
            _picking = false;
        }
    }

    /// <summary>Adds the file at <paramref name="path"/> as <paramref name="attachment"/>, or replaces what that attachment holds with it.</summary>
    private async Task AttachAsync(string path, string attachment, bool replacing)
    {
        var kept = true;
        ReplacedVersions? before = null;
        WriteResult<bool> write;

        try
        {
            using var content = File.OpenRead(path);
            write = await _session.WriteAsync(
                vault =>
                {
                    before = ReplacedVersions.Of(vault, _item);
                    return replacing
#pragma warning disable RS0030 // Core reads the file the person chose into the item.
                        ? vault.ReplaceAttachment(_item, attachment, content, out kept)
                        : vault.AddAttachment(_item, attachment, content, out kept);
#pragma warning restore RS0030
                },
                attached => attached,
                DroppedEdit.Of(_session.Identity, _item)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _report($"keypaste couldn't read {Shown(Path.GetFileName(path))}. Check that it's still there and that you can open it, then choose it again.");
            return;
        }

        var shown = EntryNameSanitizer.Sanitize(attachment).Text;
        Finish(
            write,
            replacing ? $"{shown} is no longer on this item. Add it again." : "This item is no longer in this vault. Choose another.",
            replacing ? $"{shown} is replaced, and what it held is gone: {_notKept}" : $"{shown} is attached, but {_notKept}",
            kept,
            before);
    }

    [RelayCommand(CanExecute = nameof(IsRemoving))]
    private async Task ConfirmRemoveAsync()
    {
        if (Removing is not { } row)
        {
            return;
        }

        var kept = true;
        ReplacedVersions? before = null;
        var write = await _session.WriteAsync(
            vault =>
            {
                before = ReplacedVersions.Of(vault, _item);
#pragma warning disable RS0030 // The removal the person confirmed.
                return vault.RemoveAttachment(_item, row.Name, out kept);
#pragma warning restore RS0030
            },
            removed => removed,
            DroppedEdit.Of(_session.Identity, _item)).ConfigureAwait(true);
        Finish(write, $"{row.DisplayName} is no longer on this item.", $"{row.DisplayName} is removed for good: {_notKept}", kept, before);
    }

    /// <summary>Reads the attachments again after an edit, and says what went wrong or what history could not keep.</summary>
    /// <param name="write">What the edit came to.</param>
    /// <param name="unchanged">What to say when it found nothing to change.</param>
    /// <param name="lost">What to say when the vault's history limits dropped the revision the edit made.</param>
    /// <param name="kept">Whether history kept that revision.</param>
    /// <param name="before">The item as it was, which a save that merged another program's change may have dropped since.</param>
    private void Finish(WriteResult<bool> write, string unchanged, string lost, bool kept, ReplacedVersions? before)
    {
        var problem = write.Outcome == WriteOutcome.NothingToSave ? unchanged : write.Problem("make your change again");

        Read();

        if (problem is not null)
        {
            _report(problem);
            return;
        }

        _changed();
        _report(null);
        if (!kept)
        {
            _tell(lost, false);
        }
        else if (_session.HasLost(before))
        {
            _tell(HistoryWords.NotKept, false);
        }
    }

    /// <summary>Text from outside keypaste, a path or what the filesystem said, as the pane can draw it.</summary>
    private static string Shown(string text) => DisplayTextSanitizer.Sanitize(text).Text;
}
