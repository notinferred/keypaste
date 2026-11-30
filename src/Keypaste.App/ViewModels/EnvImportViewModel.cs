using Keypaste.App.Session;
using Keypaste.Core;
using Keypaste.Core.Approval;

namespace Keypaste.App.ViewModels;

/// <summary>
/// Imports a <c>.env</c> into the open project: read and checked whole, previewed by name, and
/// written only on Import.
/// </summary>
/// <remarks>
/// <para>
/// The file goes through the same reader and plan as <c>keypaste env pull</c> (<see cref="DotEnv"/>,
/// <see cref="EnvImport"/>), so the two front ends import the same file the same way. A file with any
/// problem imports nothing, and every message names a line and a rule, never the text.
/// </para>
/// <para>
/// Once the project holds what the file holds, the app offers to delete it as <c>keypaste env pull</c> does,
/// with the same warnings, and keeps it unless Delete is pressed. The deletion is bound to the bytes the
/// preview read (<see cref="SourceSnapshot"/>), so a file changed since is kept.
/// </para>
/// </remarks>
internal sealed partial class EnvImportViewModel : ObservableObject, IDisposable
{
    private const int _problemsShown = 10;

    internal const string OverwriteWarning =
        "Deleting removes the file but does not overwrite the disk blocks it used: on an SSD, a copy-on-write file system " +
        "or a volume with snapshots or backups, its contents can outlive it. If these values may have leaked, rotate them.";

    private readonly AppVaultSession _session;
    private readonly string _project;
    private readonly IVaultFilePicker? _picker;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Action _imported;

    private string _planned = EnvProfileNames.Default;

    private IReadOnlyList<EnvKeyWrite> _previewed = [];
    private SourceSnapshot? _read;
    private SourceSnapshot? _leftover;

    internal EnvImportViewModel(
        AppVaultSession session,
        string project,
        IVaultFilePicker? picker,
        Action<string?> report,
        Action<string?, ToastTone> announce,
        Action imported)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(announce);
        ArgumentNullException.ThrowIfNull(imported);

        _session = session;
        _project = project;
        _picker = picker;
        _report = report;
        _announce = announce;
        _imported = imported;

        ChooseCommand = new AsyncRelayCommand(ChooseAsync, () => _picker is not null);
        CancelCommand = new RelayCommand(Clear, () => IsPreviewing);
        KeepSourceCommand = new RelayCommand(EndOffer, () => IsOfferingDelete);
    }

    /// <summary>The profile a file is previewed for; the preview's own profile is what Import writes to.</summary>
    internal string Profile { get; set; } = EnvProfileNames.Default;

    /// <summary>Whether a file is read and waiting on Import.</summary>
    internal bool IsPreviewing => Document is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewing))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand), nameof(CancelCommand))]
    private partial DotEnvDocument? Document { get; set; }

    /// <summary>The file being previewed.</summary>
    [ObservableProperty]
    internal partial string Source { get; private set; } = string.Empty;

    /// <summary>One line per variable: its name and what importing does to it. Never a value.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Rows { get; private set; } = [];

    /// <summary>What the reader interpreted, naming keys.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotes))]
    internal partial string Notes { get; private set; } = string.Empty;

    internal bool HasNotes => Notes.Length > 0;

    /// <summary>The imported file the screen offers to delete, or empty when it offers none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOfferingDelete))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSourceCommand), nameof(KeepSourceCommand))]
    internal partial string Leftover { get; private set; } = string.Empty;

    /// <summary>Whether the screen offers to delete the file it imported.</summary>
    internal bool IsOfferingDelete => Leftover.Length > 0;

    /// <summary>What deleting the file cannot erase: the disk blocks it used and, inside a git repository, its history.</summary>
    [ObservableProperty]
    internal partial string DeleteWarning { get; private set; } = string.Empty;

    internal AsyncRelayCommand ChooseCommand { get; }

    internal RelayCommand CancelCommand { get; }

    /// <summary>Leaves the imported file where it is.</summary>
    internal RelayCommand KeepSourceCommand { get; }

    /// <summary>Nothing read from the file outlives this.</summary>
    public void Dispose()
    {
        Clear();
        EndOffer();
    }

    private async Task ChooseAsync()
    {
        if (_picker is not null && await _picker.PickDotEnvAsync().ConfigureAwait(true) is { } path)
        {
            Preview(path);
        }
    }

    /// <summary>Reads and checks a file and shows what importing it would do.</summary>
    /// <param name="path">The file.</param>
    internal void Preview(string path)
    {
        Clear();
        EndOffer();
        _report(null);

        if (_session.Unlocked is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        if (!DotEnvFile.TryRead(path, out var bytes, out var failure, out var readError))
        {
            _report(failure switch
            {
                DotEnvFileFailure.Missing => $"There is no file at {path}, so nothing was imported. Choose another file.",
                DotEnvFileFailure.TooLarge => $"{path} is larger than a .env file can be, so nothing was imported. Choose another file.",
                _ => $"{path} could not be read: {readError?.TrimEnd('.')}. Check the file, then choose it again.",
            });
            return;
        }

        if (!DotEnv.TryDecode(bytes, out var text, out var decodeError))
        {
            _report($"{path}: {decodeError} Nothing was imported. Save the file as UTF-8, then choose it again.");
            return;
        }

        if (!DotEnv.TryParse(text, out var document))
        {
            var problems = document.Problems.Take(_problemsShown)
                .Select(problem => DisplayTextSanitizer.Sanitize(problem.Message).Text);
            var more = document.Problems.Count > _problemsShown ? Invariant($" ({document.Problems.Count - _problemsShown} more not shown)") : string.Empty;
            _report($"{path} has problems, so nothing was imported: {string.Join("; ", problems)}{more}. Fix the file, then choose it again.");
            return;
        }

        EnvWritePlan plan;

        try
        {
            plan = EnvImport.Plan(new EnvStore(vault), _project, Profile, document);
        }
        catch (VaultException e)
        {
            _report(e.Message);
            return;
        }

        if (plan.Refusal is { } refusal)
        {
            _report($"Nothing was imported: {EntryNameSanitizer.SanitizeProse(refusal, 1024).Text}. Correct that, then choose the file again.");
            return;
        }

        _planned = plan.Environment;
        _previewed = plan.Keys;
        _read = SourceSnapshot.Take(path, bytes);
        Source = path;
        Rows = [.. plan.Keys.Select(key => $"{EntryNameSanitizer.Sanitize(key.Key).Text}  {Describe(key, plan)}")];
        Notes = NotesOf(document);
        Document = document;
    }

    [RelayCommand(CanExecute = nameof(IsPreviewing))]
    private void Confirm()
    {
        if (Document is not { } document || _read is not { } read)
        {
            return;
        }

        var path = Source;

        var write = _session.Write(
            vault =>
            {
                var store = new EnvStore(vault);
                var plan = EnvImport.Plan(store, _project, _planned, document);

                // The preview is what the person agreed to. A project that changed since is shown again.
                var stale = plan.Refusal is not null || !plan.Keys.SequenceEqual(_previewed);
                var rejection = !stale && plan.WritesAnything && !store.TryApply(plan, out var reason) ? reason : null;
                return (Plan: plan, Stale: stale, Rejection: rejection);
            },
            import => !import.Stale && import.Plan.WritesAnything && import.Rejection is null);

        switch (write.Outcome)
        {
            case WriteOutcome.Locked:
                _report("The vault is locked. Unlock it, then try again.");
                Clear();
                return;

            case WriteOutcome.NothingToSave:
                if (write.Value.Stale)
                {
                    _report("The project changed since this preview, so nothing was imported. Choose the file again.");
                }
                else if (write.Value.Rejection is { } rejection)
                {
                    // Checked before anybody was asked, so nothing has been saved. Say so and stop.
                    _report($"{rejection} Nothing was imported. Correct that, then choose the file again.");
                }
                else
                {
                    var unchanged = OfferToDelete(path, read);
                    _announce($"{Where} already matches the file; nothing was written.{unchanged}", ToastTone.Information);
                }

                Clear();
                return;

            case WriteOutcome.Saved:
                var written = write.Value.Plan.Created.Count + write.Value.Plan.Updated.Count;
                var kept = OfferToDelete(path, read);
                _announce($"Imported {(written == 1 ? "1 variable" : Invariant($"{written} variables"))} into {Where}.{kept}", ToastTone.Success);
                Clear();
                _imported();
                return;

            default:
                _report(write.Problem("import again"));
                return;
        }
    }

    private void Clear()
    {
        Document = null;
        _previewed = [];
        _read = null;
        Source = string.Empty;
        Rows = [];
        Notes = string.Empty;
    }

    /// <summary>
    /// Offers to delete a file the project now holds the values of, when it still holds what was read,
    /// and otherwise says why it is kept, as <c>env pull</c> does before asking.
    /// </summary>
    /// <returns>Why the file is kept, as a sentence starting with a space, or empty.</returns>
    private string OfferToDelete(string path, SourceSnapshot read)
    {
        if (read.Matches(path))
        {
            _leftover = read;
            DeleteWarning = GitRepository.Find(path) is { } repository
                ? $"{OverwriteWarning} It is inside the git repository at {repository}, and deleting it does not remove it from git history: " +
                    "if it was ever committed, its values are in the repository and every clone, so treat them as leaked. git log --oneline -- <path> there shows whether it was."
                : OverwriteWarning;
            Leftover = path;
            return string.Empty;
        }

        return File.Exists(path)
            ? $" {path} changed after keypaste read it, so what it holds now was not imported, and it was left in place."
            : string.Empty;
    }

    /// <summary>Deletes the imported file, only while it still holds what the preview read.</summary>
    [RelayCommand(CanExecute = nameof(IsOfferingDelete))]
    private void DeleteSource()
    {
        if (_leftover is not { } read)
        {
            return;
        }

        var path = Leftover;
        EndOffer();

        var outcome = read.DeleteIfUnchanged(path, out var detail);
        var why = detail is null ? string.Empty : $" ({detail})";

        switch (outcome)
        {
            case SourceCleanup.Deleted:
                _announce($"Deleted {path}.", ToastTone.Success);
                return;

            case SourceCleanup.Missing:
                _announce($"{path} was already gone, so nothing was deleted.", ToastTone.Information);
                return;

            case SourceCleanup.Stranded:
                _report($"{path} could not be removed: the file keypaste read is now at {detail} and still holds the values. Delete it yourself when you are ready.");
                return;

            case SourceCleanup.Unreadable:
                _report($"{path} was not deleted: keypaste could not check that it still holds what was imported{why}. It may still hold the values, so delete it yourself once you have checked it.");
                return;

            default:
                _report($"{path} was not deleted: it changed after keypaste read it, so what it holds now was not imported. Import it again to bring that in.");
                return;
        }
    }

    private void EndOffer()
    {
        _leftover = null;
        Leftover = string.Empty;
        DeleteWarning = string.Empty;
    }

    /// <summary>The project and environment imported into, as the screen names them.</summary>
    private string Where => $"{EntryNameSanitizer.Sanitize(_project).Text}/{_planned}";

    /// <summary>What importing does to one key and on which entry, never its value.</summary>
    private static string Describe(EnvKeyWrite key, EnvWritePlan plan) => key.Change switch
    {
        EnvWriteChange.New when plan.CreatesHome && key.Entry == plan.Home => $"new on {ApprovalPrompt.Shown(key.Entry)}, which is created",
        EnvWriteChange.New => $"new on {ApprovalPrompt.Shown(key.Entry)}",
        EnvWriteChange.Replaces => $"replaces the value on {ApprovalPrompt.Shown(key.Entry)}, which keeps it in history",
        _ => "unchanged",
    };

    private static string NotesOf(DotEnvDocument document) => NotesOf(document.Notes);

    /// <summary>What reading a <c>.env</c> interpreted, as a preview says it under its names.</summary>
    internal static string NotesOf(IReadOnlyList<DotEnvNote> read)
    {
        var comments = string.Join(", ", read.Where(n => n.Kind == DotEnvNoteKind.InlineCommentRemoved).Select(n => n.Key));
        var literal = string.Join(", ", read.Where(n => n.Kind == DotEnvNoteKind.LiteralInterpolation).Select(n => n.Key));
        List<string> notes = [];

        if (comments.Length > 0)
        {
            notes.Add($"A trailing ' #' comment was removed from {comments}; quote the value if the '#' was part of it.");
        }

        if (literal.Length > 0)
        {
            notes.Add($"Values are stored exactly as written; ${{...}} is not expanded in {literal}.");
        }

        return DisplayTextSanitizer.Sanitize(string.Join(" ", notes), 2048).Text;
    }
}
