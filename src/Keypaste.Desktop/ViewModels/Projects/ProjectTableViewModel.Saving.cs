using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// Every unsaved change: what it is, the one Save that writes them, Discard, and Undo after either.
internal sealed partial class ProjectTableViewModel
{
    // Environments added here that hold nothing yet, each a change until it is saved.
    private readonly List<string> _added = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DiscardCommand), nameof(AddKeyCommand), nameof(CancelNewKeyCommand), nameof(ConfirmNewKeyCommand), nameof(ConfirmEnvironmentCommand))]
    internal partial bool IsSaving { get; private set; }

    internal bool CanChange => !IsSaving;

    // A command asked once would stay lit through a save that began since.
    partial void OnIsSavingChanged(bool value)
    {
        foreach (var change in Changes)
        {
            change.Undo.NotifyCanExecuteChanged();
        }
    }

    internal int ChangeCount => _added.Count + _keys.Sum(key => key.IsNew || key.IsRemoved ? 1 : key.Cells.Count(cell => cell.Draft is not null));

    internal bool HasChanges => ChangeCount > 0;

    /// <summary>Whether an environment's values here differ from the vault's: one changed, added or removed, or typed for a key not added yet.</summary>
    /// <param name="environment">The environment.</param>
    internal bool HoldsUnsavedIn(string environment) =>
        _keys.SelectMany(key => key.Cells).Any(cell => cell.Environment == environment && (cell.Row.IsRemoved ? cell.Saved.HasValue : cell.Draft is not null))
        || (NewKey is { } adding && adding.Values.ContainsKey(environment) && adding.ValueFor(environment).HasValue);

    internal string ChangesLabel => UseText.Changes(ChangeCount);

    /// <summary>Whether New key is what the page asks for next: not while something is open or waits to be saved.</summary>
    internal bool AsksForAKey => !HasChanges && NewKey is null && Editing is null;

    [ObservableProperty]
    internal partial bool ShowsChanges { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RevealChangesLabel))]
    internal partial bool RevealsChanges { get; private set; }

    internal string RevealChangesLabel => RevealsChanges ? Strings.HideValues : Strings.RevealValues;

    /// <summary>Each changed key, with its old and new values. Read only while the list is open.</summary>
    internal IReadOnlyList<TableChangeGroup> Changes { get; private set; } = [];

    internal bool ChangesHoldSecrets => Changes.Any(change => change.IsHidden);

    partial void OnShowsChangesChanged(bool value)
    {
        if (value)
        {
            EndEdit();
        }
        else
        {
            RevealsChanges = false;
        }

        ReadChanges();
    }

    [RelayCommand]
    private void CloseChanges() => ShowsChanges = false;

    partial void OnRevealsChangesChanged(bool value) => _changesShown.Run(value);

    /// <summary>Raised as every value shown for the project is to hide.</summary>
    internal event Action? Hiding;

    /// <summary>Hides every value shown beside another here, as the window is left or another shown value hides.</summary>
    internal void HideRevealed()
    {
        HideChanges();
        Hiding?.Invoke();
    }

    /// <summary>Shows the secrets among the changes, until the list closes or as long as a revealed value shows anywhere.</summary>
    [RelayCommand]
    internal void RevealChanges()
    {
        RevealsChanges = !RevealsChanges;
        ReadChanges();
    }

    internal void HideChanges()
    {
        if (RevealsChanges)
        {
            RevealsChanges = false;
            ReadChanges();
        }
    }

    private void ReadChanges()
    {
        Changes = !ShowsChanges ? [] :
        [
            .. _added.Select(added => new TableChangeGroup(EntryNameSanitizer.Sanitize(added).Text, Strings.NewEnvironment, false, [], new RelayCommand(() => UndoEnvironment(added), () => !IsSaving))),
            .. _keys.Where(key => key.IsChanged).Select(key => new TableChangeGroup(
                key.ShownName,
                key.IsNew ? Strings.KeyIsNew : key.IsRemoved ? Strings.KeyIsRemoved : null,
                key.IsHidden,
                key.IsRemoved ? [] : [.. key.Cells.Where(cell => cell.Draft is not null).Select(cell => new TableChangeLine(cell.ShownEnvironment, Before(cell), After(cell)))],
                new RelayCommand(() => UndoKey(key), () => !IsSaving))),
        ];
        OnPropertyChanged(nameof(Changes));
        OnPropertyChanged(nameof(ChangesHoldSecrets));

        TableValue Before(TableCell cell) => !cell.Saved.HasValue ? TableValue.Missing
            : cell.Saved.IsHidden && !(RevealsChanges && FieldRelease.GivesStored(cell.Saved.Type)) ? new TableValue(Mask.Stored, cell.Saved.MoreLines, true, false)
            : TableValue.Of(ReadSaved(cell), cell.Saved.IsHidden, reveals: true);

        TableValue After(TableCell cell) => !cell.HasValue ? TableValue.Missing
            : cell.IsHidden && !(RevealsChanges && FieldRelease.GivesStored(cell.Type)) ? new TableValue(Mask.Stored, cell.MoreLines, true, false)
            : TableValue.Of(cell.Read(), cell.IsHidden, reveals: true);
    }

    // What Loosening was last read for, as it is read from the vault and typing asks again at each character.
    private IReadOnlyList<ProjectTableChange> _leaving = [];

    /// <summary>The items the changes take out of an environment, and what that lets agents do, or null.</summary>
    internal string? Loosening { get; private set; }

    internal bool HasLoosening => Loosening is not null;

    private void ReadLoosening()
    {
        List<ProjectTableChange> leaving =
        [
            .. _keys.Where(key => key is { IsNew: false, IsChanged: true }).SelectMany(key => key.IsRemoved
                ? [new ProjectTableChange(ProjectTableChangeKind.RemoveKey, key.Name)]
                : key.Cells.Where(cell => cell is { Saved.HasValue: true, Draft: not null }).Select(Leaving).OfType<ProjectTableChange>()),
        ];

        if (!leaving.SequenceEqual(_leaving))
        {
            _leaving = leaving;
            Loosening = LooseningOf(leaving);
        }

        static ProjectTableChange? Leaving(TableCell cell) => cell.Draft! switch
        {
            { Value: null } => new(ProjectTableChangeKind.RemoveValue, cell.Row.Name, cell.Environment),
            { Login: { } login } => login.IsSameField(cell.Saved.Login) ? null : new(ProjectTableChangeKind.UseLogin, cell.Row.Name, cell.Environment, Login: login),
            _ => new(ProjectTableChangeKind.SetValue, cell.Row.Name, cell.Environment),
        };
    }

    /// <summary>What agents may then do with the items these changes take out of an environment, or null when no agent gets more.</summary>
    /// <param name="changes">The changes; their values aren't needed.</param>
    internal string? LooseningOf(IReadOnlyList<ProjectTableChange> changes)
    {
        var looser = changes.Count == 0 ? [] : Read(vault => _session.LooserOnceOut(vault, ProjectTableEdit.Leaving(vault, Project, changes)), []) ?? [];
        return looser.Count == 0 ? null : UseText.AgentsMayDoMoreWith([.. looser.Select(item => EntryNameSanitizer.Sanitize(item.Title).Text)]);
    }

    private void UndoEnvironment(string added)
    {
        _added.Remove(added);
        Environments = [.. Environments.Where(environment => environment != added)];
        Load();
        ShowsChanges &= HasChanges;
        ReadChanges();
    }

    private void UndoKey(TableKeyRow row)
    {
        EndEdit();

        if (row.IsNew)
        {
            RemoveKey(row);
        }
        else
        {
            Drop(row);
            row.Remove(false);
            Arrange();
        }

        ShowsChanges &= HasChanges;
        ReadChanges();
    }

    /// <summary>What Save would write, in the order it is written.</summary>
    private List<HeldChange> Pending()
    {
        List<HeldChange> changes = [.. Beginning(), .. _added.Select(added => new HeldChange(new ProjectTableChange(ProjectTableChangeKind.AddEnvironment, string.Empty, added)))];
        List<ProjectLogin> written = [];

        foreach (var key in _keys.Where(key => key.IsChanged))
        {
            if (key.IsRemoved)
            {
                changes.Add(new(new ProjectTableChange(ProjectTableChangeKind.RemoveKey, key.Name)));
                continue;
            }

            foreach (var cell in key.Cells.Where(cell => cell.Draft is not null))
            {
                switch (cell.Draft!)
                {
                    case { Value: null }:
                        changes.Add(new(new ProjectTableChange(ProjectTableChangeKind.RemoveValue, key.Name, cell.Environment)));
                        break;

                    // One login's value typed in several places is one change to that login.
                    case { ChangesLogin: true, Login: { } login } draft:
                        if (!written.Exists(login.IsSameField))
                        {
                            written.Add(login);
                            changes.Add(HeldChange.Writing(new(ProjectTableChangeKind.SetValue, key.Name, cell.Environment, Login: login), draft.Value!, _clipboard));
                        }

                        if (!login.IsSameField(cell.Saved.Login))
                        {
                            changes.Add(new(new ProjectTableChange(ProjectTableChangeKind.UseLogin, key.Name, cell.Environment, Login: login)));
                        }

                        break;

                    case { Login: { } login }:
                        changes.Add(new(new ProjectTableChange(ProjectTableChangeKind.UseLogin, key.Name, cell.Environment, Login: login)));
                        break;

                    case { Value: { } value }:
                        changes.Add(HeldChange.Writing(new(ProjectTableChangeKind.SetValue, key.Name, cell.Environment), value, _clipboard));
                        break;
                }
            }

            if (key.IsNew && !key.Cells.Any(cell => cell.HasValue))
            {
                changes.Add(new(new ProjectTableChange(ProjectTableChangeKind.KeepName, key.Name)));
            }
        }

        return changes;
    }

    // A project with nothing in it shows the environments it starts with, which the first save makes.
    internal List<HeldChange> Beginning() => _isUnmade ? [.. Environments.Except(_added, StringComparer.Ordinal).Select(environment => new HeldChange(new(ProjectTableChangeKind.AddEnvironment, string.Empty, environment)))] : [];

    /// <summary>Saves the environments a project starts with, for something other than a value to be kept for one of them.</summary>
    /// <returns>Whether the project is in the vault.</returns>
    internal async Task<bool> MakeAsync()
    {
        if (!_isUnmade)
        {
            return true;
        }

        if (await WriteAsync(Beginning(), Strings.RedoSave).ConfigureAwait(true) is null)
        {
            return false;
        }

        Load();
        _actions.ProjectsChanged();
        return true;
    }

    private bool CanSave => !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync() => await SaveAllAsync().ConfigureAwait(true);

    private Task<bool>? _saving;

    /// <summary>Writes every change in one edit of the vault, or waits for the save already running.</summary>
    /// <returns>Whether nothing is left unsaved.</returns>
    internal Task<bool> SaveAllAsync() => _saving is { IsCompleted: false } running ? running : _saving = WriteAllAsync();

    private async Task<bool> WriteAllAsync()
    {
        await RenamedAsync().ConfigureAwait(true);

        EndEdit();

        if (NewKey is { } adding && !adding.IsBlank && !FinishNewKey())
        {
            return false;
        }

        if (!HasChanges)
        {
            return true;
        }

        IsSaving = true;
        var count = ChangeCount;
        var changes = Pending();
        var taken = _taken = new Taken([.. _added], [.. _keys.Where(key => key.IsNew || key.IsRemoved).Select(key => key.Name)], Drafts().ToHashSet());
        HashSet<string> reached = [.. _keys.Where(key => key.IsChanged).SelectMany(key => key.IsRemoved ? Environments : key.Cells.Where(cell => cell.Draft is not null).Select(cell => cell.Environment))];

        try
        {
            if (await WriteAsync(changes, Strings.RedoSave).ConfigureAwait(true) is not { } undo)
            {
                return false;
            }

            ShowsChanges = false;

            // The vault may have locked on the way, with everything here cleared.
            if (!_disposed)
            {
                Forget(taken);
                Load();
            }

            var offer = Undoing(undo);
            SayWritten(UseText.SavedChanges(count), await _actions.Saved(reached).ConfigureAwait(true), offer);
            _actions.ProjectsChanged();
            return !HoldsWork;
        }
        finally
        {
            changes.ForEach(change => change.Dispose());
            _taken = null;
            EndSaving();
        }
    }

    /// <summary>Writes changes as one edit and answers what takes them back, or null with the problem said.</summary>
    internal async Task<IReadOnlyList<HeldChange>?> WriteAsync(IReadOnlyList<HeldChange> changes, string redo)
    {
        await RenamedAsync().ConfigureAwait(true);
        var project = Project;
        IReadOnlyList<HeldChange> undo = [];
        IReadOnlyList<string> stuck = [], left = [], recreated = [];
        var clipboard = _clipboard;
        _undoRefused = null;

        try
        {
            var write = await _session.WriteForAsync(
                _unlock,
                vault =>
                {
                    var standing = HeldChange.Standing(vault, project, changes, out left);

                    recreated = [.. standing.Where(change => change.Recreates).Select(change => change.Shape.Key).Distinct(StringComparer.Ordinal)];

                    if (standing.Count == 0)
                    {
                        return false;
                    }

                    undo = HeldChange.Reversing(vault, project, standing, clipboard);
                    var taken = ProjectTableEdit.Apply(vault, project, [.. standing.Select(change => change.Compose())]);
                    undo = HeldChange.Following(undo, taken, out stuck);
                    HeldChange.Note(vault, project, undo);
                    return true;
                },
                changed => changed,
                DroppedEdit).ConfigureAwait(true);

            if (write.Outcome is not (WriteOutcome.Saved or WriteOutcome.NothingToSave))
            {
                _actions.Report(EntryNameSanitizer.SanitizeProse(write.Problem(redo) ?? Strings.NotSaved, 1024).Text);
                return null;
            }

            var notGiven = await GiveToAgentsHereAsync(changes.Where(change => change.Shape.Kind == ProjectTableChangeKind.MarkNotSecret).Select(change => change.Shape.Key).ToHashSet(StringComparer.Ordinal)).ConfigureAwait(true);
            string[] lost = [.. left.Count > 0 ? [UseText.UndoLeft([.. left.Select(ShownKey)])] : (string[])[], .. recreated.Count > 0 ? [UseText.UndoRecreated([.. recreated.Select(ShownKey)])] : (string[])[]];
            _actions.Report(notGiven ?? (lost.Length > 0 ? string.Join(' ', lost) : null));
            _undoRefused = stuck.Count > 0 ? UseText.CantBeUndone([.. stuck.Select(ShownKey)]) : null;
            var saved = undo;
            undo = [];
            return saved;
        }
        finally
        {
            HeldChange.Dispose(undo);
        }
    }

    // Why the last save offers no Undo, for its notice to say.
    private string? _undoRefused;

    private static string ShownKey(string key) => EntryNameSanitizer.Sanitize(key).Text;

    /// <summary>Has this computer give agents the values of keys marked "not secret" as what they now are; answers the problem, or null.</summary>
    private async Task<string?> GiveToAgentsHereAsync(HashSet<string> marked)
    {
        if (marked.Count == 0)
        {
            return null;
        }

        var shown = Read(vault => NotSecretKeys.Shown(vault, Project, marked), []) ?? [];
        string? problem = null;

        foreach (var (item, field, type) in shown)
        {
            problem = await _session.WritingAsync(() => _session.ConfirmTypes(item, [(field, type)])).ConfigureAwait(true) ?? problem;
        }

        return problem;
    }

    /// <summary>Whether agents on this computer still ask for a marked key's value, since it was marked on another one, which a file alone never opens to them.</summary>
    /// <param name="row">The key.</param>
    internal bool WaitsForAgentsHere(TableKeyRow row)
    {
        try
        {
            return row.IsNotSecret && Read(
                vault =>
                {
                    var rules = _session.ReadAgentRules(vault);
                    return NotSecretKeys.Shown(vault, Project, new HashSet<string>(StringComparer.Ordinal) { row.Name })
                        .Any(shown => shown.Item.Uuid is { } item && rules.WaitsFor(item, shown.Field, shown.Type));
                },
                false);
        }
        catch (VaultException)
        {
            return false;
        }
    }

    /// <summary>Has agents on this computer get the values of a key that was marked on another one.</summary>
    /// <param name="row">The key.</param>
    internal async Task LetAgentsHereAsync(TableKeyRow row)
    {
        var problem = await GiveToAgentsHereAsync(new HashSet<string>(StringComparer.Ordinal) { row.Name }).ConfigureAwait(true);
        _actions.Report(problem);

        if (problem is null)
        {
            _actions.Say(UseText.AgentsHereMayGet(row.ShownName), null, null);
        }
    }

    /// <summary>Marks a key "not secret" or makes it secret again, at once, since hiding a value can't wait for Save.</summary>
    /// <param name="row">The key.</param>
    /// <param name="notSecret">Whether its values are to show.</param>
    internal async Task SetNotSecretAsync(TableKeyRow row, bool notSecret)
    {
        if (IsSaving || row.IsNew || !VaultTakesChanges)
        {
            return;
        }

        EndEdit();
        IsSaving = true;

        try
        {
            using var change = new HeldChange(new ProjectTableChange(notSecret ? ProjectTableChangeKind.MarkNotSecret : ProjectTableChangeKind.MakeSecret, row.Name));

            if (await WriteAsync([change], Strings.RedoMark).ConfigureAwait(true) is not { } undo)
            {
                return;
            }

            if (!_disposed)
            {
                Load();
            }

            _actions.Say(
                notSecret ? UseText.KeyIsNotSecret(row.ShownName) : UseText.KeyIsSecretAgain(row.ShownName),
                notSecret ? Strings.AgentsMayGetItWithoutAsking : Strings.EarlierVersionsStayReadable,
                Undoing(undo));
        }
        finally
        {
            EndSaving();
        }
    }

    private void EndSaving()
    {
        IsSaving = false;
        OnPropertyChanged(string.Empty);

        if (_readsAfterSaving)
        {
            Reload();
        }
    }

    /// <summary>Says a write with what it did to the .env files. A file left for the person to settle takes the notice's one button, so Undo goes.</summary>
    internal void SayWritten(string said, SaveNote? note, ToastAction? undo)
    {
        var details = string.Join(' ', new[] { note?.Words, _undoRefused }.OfType<string>()) is { Length: > 0 } words ? words : null;

        if (note?.Settles is { } settles)
        {
            undo?.Gone?.Invoke();
            _actions.Warn(said, details, settles);
        }
        else
        {
            _actions.Say(said, details, undo);
        }
    }

    /// <summary>Lets go of what is typed in cells that were just written another way, as by an import.</summary>
    internal void TakeOver(IReadOnlyList<HeldChange> changes)
    {
        foreach (var change in changes)
        {
            Find(change.Shape.Key)?.Cells.FirstOrDefault(cell => cell.Environment == change.Shape.Environment)?.Put(null);
        }
    }

    /// <summary>
    /// What a notice offers after a write: writing it back. The values it needs are cleared once the notice is gone, the vault locks or
    /// Undo has written them.
    /// </summary>
    /// <returns>The offer, or null where nothing can be written back or the vault has locked meanwhile.</returns>
    internal ToastAction? Undoing(IReadOnlyList<HeldChange> undo)
    {
        if (undo.Count == 0)
        {
            return null;
        }

        // Taken by one of Undo and the lock, which runs on a thread of its own, so a write under way keeps its values until it has ended.
        var held = undo;
        ToastAction? offer = null;
        offer = ToastAction.Undo(() =>
        {
            if (Interlocked.Exchange(ref held, null) is { } taken)
            {
                _ = PutBackAsync(taken);
            }
        }) with
        {
            Gone = Clear,
        };
        _session.Locked += OnLocked;

        if (IsLockedOut)
        {
            Clear();
            return null;
        }

        return offer;

        async Task PutBackAsync(IReadOnlyList<HeldChange> taken)
        {
            try
            {
                if (await WriteAsync(taken, Strings.RedoUndo).ConfigureAwait(true) is { } again)
                {
                    HeldChange.Dispose(again);

                    if (_disposed)
                    {
                        _actions.ChangedElsewhere();
                    }
                    else
                    {
                        Load();
                        _actions.ProjectsChanged();
                    }
                }
            }
            finally
            {
                _session.Locked -= OnLocked;
                HeldChange.Dispose(taken);
            }
        }

        void OnLocked(object? sender, VaultLockReason reason)
        {
            Clear();

            if (offer is { } standing)
            {
                _actions.Withdraw(standing);
            }
        }

        void Clear()
        {
            _session.Locked -= OnLocked;
            HeldChange.Dispose(Interlocked.Exchange(ref held, null) ?? []);
        }
    }

    // What a save took with it as it began; what is typed since is in no save.
    private sealed record Taken(HashSet<string> Added, HashSet<string> Keys, HashSet<TableDraft> Drafts);

    private Taken? _taken;

    private IEnumerable<TableDraft> Drafts() => _keys.SelectMany(key => key.Cells).Select(cell => cell.Draft).OfType<TableDraft>();

    private bool HoldsMoreThan(Taken taken) =>
        _added.Exists(added => !taken.Added.Contains(added)) || _keys.Exists(key => (key.IsNew || key.IsRemoved) && !taken.Keys.Contains(key.Name)) || Drafts().Any(draft => !taken.Drafts.Contains(draft));

    // A saved draft is the vault's now, so reading the table again carries none of it over.
    private void Forget(Taken taken)
    {
        _added.RemoveAll(taken.Added.Contains);
        _staying.RemoveWhere(taken.Keys.Contains);
        List<TableKeyRow> gone = [];

        foreach (var key in _keys)
        {
            foreach (var cell in key.Cells.Where(cell => cell.Draft is { } draft && taken.Drafts.Contains(draft)))
            {
                cell.Put(null);
            }

            if ((key.IsRemoved || key.IsNew) && taken.Keys.Contains(key.Name) && !key.Cells.Any(cell => cell.Draft is not null))
            {
                gone.Add(key);
            }
        }

        _placed = [.. _keys.Where(key => !key.IsRemoved).Select(key => key.Name)];
        _keys.RemoveAll(gone.Contains);
    }

    // Ends the offer to bring back what was discarded, which has no table to go to once this one closes.
    private Action? _leaveDiscarded;

    /// <summary>Clears every change, and offers them back while the notice shows.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    internal void Discard()
    {
        EndEdit();

        if (!HasChanges)
        {
            return;
        }

        var count = ChangeCount;
        List<string> added = [.. _added];
        List<TableKeyRow>? discarded = [.. _keys.Where(key => key.IsChanged)];

        ShowsChanges = false;
        _placed = [.. _keys.Select(key => key.Name)];
        _keys.RemoveAll(discarded.Contains);
        _added.Clear();
        _staying.Clear();
        Load();
        ToastAction? offer = null;
        offer = ToastAction.Undo(() => _ = PutBackAsync()) with { Gone = Clear };
        _session.Locked += OnLocked;
        _leaveDiscarded = End;
        _actions.Say(UseText.DiscardedChanges(count), null, offer);

        async Task PutBackAsync()
        {
            // Taken by one of Undo and the lock, which runs on a thread of its own.
            if (Interlocked.Exchange(ref discarded, null) is { } held)
            {
                // The open vault holds what a save under way wrote, which is taken out again if it fails.
                if (_saving is { IsCompleted: false } saving)
                {
                    await saving.ConfigureAwait(true);
                }

                if (_disposed)
                {
                    held.ForEach(Drop);
                    return;
                }

                EndEdit();
                _added.AddRange(added.Except(_added, StringComparer.Ordinal));
                Load(held);
                held.ForEach(Drop);
            }
        }

        void OnLocked(object? sender, VaultLockReason reason) => End();

        void End()
        {
            Clear();

            if (offer is { } standing)
            {
                _actions.Withdraw(standing);
            }
        }

        void Clear()
        {
            _session.Locked -= OnLocked;
            Interlocked.Exchange(ref discarded, null)?.ForEach(Drop);
        }
    }

    /// <summary>Clears every change and what is being typed, with nothing said: the person chose to leave without them.</summary>
    internal void DropChanges()
    {
        CancelEdit();
        NewKey?.Dispose();
        NewKey = null;
        ShowsChanges = false;
        Forget(new Taken([.. _added], [.. _keys.Select(key => key.Name)], Drafts().ToHashSet()));
        Load();
    }

    /// <summary>What would be lost by leaving: the changes, or a new key that has been started.</summary>
    internal bool HoldsWork => HasChanges || NewKey is { IsBlank: false };

    /// <summary>What a lock loses here. A save under way says itself what became of its changes, which the lock lets it finish; a key typed since it began is in no save.</summary>
    internal bool HoldsUnwritten => NewKey is { IsBlank: false } || (_taken is { } taken ? HoldsMoreThan(taken) : HasChanges);

    /// <summary>What the notice after a lock names, had the lock lost the changes here.</summary>
    internal DroppedEdit? DroppedEdit { get; private set; }

    internal string LeaveQuestion => UseText.SaveChangesTo(Math.Max(ChangeCount, 1), DisplayName);

    /// <summary>Adds an environment with nothing in it, unsaved.</summary>
    /// <param name="name">Its name.</param>
    /// <returns>Why not, or null when it was added.</returns>
    internal string? AddEnvironment(string name)
    {
        var environment = name.Trim();

        if (Environments.Contains(environment, StringComparer.Ordinal))
        {
            return UseText.AlreadyHere(EntryNameSanitizer.Sanitize(environment).Text);
        }

        if (!EnvProfileNames.IsValid(environment, out _) || !ProjectTag.TryFor(Project, environment, out _, out _))
        {
            return Strings.EnvironmentNameRule;
        }

        EndEdit();
        _added.Add(environment);
        _only = null;
        Load();
        return null;
    }
}
