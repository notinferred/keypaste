using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// A project's values: every environment, or the one in view. A cell is changed in place, and every change waits, marked, until one
/// Save writes them all in one edit of the vault.
/// </summary>
/// <remarks>
/// What is typed is held as every typed secret is (<see cref="SecretField"/>) and cleared when it is saved, discarded or left. A lock saves
/// nothing: a value half typed when the owner walked away is not one they chose, so it is cleared and the next unlock says what was lost.
/// </remarks>
internal sealed partial class ProjectTableViewModel : ObservableObject, IDisposable
{
    private readonly AppVaultSession _session;
    private readonly SessionLifetime? _unlock;
    private ClipboardCountdown _clipboard;
    private ProjectTableActions _actions;
    private readonly ValueMarks _marks = new();
    private readonly RevealTime _changesShown;
    // Rows a filter would drop once they are filled in stay until the filter is chosen again, so a row never leaves under the hand.
    private readonly HashSet<string> _staying = new(StringComparer.Ordinal);
    private static readonly string[] _starting = [EnvProfileNames.Default, "prod"];

    private List<TableKeyRow> _keys = [];

    // The order the keys were in before a save, which reading them again keeps.
    private List<string>? _placed;
    private (string From, string To)? _renamed;
    private bool _isUnmade;
    private bool _disposed;

    internal ProjectTableViewModel(AppVaultSession session, ClipboardCountdown clipboard, string project, ProjectTableActions actions)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(actions);

        _session = session;
        _unlock = session.Lifetime;
        _clipboard = clipboard;
        _actions = actions;
        _changesShown = new RevealTime(session.Clock, HideChanges);
        Project = project;
        DroppedEdit = DroppedEdit.Of(session.Identity, DisplayName);
        VaultChanges.Follow(AddKeyCommand);
        VaultChanges.Follow(ClearCommand);
        VaultChanges.Follow(GenerateCommand);
        VaultChanges.Follow(PasteCommand);
        VaultChanges.Follow(RemoveKeyCommand);
        _inView = Read(vault => ProjectsInView.Read(vault, Project, session.Home), null);
        Load();
    }

    /// <summary>Whether the project's vault can be changed, and the commands that change it.</summary>
    internal VaultChanges VaultChanges => _session.Changes;

    private bool VaultTakesChanges => VaultChanges.Allowed;

    /// <summary>Draws every cell and folder again once the vault can be changed or no longer can.</summary>
    internal void TellVaultChanges()
    {
        foreach (var key in _keys)
        {
            key.Say();
        }

        OnPropertyChanged(string.Empty);
    }

    /// <summary>Goes on, with all that is unsaved in it, on the screen that replaces its own.</summary>
    /// <param name="clipboard">That screen's clipboard.</param>
    /// <param name="actions">What it asks of that screen.</param>
    internal void MoveTo(ClipboardCountdown clipboard, ProjectTableActions actions)
    {
        _clipboard = clipboard;
        _actions = actions;

        NewKey?.MoveTo(clipboard);

        foreach (var typed in Drafts().Select(draft => draft.Value).OfType<SecretField>())
        {
            typed.MoveTo(clipboard);
        }
    }

    /// <summary>The vault it is in.</summary>
    internal AppVaultSession Session => _session;

    /// <summary>The unlock it was opened under, whose vault alone it reads and writes.</summary>
    internal SessionLifetime? Unlock => _unlock;

    /// <summary>Whether that unlock has ended, though the vault, or another, may be open again since.</summary>
    internal bool IsLockedOut => _unlock is null || _session.UnlockedFor(_unlock) is null;

    private T Read<T>(Func<Vault, T> read, T locked) => _session.ReadFor(_unlock, read, locked);

    internal string Project { get; private set; }

    internal string DisplayName => EntryNameSanitizer.Sanitize(Project).Text;

    internal TimeProvider Clock => _session.Clock;

    internal ClipboardCountdown Clipboard => _clipboard;

    internal IReadOnlyList<string> Environments { get; private set; } = [];

    /// <summary>The environments with a column: every one, or the one in view.</summary>
    internal IReadOnlyList<string> Shown => InView is { } environment ? [environment] : Environments;

    /// <summary>The keys the search and the filter leave.</summary>
    internal IReadOnlyList<TableKeyRow> Rows { get; private set; } = [];

    /// <summary>Raised when the columns or the rows are others; a cell says its own changes.</summary>
    internal event EventHandler? LayoutChanged;

    internal IReadOnlyList<TableKeyRow> Keys => _keys;

    /// <summary>Whether there is nothing yet, where the page asks for a .env instead.</summary>
    internal bool IsEmpty => _keys.Count == 0 && NewKey is null && Query.Length == 0;

    internal bool ShowsTable => !IsEmpty;

    internal int LongestName => Math.Max(_keys.Select(key => key.ShownName.Length).DefaultIfEmpty().Max(), NewKey?.Name.Length ?? 0);

    [ObservableProperty]
    internal partial string Query { get; set; } = string.Empty;

    partial void OnQueryChanged(string value)
    {
        _staying.Clear();
        Arrange();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsMissing), nameof(ShowsSame))]
    internal partial TableFilter Filter { get; private set; }

    internal bool ShowsMissing => Filter == TableFilter.Missing;

    internal bool ShowsSame => Filter == TableFilter.SameSecret;

    /// <summary>Has only the keys a filter finds show, or every key again when it is on already.</summary>
    [RelayCommand]
    internal void Choose(TableFilter filter)
    {
        EndEdit();
        _staying.Clear();
        Filter = Filter == filter ? TableFilter.None : filter;
        Arrange();
    }

    internal int MissingCount => _keys.Count(key => IsMissing(key));

    internal string MissingLabel => HasMissing ? UseText.MissingKeys(MissingCount) : Strings.ValueMissing;

    internal bool HasMissing => MissingCount > 0;

    /// <summary>Whether Missing would leave some keys out, or is on.</summary>
    internal bool OffersMissing => HasSeveral && (ShowsMissing || (HasMissing && (IsAll || MissingCount < _keys.Count)));

    internal int SameCount => _keys.Count(HasSame);

    internal string SameLabel => SameCount > 0 ? UseText.SameSecret(SameCount) : Strings.SameSecret;

    /// <summary>Whether Same secret, which compares environments, would find any, or is on.</summary>
    internal bool OffersSame => IsAll && (ShowsSame || SameCount > 0);

    private static bool HasSame(TableKeyRow key) => !key.IsRemoved && key.Cells.Any(cell => cell.SameAs.Count > 0);

    internal bool HasSeveral => Environments.Count > 1;

    private string? _inView;

    /// <summary>The environment in view, or null while every one is. One that is alone, or in a project with no key, is always in view, as every one of them would say nothing more.</summary>
    internal string? InView => _inView is { } environment && Environments.Contains(environment, StringComparer.Ordinal) ? environment : OffersAll || Environments.Count == 0 ? null : Environments[0];

    /// <summary>Whether every environment can be in view.</summary>
    internal bool OffersAll => HasSeveral && (_keys.Count > 0 || NewKey is not null);

    /// <summary>Whether every environment is in view.</summary>
    internal bool IsAll => InView is null;

    /// <summary>Whether the window is narrow.</summary>
    internal bool IsNarrow
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                Arrange();
            }
        }
    }

    /// <summary>Puts one environment in view, or every one, and keeps it as what this project opens on here.</summary>
    /// <param name="environment">The environment, or null for every one.</param>
    [RelayCommand]
    internal void Open(string? environment)
    {
        EndEdit();
        HideRevealed();
        _inView = environment;
        OpenedKey = null;

        KeepInView();
        Arrange();
    }

    private void KeepInView() => Read(vault => { ProjectsInView.Keep(vault, Project, InView, _session.Home); return true; }, false);

    /// <summary>What says the environment in view has nothing in it while another has, or null.</summary>
    internal string? NoValuesYet => HasSeveral && InView is { } environment && MissingIn(environment) == _keys.Count(key => !key.IsRemoved) && CopyValuesViewModel.SourcesFor(this, environment).Any() ? UseText.NoValuesYet(EntryNameSanitizer.Sanitize(environment).Text) : null;

    internal bool HasNoValuesYet => NoValuesYet is not null;

    /// <summary>The key open under its row while every environment is in view, or null.</summary>
    internal string? OpenedKey { get; private set; }

    /// <summary>Opens a key under its row, or closes it; one is open at a time.</summary>
    internal void ToggleKey(TableKeyRow row)
    {
        var opens = OpenedKey != row.Name;
        EndEdit();
        HideRevealed();
        OpenedKey = opens ? row.Name : null;
        Arrange();
    }

    /// <summary>Puts every environment in view with one key open.</summary>
    /// <param name="key">The key.</param>
    internal void OpenInAll(string key)
    {
        if (!IsAll)
        {
            Open(null);
        }

        if (OpenedKey != key && Find(key) is { } row)
        {
            ToggleKey(row);
        }
    }

    /// <summary>The .env files here that keep an environment.</summary>
    internal IReadOnlyList<string> KeptIn(string environment) => _actions.KeptIn(environment);

    [RelayCommand]
    private void ShowFolders() => _actions.ShowFolders();

    /// <summary>Has the headings say which .env files here keep the environment in view now.</summary>
    internal void TellFolders() => LayoutChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>How many keys an environment lacks.</summary>
    internal int MissingIn(string environment) => _keys.Count(key => !key.IsRemoved && !key[environment].HasValue);

    /// <summary>Why nothing shows under the filter or the search, or null.</summary>
    internal string? Nothing =>
        Rows.Count > 0 || NewKey is not null ? null
        : Query.Trim() is { Length: > 0 } query ? UseText.NoKeyMatches(EntryNameSanitizer.Sanitize(query).Text)
        : Filter == TableFilter.Missing ? Strings.NothingIsMissing
        : Filter == TableFilter.SameSecret ? Strings.NoSecretIsTheSame
        : null;

    internal bool HasNothing => Nothing is not null;

    /// <summary>Whether nothing showing is good news.</summary>
    internal bool NothingIsGood => HasNothing && Query.Trim().Length == 0;

    /// <summary>The key a search that found nothing could add, or null.</summary>
    internal string? OfferedName => HasNothing && Filter == TableFilter.None && EnvConvention.IsValidKey(Query.Trim(), out _) ? Query.Trim().ToUpperInvariant() : null;

    internal bool OffersName => OfferedName is not null;

    internal string? OfferedNameLabel => OfferedName is { } name ? UseText.AddKeyNamed(name) : null;

    internal bool OffersAllKeys => HasNothing && !OffersName;

    [RelayCommand]
    private void ShowAllKeys()
    {
        _staying.Clear();
        Filter = TableFilter.None;
        Query = string.Empty;
        Arrange();
    }

    /// <summary>Reads the table again. What is typed and not saved stays where its key and environment still are.</summary>
    internal void Reload()
    {
        if (_disposed)
        {
            return;
        }

        if (_show is not null)
        {
            ShowWritten();
            return;
        }

        // What a save has put in the open vault is taken out again if it fails, so what is typed is not matched with it until the save has ended.
        if (IsSaving || _held is not null)
        {
            _readsAfterSaving = true;
            return;
        }

        Load();
    }

    private bool _readsAfterSaving;
    private TaskCompletionSource? _held;

    /// <summary>Puts reading the table and writing it off while the project or an environment is renamed or taken out, until <see cref="LetGo"/>, since a read between the write and its answer finds a name gone that what is typed still has, and a save would write under it.</summary>
    internal void Hold()
    {
        ShowWritten();
        _held ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // Ends when no rename or removal is being written, so what is written next goes under the name there is then.
    private Task RenamedAsync() => _held?.Task ?? Task.CompletedTask;

    internal void LetGo()
    {
        var held = _held;
        _held = null;

        if (_readsAfterSaving)
        {
            Reload();
        }

        held?.TrySetResult();
    }

    /// <summary>Reads the table again, bringing back rows let go of before with what is unsaved in them.</summary>
    private void Load(IReadOnlyList<TableKeyRow>? broughtBack = null)
    {
        var ahead = Interlocked.Exchange(ref _ahead, null);

        if (Read<ProjectTable?>(vault => ahead?.For(vault) ?? ReadTable(vault, Project), null) is not { } table)
        {
            return;
        }

        _missing = table.Missing;
        _readsAfterSaving = false;
        _leaving = [];
        Loosening = null;
        var placed = _placed ?? [.. _keys.Select(key => key.Name)];
        _placed = null;
        List<TableKeyRow> before = [.. _keys, .. broughtBack ?? []];
        var wasUnmade = _isUnmade;
        _isUnmade = table.Environments.Count == 0;
        var held = _isUnmade ? _starting : table.Environments;

        // An environment taken out since stays while something typed for it isn't saved.
        List<string> typedIn = [.. before.Where(row => !row.IsRemoved).SelectMany(row => row.Cells).Where(cell => cell.Draft is { Value: not null }).Select(cell => cell.Environment).Concat(NewKey?.TypedIn ?? []).Select(EnvironmentNow).Except(held, StringComparer.Ordinal).Except(_added, StringComparer.Ordinal)];
        _added.AddRange(typedIn);
        Environments = [.. held.Concat(_added.Except(held, StringComparer.Ordinal))];
        NewKey?.Follow(Environments, _renamed);
        List<TableKeyRow> loaded = [.. table.Keys.Select(key => Row(key, isNew: false))];

        var byName = loaded.ToDictionary(row => row.Name, StringComparer.Ordinal);

        foreach (var old in before)
        {
            if (byName.TryGetValue(old.Name, out var row))
            {
                Carry(old, row);
            }
            else if (old.IsNew || (!old.IsRemoved && old.Cells.Any(cell => cell.Draft is { Value: not null })))
            {
                var kept = Row(new ProjectTableKey(old.Name, false, []), isNew: true);
                Carry(old, kept);
                loaded.Add(kept);
                byName[kept.Name] = kept;
            }
            else
            {
                Drop(old);
            }
        }

        // A key keeps its place while the table is open, and one that arrives goes first, where it is seen.
        var places = placed.Index().DistinctBy(place => place.Item, StringComparer.Ordinal).ToDictionary(place => place.Item, place => place.Index, StringComparer.Ordinal);
        _keys = placed.Count == 0 ? loaded : [.. loaded.OrderBy(row => places.GetValueOrDefault(row.Name, -1))];
        FollowEdit();
        _keys.ForEach(row => row.Say());

        // A project gets the ID this is kept by as it is first saved.
        if (wasUnmade && !_isUnmade)
        {
            KeepInView();
        }

        Arrange();
    }

    private ProjectTable ReadTable(Vault vault, string project) => ProjectTable.Read(vault, project, _marks, TimeProvider.System);

    // The table as a write left it, read on the write's own thread so the window never stands still for it, until the next reading or the table closes.
    private ReadAhead<ProjectTable>? _ahead;

    /// <summary>What reads the table ahead at the end of a write under the name the project has now.</summary>
    internal Action<Vault> ReadsAhead()
    {
        var project = Project;
        return vault =>
        {
            // A page that closed shows nothing, and has no key left to mark values with.
            if (Volatile.Read(ref _disposed))
            {
                return;
            }

            if (ReadAhead<ProjectTable>.Of(vault, now => ReadTable(now, project)) is { } ahead)
            {
                Interlocked.Exchange(ref _ahead, ahead);
            }

            // Closed meanwhile, as by a lock.
            if (Volatile.Read(ref _disposed))
            {
                _ahead = null;
            }
        };
    }

    // What each environment holds of a key the project lacks, for the cells of one being added.
    private IReadOnlyDictionary<string, ProjectTableCell> _missing = new Dictionary<string, ProjectTableCell>(StringComparer.Ordinal);

    private TableKeyRow Row(ProjectTableKey key, bool isNew) => new(
        this,
        key with { Cells = [.. Environments.Select(environment => key.Cells.FirstOrDefault(cell => string.Equals(cell.Environment, environment, StringComparison.Ordinal)) ?? _missing.GetValueOrDefault(environment) ?? new ProjectTableCell(environment))] },
        isNew);

    /// <summary>Whether the vault has the environment, rather than only an unsaved change that adds it.</summary>
    internal bool IsSaved(string environment) => !_isUnmade && !_added.Contains(environment);

    /// <summary>Lets go of what is typed in an environment the person took out here.</summary>
    internal void Leave(string environment)
    {
        ShowWritten();

        foreach (var cell in _keys.SelectMany(key => key.Cells).Where(cell => cell.Environment == environment))
        {
            cell.Put(null);
        }

        NewKey?.Leave(environment);
    }

    /// <summary>Follows the project's new name once it is saved, with all that is unsaved here.</summary>
    internal void ProjectRenamed(string to)
    {
        _ahead = null;
        Project = to;
        DroppedEdit = DroppedEdit.Of(_session.Identity, DisplayName);
    }

    /// <summary>Follows an environment's new name once it is saved: what is typed in it, and whether it is in view.</summary>
    internal void Renamed(string from, string to)
    {
        _inView = _inView == from ? to : _inView;
        _renamed = (from, to);
        Load();
        _renamed = null;
    }

    private void Carry(TableKeyRow old, TableKeyRow row)
    {
        foreach (var cell in old.Cells.Where(cell => cell.Draft is not null))
        {
            if (In(row, cell) is { } same)
            {
                same.Put(cell.Release());

                // A key or an environment that is gone is listed as a new one, so what is typed there replaces nothing.
                if ((row.IsNew && !old.IsNew) || !_missing.ContainsKey(same.Environment))
                {
                    same.TakeAsSeen();
                }
            }
        }

        Drop(old);

        if (old.IsRemoved)
        {
            row.Remove(true);
        }
    }

    // The cell of a row read again that is where another was.
    private TableCell? In(TableKeyRow? row, TableCell cell) => row?.Cells.FirstOrDefault(other => other.Environment == EnvironmentNow(cell.Environment));

    private string EnvironmentNow(string environment) => _renamed is { } renamed && renamed.From == environment ? renamed.To : environment;

    /// <summary>The cell where one held since is now, as reading the table again makes each anew; null when it is gone.</summary>
    private TableCell? Now(TableCell cell) => In(Find(cell.Row.Name), cell);

    private static void Drop(TableKeyRow row)
    {
        foreach (var cell in row.Cells)
        {
            cell.Put(null);
        }
    }

    private bool IsMissing(TableKeyRow key) => !key.IsRemoved && Shown.Any(environment => !key[environment].HasValue);

    private bool Fits(TableKeyRow key) => Filter switch
    {
        _ when _staying.Contains(key.Name) => true,
        TableFilter.Missing => IsMissing(key),
        TableFilter.SameSecret => HasSame(key),
        _ => true,
    };

    private bool Matches(TableKeyRow key, string query) =>
        query.Length == 0 || key.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Shown.Any(environment => key[environment].Plain?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>Works out what shows, and tells the drawing.</summary>
    private void Arrange()
    {
        if (_disposed)
        {
            return;
        }

        // What depended on something that is gone goes with it.
        if ((Filter == TableFilter.Missing && !HasSeveral) || (Filter == TableFilter.SameSecret && !IsAll))
        {
            _staying.Clear();
            Filter = TableFilter.None;
        }

        SaveProblem = HasChanges ? SaveProblem : null;
        ReadLoosening();
        var query = Query.Trim();
        Rows = [.. _keys.Where(key => Matches(key, query) && Fits(key))];
        OpenedKey = IsAll && Rows.Any(row => row.Name == OpenedKey && !row.IsRemoved) ? OpenedKey : null;
        OnPropertyChanged(string.Empty);
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A key's row, whether or not it shows, or null.</summary>
    internal TableKeyRow? Find(string key) => _keys.Find(row => string.Equals(row.Name, key, StringComparison.Ordinal));

    /// <summary>A key's cell in an environment as the vault has it, or null when the vault has no such key.</summary>
    internal TableCell? SavedCell(string key, string environment) => Find(key) is { IsNew: false } row ? row.Cells.FirstOrDefault(cell => string.Equals(cell.Environment, environment, StringComparison.Ordinal)) : null;

    /// <summary>The saved keys an environment lacks and another has, which a .env that holds it lacks too.</summary>
    internal IReadOnlyList<string> NotIn(string environment) =>
        [.. _keys.Where(key => !key.IsNew && key.Cells.Any(cell => cell.Saved.HasValue) && SavedCell(key.Name, environment) is not { Saved: { HasValue: true, IsOnSeveralItems: false } }).Select(key => key.Name)];

    internal string MarkOf(SecretField value)
    {
        var mark = string.Empty;
        value.Meets(text =>
        {
            mark = _marks.Of(text);
            return true;
        });
        return mark;
    }

    internal string? ReadSaved(TableCell cell) => Read(vault => ProjectTable.ReadValue(vault, Project, cell.Row.Name, cell.Environment), null);

    internal Task<bool> CopyCountedAsync(TableCell cell, Func<Task<bool>> copy) =>
        (cell.Login?.Item ?? cell.Saved.Source?.HeldBy) is { } item ? _actions.CopyCounted(item, copy) : copy();

    /// <summary>Copies a value under the clipboard's countdown, with its placeholders filled in from its item's own fields.</summary>
    /// <param name="cell">The cell.</param>
    [RelayCommand]
    internal async Task CopyAsync(TableCell? cell)
    {
        if (cell is { HasValue: true, NeedsAChoice: false } && Given(cell, "copied") is { } value)
        {
            await CopyCountedAsync(cell, () => _clipboard.CopyAsync(value, cell.Row.ShownName)).ConfigureAwait(true);
        }
    }

    /// <summary>What a cell gives as its item's page would, a one-time code its current code, or null once why it gives nothing was reported.</summary>
    /// <param name="cell">The cell.</param>
    /// <param name="refused">What then doesn't happen to it.</param>
    internal string? Given(TableCell cell, string refused)
    {
        PlaceholderFill? given;

        try
        {
            given = Read(
                vault => cell.Draft is not { } draft ? ProjectTable.Give(vault, Project, cell.Row.Name, cell.Environment, Clock.GetUtcNow())
                    : draft.Value?.Compose() is { } value ? ProjectTable.GiveUnsaved(vault, value, cell.Type, draft.Login?.Field ?? cell.Row.Name, draft.Login?.Item, Clock.GetUtcNow())
                    : null,
                null);
        }
        catch (VaultException e)
        {
            _actions.Report(e.Message);
            return null;
        }

        if (given?.Refusal is { } refusal)
        {
            // A type that gives nothing isn't something to correct.
            var correct = FieldRelease.Reaches(cell.Type) ? " Edit the item so keypaste can fill it in." : string.Empty;
            _actions.Report(DisplayTextSanitizer.Sanitize($"{cell.Row.ShownName} {refusal}, so it was not {refused}.").Text + correct);
            return null;
        }

        if (given?.Value is not { } leaves)
        {
            _actions.Report("That value could not be read. The vault may have locked: unlock it, then try again.");
            return null;
        }

        return leaves;
    }

    /// <summary>A login's field's type as the vault decides it for a saved value; a reference, which gives nothing, once the field is gone.</summary>
    internal FieldType TypeOf(ProjectLogin login) => Read<FieldType?>(
        vault => ReadField(vault, login) is null ? null
            : FieldNameRules.IsStandard(login.Field) ? FieldType.Secret
            : vault.TypeOfCustom(login.Item, login.Field),
        null) ?? FieldType.Reference;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        EndEdit();
        _disposed = true;
        _leaveDiscarded?.Invoke();
        NewKey?.Dispose();
        _keys.ForEach(Drop);
        _keys = [];
        Rows = [];
        Interlocked.Exchange(ref _ahead, null);
        _marks.Dispose();
    }
}
