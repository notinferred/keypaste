using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// The items a stage reads besides its own values: where a value comes from, tagging an item in and taking it out, each at once with Undo.
internal sealed partial class EnvProjectViewModel
{
    private const int _shownCandidates = 50;

    /// <summary>Opens an item in its own place, as the window does it.</summary>
    internal Action<EntryName>? OpenItem { get; init; }

    /// <summary>Says an outcome with a button that takes it back.</summary>
    internal Action<string, ToastAction>? OfferUndo { get; init; }

    /// <inheritdoc cref="ProjectConnections.ChangedElsewhere"/>
    internal Action? ChangedElsewhere { get; init; }

    /// <summary>Whether this project was left, so nothing of the vault is read back into it.</summary>
    private bool _left;

    /// <summary>Whether an item is the project's own, made for a value typed in it.</summary>
    private bool IsOwn(EntryName item) => string.Equals(item.GroupPath, EnvConvention.GroupPath(Name), StringComparison.Ordinal);

    /// <summary>Whether several items hold a variable with one value, so nobody has to pick.</summary>
    private static bool Agree(EnvCell cell) =>
        cell is { Holders.Count: > 1, Picked: false, AsksWhichItem: false };

    /// <summary>The item of the vault a variable comes from: the one that answers, or, where that is the project's own, another holding the same value; null for one only typed in the project.</summary>
    private EntryName? VaultItem(EnvSource answer, IEnumerable<EnvSource> holders, EnvMatrix matrix) =>
        !IsOwn(answer.HeldBy) ? answer.HeldBy
        : matrix.Row(answer.Key)?.Cells.FirstOrDefault(cell => string.Equals(cell.Profile, SelectedProfile, StringComparison.Ordinal)) is { } cell && Agree(cell)
            ? holders.Select(holder => holder.HeldBy).FirstOrDefault(holder => !IsOwn(holder))
        : null;

    /// <summary>Whether a value is shown whose item a run no longer takes it from.</summary>
    internal bool ShowsAnItemThatNoLongerAnswers => Revealed is { } shown && !Answers(shown);

    private bool Answers(EnvVariableRow row)
    {
        using var read = _session.Read();

        return read.Vault is not { } vault
            || EnvResolution.Answering(vault, Name, row.Stage).Any(answer => string.Equals(answer.Key, row.Key, StringComparison.Ordinal) && answer.IsSameField(row.Source));
    }

    /// <summary>Whether a run still takes the variable from the item its row reads; says so, and gives nothing, when it doesn't.</summary>
    /// <remarks>A pick made in a run's prompt or a terminal, or another item given the variable, changes it while a form left open keeps this list from being read again.</remarks>
    private bool StillAnswers(EnvVariableRow row)
    {
        if (Answers(row))
        {
            return true;
        }

        var typing = UnsavedDraft is not null;

        if (!typing)
        {
            Reload();
        }

        _report(UseText.NoLongerGives(TitleOf(row.Source.Entry), row.DisplayKey, typing));
        return false;
    }

    private static string IconOf(Vault vault, EntryName item) => EntryKinds.Icon(vault.Find(item) is { } entry ? EntryKinds.Of(entry) : default);

    private static FollowedReference? Followed(Vault vault, EnvSource source)
    {
        try
        {
            return vault.FollowReference(source.HeldBy, source.Field);
        }
        catch (VaultException)
        {
            return null;
        }
    }

    /// <summary>The one deleted item a link names, by its UUID or by the name and folder it had; null when Trash holds none, or several of that name.</summary>
    private static RecycledEntry? InTrash(IReadOnlyList<RecycledEntry> trash, ReferenceTarget missing) =>
        trash.Where(deleted => missing.Item is { } item
            ? string.Equals(deleted.Id.ToString(), item, StringComparison.OrdinalIgnoreCase)
            : missing.Name is { } name && string.Equals(deleted.Title, name.Title, StringComparison.Ordinal) && string.Equals(deleted.OriginalGroupPath, name.GroupPath, StringComparison.Ordinal))
            .Take(2).ToList() is [var only] ? only : null;

    private BrokenLink BrokenLinkOf(EnvKeyRow row, EnvVariableRow variable)
    {
        var deleted = variable.Deleted;
        var reason = variable.Followed is { Refusal: not null } followed ? UseText.LinkRefused(followed, deleted?.Title) : new LinkReason(string.Empty, row.Selected.Note, string.Empty);

        return new BrokenLink(reason, new RelayCommand(() => LeaveRow(Paste.Draft() ?? ReplaceDraft(), () =>
        {
            CloseKeyForms();
            CloseEntryForms();
            Link.Open(variable);
        })))
        {
            IsMissing = variable.Followed is { Problem: ReferenceProblem.ItemGone or ReferenceProblem.FieldGone },
            LinkName = UseText.LinkVariable(row.DisplayKey),
            Restore = deleted is null ? null : new AsyncRelayCommand(() => RestoreAsync(variable, deleted)),
            RestoreLabel = deleted is null ? string.Empty : UseText.RestoreNamed(EntryNameSanitizer.Sanitize(deleted.Title).Text),
        };
    }

    /// <summary>Puts a deleted item a link needs back from Trash, as Trash does.</summary>
    private async Task RestoreAsync(EnvVariableRow variable, RecycledEntry deleted)
    {
        var restored = await TrashRestore.RunAsync(_session, new TrashRow(deleted, _session.Clock.GetUtcNow())).ConfigureAwait(true);
        _report(restored.Problem);

        if (restored.Said is { } said)
        {
            _announce(said, ToastTone.Success);
        }

        Mended(variable);
    }

    /// <summary>The variable whose row was made again as its Link, its Restore or another item was chosen, which the keyboard goes back to.</summary>
    internal string? MendedKey { get; private set; }

    private void Mended(EnvVariableRow variable)
    {
        ReloadWithProjects();
        ReturnTo(variable.Key);
    }

    internal void ReturnTo(string key)
    {
        MendedKey = key;
        OnPropertyChanged(nameof(MendedKey));
    }

    /// <summary>Gives a row where its value comes from and what its menu does about it.</summary>
    private EnvKeyRow Sourced(EnvKeyRow row)
    {
        var follows = row.Variable?.Followed?.Reached;
        var held = row.Variable?.Item;
        var opens = follows?.Item ?? held;

        return row with
        {
            Follows = follows is null ? null : UseText.LinkedField(follows.Item.Title, follows.Field),
            Open = opens is null ? null : new RelayCommand(() => OpenItem?.Invoke(opens)),
            OpenLabel = opens is null ? string.Empty : UseText.OpenNamed(TitleOf(opens)),
            OpenIcon = row.Variable?.ItemIcon,
            Broken = row.Variable is { IsBroken: true } variable ? BrokenLinkOf(row, variable) : null,
            TakeOut = held is null ? null : new AsyncRelayCommand(() => TakeOutAsync(held, SelectedProfile)),
        };
    }

    /// <summary>Whether the search that tags an item into a stage is open; closing it by any way stops the adding.</summary>
    internal bool IsAddingEntry
    {
        get => AddingEntryTo is not null;
        set
        {
            if (!value)
            {
                CloseEntryForms();
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAddingEntry), nameof(AddEntryTitle), nameof(IsFormOpen))]
    [NotifyCanExecuteChangedFor(nameof(CancelAddEntryCommand))]
    private partial string? AddingEntryTo { get; set; }

    internal string AddEntryTitle => AddingEntryTo is { } stage ? UseText.TagAnItemInto(EntryNameSanitizer.Sanitize(stage).Text) : string.Empty;

    /// <summary>What the list is narrowed to: part of an item's title, in any case.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EntryCandidates), nameof(CandidateNote))]
    internal partial string EntryFilter { get; set; } = string.Empty;

    /// <summary>The items offered for <see cref="EntryFilter"/>: never one already in the stage, one in Trash or one of keypaste's own.</summary>
    internal IReadOnlyList<EnvEntryCandidate> EntryCandidates => [.. Matching().Take(_shownCandidates)];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EntryCandidates), nameof(CandidateNote))]
    private partial IReadOnlyList<EnvEntryCandidate> Candidates { get; set; } = [];

    /// <summary>What the list says under it: that nothing matches, or how many more the filter hides.</summary>
    internal string CandidateNote
    {
        get
        {
            var count = Matching().Count();

            return count == 0 ? "No other item matches."
                : count > _shownCandidates ? $"{UseText.Count(count - _shownCandidates)} more. Type part of a title to narrow the list."
                : string.Empty;
        }
    }

    private void BeginAddEntry(string stage)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        CloseKeyForms();
        var members = MembersOf(stage).Select(member => member.Uuid).ToHashSet(StringComparer.Ordinal);

        // Another project's own variable is reached there, not lent out from here.
        var elsewhere = vault.ReadVariableItems().Where(variable => variable.Stages.All(held => held.Project != Name)).Select(variable => variable.Name.Uuid).ToHashSet(StringComparer.Ordinal);
        Candidates =
        [
            .. vault.ReadEntries()
                .Where(entry => !elsewhere.Contains(entry.Uuid) && !members.Contains(entry.Uuid))
                .Select(entry => (Name: EntryName.Of(entry) with { Uuid = entry.Uuid }, Icon: EntryKinds.Icon(EntryKinds.Of(entry))))
                .Select(entry => new EnvEntryCandidate(entry.Name, TitleOf(entry.Name), entry.Icon, UseText.InStages(Elsewhere(entry.Name, stage))))
                .OrderBy(candidate => candidate.Display, StringComparer.Ordinal),
        ];
        EntryFilter = string.Empty;
        AddingEntryTo = stage;
        _report(null);
    }

    [RelayCommand(CanExecute = nameof(IsAddingEntry))]
    private void CancelAddEntry() => CloseEntryForms();

    private void CloseEntryForms()
    {
        AddingEntryTo = null;
        Candidates = [];
        EntryFilter = string.Empty;
    }

    private IEnumerable<EnvEntryCandidate> Matching()
    {
        var filter = EntryFilter.Trim();

        return filter.Length == 0
            ? Candidates
            : Candidates.Where(candidate => candidate.Display.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    private Task AddFirstMatchAsync() => EntryCandidates is [var first, ..] ? AddItemAsync(first) : Task.CompletedTask;

    /// <summary>Tags an item into the stage, names the variables that joined, and offers to take it back out.</summary>
    [RelayCommand]
    private async Task AddItemAsync(EnvEntryCandidate? chosen)
    {
        if (chosen is null || AddingEntryTo is not { } stage)
        {
            return;
        }

        CloseEntryForms();

        if (!ProjectTag.TryFor(Name, stage, out var tag, out var invalid))
        {
            _report(invalid);
            return;
        }

        IReadOnlyList<string> joined = [];
        var shown = EntryNameSanitizer.Sanitize(stage).Text;

        if (await RetagAsync(
            chosen.Entry,
            vault =>
            {
                joined = ProjectTagChange.Preview(vault, chosen.Entry, [tag], adding: true)?.Fields ?? [];
                return vault.AddTag(chosen.Entry, tag);
            },
            $"{EntryName.Shown(chosen.Entry)} is already in {shown} or no longer in this vault, so nothing was written. Check the list, then try again.").ConfigureAwait(true))
        {
            Offer(UseText.AddedItem(chosen.Display, shown, [.. joined.Select(name => EntryNameSanitizer.Sanitize(name).Text)]), chosen.Entry, [tag], (vault, held) => vault.RemoveTags(chosen.Entry, held));
        }
    }

    /// <summary>Takes an item out of a stage by every tag of its own that puts it there, and offers to put it back; the item and its fields stay.</summary>
    private async Task TakeOutAsync(EntryName item, string stage)
    {
        CloseKeyForms();
        CloseEntryForms();
        List<string> tags = [];
        var loosens = false;
        var shown = EntryNameSanitizer.Sanitize(stage).Text;

        if (await RetagAsync(
            item,
            vault =>
            {
                var held = vault.Tags(item) ?? [];
                tags =
                [
                    .. held.Where(tag => ProjectTag.Read(tag) is { Kind: ProjectTagKind.Member } read
                        && string.Equals(read.Project, Name, StringComparison.Ordinal)
                        && string.Equals(read.Environment, stage, StringComparison.Ordinal)),
                ];
                loosens = EnvProfileNames.LosesProtection(held, tags);
                return tags.Count > 0 && vault.RemoveTags(item, tags);
            },
            $"{EntryName.Shown(item)} is no longer in {shown}, so nothing was written. Check the list, then try again.").ConfigureAwait(true))
        {
            Offer(loosens ? UseText.TookOutOfProtection(TitleOf(item), shown) : UseText.TookOut(TitleOf(item), shown), item, tags, PutBack);
        }

        bool PutBack(Vault vault, IReadOnlyList<string> held)
        {
            var changed = false;

            foreach (var tag in held)
            {
                changed |= vault.AddTag(item, tag);
            }

            return changed;
        }
    }

    /// <summary>Changes an item's tags at once, or says why nothing changed.</summary>
    private async Task<bool> RetagAsync(EntryName item, Func<Vault, bool> edit, string unchanged)
    {
        var save = Setup.PrepareSave();
        var write = await save.WriteAsync(edit, DroppedEdit.Of(_session.Identity, item)).ConfigureAwait(true);
        var problem = write.Outcome == WriteOutcome.NothingToSave ? unchanged : write.Problem("make this change again");
        _report(problem);

        if (problem is not null)
        {
            Reload();
            return false;
        }

        await Setup.SavedAsync(save).ConfigureAwait(true);
        ReloadWithProjects();
        return true;
    }

    private void Offer(string said, EntryName item, IReadOnlyList<string> tags, Func<Vault, IReadOnlyList<string>, bool> undo)
    {
        if (OfferUndo is { } offer)
        {
            offer(said, new ToastAction(Strings.Undo, () => _ = UndoAsync()));
        }
        else
        {
            _announce(said, ToastTone.Success);
        }

        async Task UndoAsync()
        {
            var save = Setup.PrepareSave();
            var write = await save.WriteAsync(vault => undo(vault, tags), DroppedEdit.Of(_session.Identity, item)).ConfigureAwait(true);

            if (write.Outcome == WriteOutcome.NothingToSave)
            {
                _announce(UseText.CouldNotUndoTags(TitleOf(item)), ToastTone.Warning);
            }
            else if (write.Problem("undo it again") is { } problem)
            {
                _announce(problem, ToastTone.Warning);
            }
            else
            {
                await Setup.SavedAsync(save).ConfigureAwait(true);
            }

            if (_left)
            {
                ChangedElsewhere?.Invoke();
            }
            else
            {
                _screenChanged();
            }
        }
    }
}
