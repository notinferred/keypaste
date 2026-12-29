using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// A project as one table: its keys down and its environments across. A cell is changed in place, and every change waits, marked, until one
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
    private readonly HashSet<string> _hidden = new(StringComparer.Ordinal);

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
        VaultChanges.Follow(NameEnvironmentCommand);
        VaultChanges.Follow(PasteCommand);
        VaultChanges.Follow(RemoveKeyCommand);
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
    /// <param name="environmentMenu">What that screen adds to an environment's menu.</param>
    internal void MoveTo(ClipboardCountdown clipboard, ProjectTableActions actions, Func<string, IReadOnlyList<TableMenuChoice>> environmentMenu)
    {
        _clipboard = clipboard;
        _actions = actions;
        EnvironmentMenu = environmentMenu;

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

    /// <summary>The environments with a column, in the table's order.</summary>
    internal IReadOnlyList<string> Shown => Only is { } only ? [only] : [.. Environments.Where(environment => !_hidden.Contains(environment))];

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
    [NotifyPropertyChangedFor(nameof(ShowsAll), nameof(ShowsMissing), nameof(ShowsSame))]
    internal partial TableFilter Filter { get; private set; }

    internal bool ShowsAll => Filter == TableFilter.All;

    internal bool ShowsMissing => Filter == TableFilter.Missing;

    internal bool ShowsSame => Filter == TableFilter.SameSecret;

    [RelayCommand]
    internal void Choose(TableFilter filter)
    {
        EndEdit();
        _staying.Clear();
        Filter = filter;
        Arrange();
    }

    internal int MissingCount => _keys.Count(key => IsMissing(key));

    internal string MissingLabel => HasMissing ? UseText.MissingKeys(MissingCount) : Strings.ValueMissing;

    internal bool HasMissing => MissingCount > 0;

    internal bool HasSeveral => Environments.Count > 1;

    /// <summary>The environment shown alone: the one chosen, or in a narrow window the first until another is.</summary>
    internal string? Only => _only is { } only && Environments.Contains(only, StringComparer.Ordinal) ? only : IsNarrow && Environments.Count > 0 ? Environments[0] : null;

    private string? _only;

    /// <summary>Whether the header switches between environments instead of heading a column each.</summary>
    internal bool HasTabs => Only is not null && Environments.Count > 1;

    /// <summary>Whether the window has room for one environment only.</summary>
    internal bool IsNarrow
    {
        get;
        set
        {
            if (field != value)
            {
                EndEdit();
                field = value;
                Arrange();
            }
        }
    }

    internal bool IsColumnHidden(string environment) => _only is { } only ? !string.Equals(only, environment, StringComparison.Ordinal) : _hidden.Contains(environment);

    internal string EnvironmentsLabel =>
        _only is not null ? UseText.EnvironmentsShown(1, Environments.Count)
        : _hidden.Count > 0 ? UseText.EnvironmentsShown(Environments.Count - _hidden.Count, Environments.Count)
        : Strings.AllEnvironments;

    [RelayCommand]
    internal void ShowOnly(string? environment)
    {
        EndEdit();
        _only = environment;
        Arrange();
    }

    [RelayCommand]
    internal void ShowEvery()
    {
        EndEdit();
        _only = null;
        _hidden.Clear();
        Arrange();
    }

    /// <summary>Hides or shows one environment's column; the last one in view stays.</summary>
    /// <param name="environment">The environment.</param>
    [RelayCommand]
    internal void ToggleColumn(string environment)
    {
        EndEdit();
        HashSet<string> hidden = _only is { } only ? [.. Environments.Where(each => each != only)] : [.. _hidden];

        if (!hidden.Remove(environment))
        {
            hidden.Add(environment);
        }

        if (hidden.Count < Environments.Count)
        {
            _only = null;
            _hidden.Clear();
            _hidden.UnionWith(hidden);
        }

        Arrange();
    }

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
    internal string? OfferedName => HasNothing && Filter == TableFilter.All && EnvConvention.IsValidKey(Query.Trim(), out _) ? Query.Trim().ToUpperInvariant() : null;

    internal bool OffersName => OfferedName is not null;

    internal string? OfferedNameLabel => OfferedName is { } name ? UseText.AddKeyNamed(name) : null;

    internal bool OffersAllKeys => HasNothing && !OffersName;

    [RelayCommand]
    private void ShowAllKeys()
    {
        _staying.Clear();
        Filter = TableFilter.All;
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
    internal void Hold() => _held ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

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
        if (Read<ProjectTable?>(vault => ProjectTable.Read(vault, Project, _marks, TimeProvider.System), null) is not { } table)
        {
            return;
        }

        _readsAfterSaving = false;
        _leaving = [];
        Loosening = null;
        var placed = _placed ?? [.. _keys.Select(key => key.Name)];
        _placed = null;
        List<TableKeyRow> before = [.. _keys, .. broughtBack ?? []];
        _isUnmade = table.Environments.Count == 0;
        var held = _isUnmade ? _starting : table.Environments;

        // An environment taken out since stays while something typed for it isn't saved.
        List<string> typedIn = [.. before.Where(row => !row.IsRemoved).SelectMany(row => row.Cells).Where(cell => cell.Draft is { Value: not null }).Select(cell => cell.Environment).Concat(NewKey?.TypedIn ?? []).Select(EnvironmentNow).Except(held, StringComparer.Ordinal).Except(_added, StringComparer.Ordinal)];
        _added.AddRange(typedIn);
        Environments = [.. held.Concat(_added.Except(held, StringComparer.Ordinal))];
        NewKey?.Follow(Environments, _renamed);
        List<TableKeyRow> loaded = [.. table.Keys.Select(key => Row(key, isNew: false))];

        foreach (var old in before)
        {
            if (loaded.Find(row => row.Name == old.Name) is { } row)
            {
                Carry(old, row);
            }
            else if (old.IsNew || (!old.IsRemoved && old.Cells.Any(cell => cell.Draft is { Value: not null })))
            {
                var kept = Row(new ProjectTableKey(old.Name, false, []), isNew: true);
                Carry(old, kept);
                loaded.Add(kept);
            }
            else
            {
                Drop(old);
            }
        }

        // A key keeps its place while the table is open, and one that arrives goes first, where it is seen.
        _keys = placed.Count == 0 ? loaded : [.. loaded.OrderBy(row => placed.IndexOf(row.Name))];
        FollowEdit();
        _keys.ForEach(row => row.Say());
        Arrange();
    }

    private TableKeyRow Row(ProjectTableKey key, bool isNew) => new(
        this,
        key with { Cells = [.. Environments.Select(environment => key.Cells.FirstOrDefault(cell => string.Equals(cell.Environment, environment, StringComparison.Ordinal)) ?? new ProjectTableCell(environment))] },
        isNew);

    /// <summary>Whether the vault has the environment, rather than only an unsaved change that adds it.</summary>
    internal bool IsSaved(string environment) => !_isUnmade && !_added.Contains(environment);

    /// <summary>Lets go of what is typed in an environment the person took out here.</summary>
    internal void Leave(string environment)
    {
        foreach (var cell in _keys.SelectMany(key => key.Cells).Where(cell => cell.Environment == environment))
        {
            cell.Put(null);
        }

        if (NewKey is { } adding && adding.Values.TryGetValue(environment, out var typed))
        {
            // A value for every environment is handed on before the one it was typed for is cleared.
            adding.Show([.. Shown.Concat(Environments).Where(other => other != environment)]);
            typed.Clear();
        }
    }

    /// <summary>Follows the project's new name once it is saved, with all that is unsaved here.</summary>
    internal void ProjectRenamed(string to)
    {
        Project = to;
        DroppedEdit = DroppedEdit.Of(_session.Identity, DisplayName);
    }

    /// <summary>Follows an environment's new name once it is saved: what is typed in it, and whether its column shows.</summary>
    internal void Renamed(string from, string to)
    {
        _only = _only == from ? to : _only;

        if (_hidden.Remove(from))
        {
            _hidden.Add(to);
        }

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
        TableFilter.SameSecret => Shown.Any(environment => key[environment].SameAs.Count > 0),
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

        NewKey?.Show(Shown);
        ReadLoosening();
        var query = Query.Trim();
        Rows = [.. _keys.Where(key => Matches(key, query) && Fits(key))];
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

    internal Task CopyCountedAsync(TableCell cell, Func<Task> copy) =>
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
        _marks.Dispose();
    }
}
