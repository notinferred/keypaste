using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One project: its table of values, its folders on this computer, what agents can read, and what its name's menu does.</summary>
internal sealed partial class EnvProjectViewModel : ObservableObject, IDisposable
{
    private readonly AppVaultSession _session;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly IVaultFilePicker? _picker;
    private readonly Action _projectsChanged;
    private readonly ProjectConnections _connections;
    private IReadOnlyList<string> _copyRecords = [];

    // Whether another screen has the table now, which then ends it.
    private bool _tableMoved;

    // Whether this project was left, so nothing of the vault is read back into it.
    private bool _left;

    /// <param name="session">The vault it is in.</param>
    /// <param name="clipboard">The clipboard its values are copied through.</param>
    /// <param name="name">Its name, as the vault holds it.</param>
    /// <param name="report">Shows a problem, or null to clear the last one.</param>
    /// <param name="announce">Says an outcome.</param>
    /// <param name="picker">Where a file or folder is chosen, or null where there is none.</param>
    /// <param name="projectsChanged">Told when a write may have made this project or emptied it.</param>
    /// <param name="connections">What the window connects it to.</param>
    /// <param name="table">Its table from the screen before this one, which goes on here, or null to read one.</param>
    internal EnvProjectViewModel(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        string name,
        Action<string?> report,
        Action<string?, ToastTone>? announce = null,
        IVaultFilePicker? picker = null,
        Action? projectsChanged = null,
        ProjectConnections? connections = null,
        ProjectTableViewModel? table = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(report);

        _session = session;
        _report = report;
        _announce = announce ?? ((_, _) => { });
        _picker = picker;
        _projectsChanged = projectsChanged ?? (() => { });
        _connections = connections ?? new ProjectConnections();
        Clipboard = clipboard;
        Name = name;
        CancelRenameCommand = SheetCancel.Of(CancelRename, ConfirmRenameCommand);
        CancelRemovalCommand = SheetCancel.Of(() => Removal = null, ConfirmRemovalCommand);

        Changes.Follow(BeginDeleteCommand);
        Changes.Follow(BeginRenameCommand);
        Changes.Follow(BeginNewEnvironmentCommand);
        Changes.Follow(BeginCopyValuesCommand);
        Changes.Follow(ImportFileCommand);
        Changes.Changed += OnCanChange;

        var actions = Actions();
        Table = table ?? new ProjectTableViewModel(session, clipboard, name, actions);
        Table.MoveTo(clipboard, actions);
        Files = new ProjectFilesViewModel(_connections.Files, Table, picker, actions) { CheckFile = CheckFileAsync };
        Files.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Files.Folders))
            {
                Table.TellFolders();
            }
        };
        Agents = new ProjectAgentsViewModel(session, Table, Files);
        Copy = new EnvCopyMenu(session, clipboard, name, report, _announce, Table.HoldsUnsavedIn);

        // A table made here was read just now; one from another screen may have missed a change on the way.
        if (table is null)
        {
            ReadNotices();
        }
        else
        {
            Reload();
        }
    }

    /// <summary>The project's name, as the vault holds it, which addresses the set.</summary>
    internal string Name { get; }

    /// <summary>The name as the screen draws it.</summary>
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;

    internal ProjectTableViewModel Table { get; }

    /// <summary>The project's folders and the .env in each.</summary>
    internal ProjectFilesViewModel Files { get; }

    internal ProjectAgentsViewModel Agents { get; }

    /// <summary>What leaves the project: an environment as a .env.</summary>
    internal EnvCopyMenu Copy { get; }

    internal ClipboardCountdown Clipboard { get; }

    /// <summary>Told the project's new name once a rename is saved, for the screen to open it under that name.</summary>
    internal Action<string>? Renamed { get; init; }

    /// <summary>Told once the project is deleted, for the screen to leave it.</summary>
    internal Action? Deleted { get; init; }

    /// <summary>What the project's record could not match back after an edit in another app, with what to do, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecordNotice))]
    internal partial string? RecordNotice { get; private set; }

    internal bool HasRecordNotice => RecordNotice is not null;

    [RelayCommand]
    private void DismissRecordNotice() => RecordNotice = null;

    /// <summary>Which keys another copy of the vault changed on an old .env item, never a value, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCopyNotice))]
    internal partial string? CopyNotice { get; private set; }

    internal bool HasCopyNotice => CopyNotice is not null;

    [RelayCommand]
    private void DismissCopyNotice()
    {
        CopyNotice = null;
        DismissedEnvChanges.Dismiss(_copyRecords, _session.Home);
    }

    /// <summary>Whether the project's vault can be changed, and the commands here that change it.</summary>
    internal VaultChanges Changes => _session.Changes;

    private bool CanChange => Changes.Allowed;

    /// <summary>Why nothing here can be changed, said once over the project's pages, or null while the vault's file can be written.</summary>
    internal string? ReadOnlyReason => Changes.ReadOnlyNote;

    internal bool ShowsReadOnlyNote => !CanChange;

    private void OnCanChange(object? sender, EventArgs e) => UiThread.Post(() =>
    {
        if (!_left)
        {
            OnPropertyChanged(nameof(ReadOnlyReason));
            OnPropertyChanged(nameof(ShowsReadOnlyNote));
            Table.TellVaultChanges();
        }
    });

    /// <summary>Whether its vault locked under it.</summary>
    internal bool IsLockedOut => Table.IsLockedOut;

    /// <summary>What leaving would lose, or null.</summary>
    internal string? UnsavedDraft => Table.HoldsWork ? Table.LeaveQuestion : RenameDraft ?? Naming?.Draft;

    private ProjectTableActions Actions() => new()
    {
        Report = _report,
        Say = (said, details, undo) => _connections.Say(said, details, undo),
        Withdraw = offer => _connections.Withdraw(offer),
        Warn = (said, details, settles) => _connections.Warn(said, details, settles),
        CopyCounted = CopyCountedAsync,
        ProjectsChanged = _projectsChanged,
        ChangedElsewhere = () => _connections.ChangedElsewhere?.Invoke(),
        Saved = environments => Files!.UpdateAsync(environments),
        KeptIn = environment => Files is null ? [] : KeptIn(environment),
        ShowFolders = () => ShowPage(ProjectPage.Here),
        Import = text => _ = CheckAsync(text, null),
        Generate = OpenGenerator,
    };

    /// <summary>Copies a value, and counts it as the person's use of its item once it reached the clipboard.</summary>
    private async Task CopyCountedAsync(EntryName item, Func<Task> copy)
    {
        var landed = Clipboard.Landings;
        await copy().ConfigureAwait(true);

        if (Clipboard.Landings > landed)
        {
            _session.CountUse(item);
        }
    }

    /// <summary>Reads the project again; one left while a change was being saved stays empty.</summary>
    internal void Reload()
    {
        if (_left)
        {
            return;
        }

        Table.Reload();
        ReadNotices();
    }

    private void ReadNotices()
    {
        if (_session.Read<(string? Record, string? Copy)?>(vault => (Unmatched(vault), CopyChanges(vault)), null) is not { } notices)
        {
            CloseImport();
            CloseGenerator();
            Removal = null;
            CancelRename();
            StopNaming();
            CopyingValues = null;
            RecordNotice = null;
            CopyNotice = null;
            return;
        }

        (RecordNotice, CopyNotice) = notices;
    }

    /// <summary>The keys another copy changed that were not dismissed here, whose records a dismissal keeps; null when there are none.</summary>
    private string? CopyChanges(Vault vault)
    {
        var changes = DismissedEnvChanges.Without(vault.EnvDifferences(), _session.Home).Where(change => string.Equals(change.Project, Name, StringComparison.Ordinal)).ToList();
        _copyRecords = [.. changes.SelectMany(change => change.Records)];

        return changes.Count == 0
            ? null
            : UseText.AnotherCopyChanged([.. changes.Select(change => EntryNameSanitizer.Sanitize(change.Key).Text).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>Each finding of this project's record, then what settles it; null when there is none.</summary>
    private string? Unmatched(Vault vault)
    {
        var findings = ProjectRecords.Findings(vault).Where(finding => string.Equals(finding.Project, Name, StringComparison.Ordinal)).ToList();

        return findings.Count == 0
            ? null
            : string.Join(" ", findings.Select(finding => finding.Text)) + " " + Strings.ProjectRecordUnmatchedFix;
    }

    /// <summary>Reads the project again, and the screen's project list, since a write may have made this project or emptied it.</summary>
    private void ReloadWithProjects()
    {
        if (_left)
        {
            _connections.ChangedElsewhere?.Invoke();
            return;
        }

        Reload();
        _projectsChanged();
    }

    /// <summary>Lets go of the table, with all that is unsaved in it, for the screen that replaces this one.</summary>
    internal ProjectTableViewModel HandOverTable()
    {
        Table.EndEdit();
        Table.ShowsChanges = false;
        _tableMoved = true;
        return Table;
    }

    /// <summary>Nothing read out of the vault outlives this, but for a table handed over.</summary>
    public void Dispose()
    {
        _left = true;
        Changes.Changed -= OnCanChange;
        CloseImport();
        LeaveFolders(null);
        CloseGenerator();
        Files.Dispose();

        if (!_tableMoved)
        {
            Table.Dispose();
        }
    }
}
