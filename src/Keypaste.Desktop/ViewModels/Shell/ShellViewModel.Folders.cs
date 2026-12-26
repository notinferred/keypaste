using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A vault's folders and smart groups: making, renaming and deleting them, and moving items into folders.</summary>
internal sealed partial class ShellViewModel
{
    /// <summary>The dialog naming, renaming or deleting a folder, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolderPrompt))]
    internal partial FolderPrompt? FolderPrompt { get; private set; }

    internal bool HasFolderPrompt => FolderPrompt is not null;

    /// <summary>The smart group editor, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSmartGroupEditor))]
    internal partial SmartGroupEditor? SmartGroupEditor { get; private set; }

    internal bool HasSmartGroupEditor => SmartGroupEditor is not null;

    /// <summary>Counts a vault's places, folders and smart groups again after a change Core raises no edit for, such as a new empty folder.</summary>
    private void CountFolders(AppVaultSession session) => Count(session);

    /// <summary>The vault the chosen items are in, else the vault in view.</summary>
    private VaultSection VaultOfChosen => EntriesInView?.ChosenVault is { } session ? SectionOf(session) : VaultForScreens;

    /// <summary>What dropping the chosen items on a folder's row would do, or null where they cannot go.</summary>
    internal string? DropCaption(FolderRow folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        return EntriesInView is { HoldsNoForm: true } entries && !HasFolderPrompt && !HasSmartGroupEditor
            ? entries.MoveCaption(folder.Vault.Session, folder.GroupPath)
            : null;
    }

    /// <summary>The chosen items dropped on a folder's row: moved there, as Move to folder does.</summary>
    internal async Task DropOnAsync(FolderRow folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        if (DropCaption(folder) is not null)
        {
            await EntriesInView!.MoveChosenAsync(folder.GroupPath).ConfigureAwait(true);
        }
    }

    /// <summary>New folder… asks for a name and creates a folder directly in the vault.</summary>
    [RelayCommand(CanExecute = nameof(CanAddFolder))]
    internal void NewFolder(VaultSection? vault) => AskFolderName(vault ?? VaultForItems, thenMoves: false);

    private bool CanAddFolder(VaultSection? vault) => (vault ?? VaultForItems).CanChange;

    /// <summary>Move to folder's New folder…: makes a folder in the chosen items' vault and moves them into it.</summary>
    private void NewFolderForChosen() => AskFolderName(VaultOfChosen, thenMoves: true);

    private void AskFolderName(VaultSection vault, bool thenMoves)
    {
        if (_disposed || vault.IsLocked)
        {
            return;
        }

        FolderPrompt = new FolderPrompt(FolderAsk.New, vault, string.Empty, ConfirmFolderAsync, CloseFolderPrompt)
        {
            Heading = $"New folder in {vault.Title}",
            ConfirmLabel = Strings.CreateFolder,
            ThenMovesChosen = thenMoves,
        };
    }

    /// <summary>A folder's menu: Rename folder…, which renames the group itself; a nested folder keeps its place in the file.</summary>
    internal void RenameFolder(FolderRow folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        FolderPrompt = new FolderPrompt(FolderAsk.Rename, folder.Vault, folder.GroupPath, ConfirmFolderAsync, CloseFolderPrompt)
        {
            Heading = $"Rename {folder.Name}",
            ConfirmLabel = Strings.Rename,
            Name = VaultFolders.LeafOf(folder.GroupPath),
        };
    }

    /// <summary>A folder's menu: Delete folder…, which asks first, naming the folders deleted with it and how many items go to Trash.</summary>
    internal void DeleteFolder(FolderRow folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        AskToDelete(folder.Vault, folder.GroupPath);
    }

    private void AskToDelete(VaultSection vault, string groupPath)
    {
        // Read now, since the sidebar's own counts wait for the end of a save.
        var going = vault.Session.Read(open => GoingWith(open, groupPath), []);
        var items = going.Sum(beneath => beneath.Count);
        var others = going.Where(beneath => beneath.GroupPath != groupPath).Select(beneath => beneath.Name).ToList();
        var holds = items > 0 || others.Count > 0;

        FolderPrompt = new FolderPrompt(FolderAsk.Delete, vault, groupPath, ConfirmFolderAsync, CloseFolderPrompt)
        {
            Going = going,
            Heading = $"Delete the folder {VaultFolders.NameOf(groupPath)}?",
            Detail = holds && !vault.Session.Read(open => open.RecyclesDeletedEntries, false)
                ? "This vault keeps no Trash, so only an empty folder can be deleted. Move its items out first."
                : UseText.DeletingFolder(items, others.Count, string.Join(", ", others)),
            ConfirmLabel = Strings.DeleteFolder,
        };
    }

    /// <summary>The folders a deletion takes, each with how many items it holds now.</summary>
    private static IReadOnlyList<VaultFolder> GoingWith(Vault vault, string groupPath) => VaultFolders.Beneath(VaultSection.FoldersOf(vault), groupPath);

    /// <summary>Deletes the folder the question was about, or nothing, answered with null, when it holds something else than the question said.</summary>
    private static GroupOutcome? DeleteAsAsked(Vault vault, FolderPrompt prompt, out DeletedGroup? deleted)
    {
        deleted = null;
        var going = GoingWith(vault, prompt.GroupPath);
        return going.Count > 0 && !going.SequenceEqual(prompt.Going) ? null : vault.DeleteGroup(prompt.GroupPath, out deleted);
    }

    private void CloseFolderPrompt() => FolderPrompt = null;

    private async Task ConfirmFolderAsync(FolderPrompt prompt)
    {
        var session = prompt.Vault.Session;
        var name = prompt.Name.Trim();

        if (prompt.AsksName && name.Length == 0)
        {
            prompt.Problem = "A folder needs a name.";
            return;
        }

        if (prompt.AsksName && name.Contains('/', StringComparison.Ordinal))
        {
            prompt.Problem = "A folder's name cannot hold a slash: folders are one level deep.";
            return;
        }

        // An edit in the folder ends with its item in Trash, so it is asked about before anything is deleted.
        if (prompt.Ask == FolderAsk.Delete && EntriesInView?.DraftPlace is { } draft && ReferenceEquals(draft.Vault, session)
            && VaultFolders.Holds(prompt.GroupPath, draft.GroupPath, StringComparison.Ordinal))
        {
            FolderPrompt = null;
            Leave(() => Forget(ChangeFolderAsync(prompt, name)));
            return;
        }

        await ChangeFolderAsync(prompt, name).ConfigureAwait(true);
    }

    private async Task ChangeFolderAsync(FolderPrompt prompt, string name)
    {
        var session = prompt.Vault.Session;
        var sight = prompt.Ask == FolderAsk.Rename ? RenameSightNote(prompt.Vault, prompt.GroupPath, name) : null;
        var path = string.Empty;
        DeletedGroup? deleted = null;
        var write = await session.WriteAsync<GroupOutcome?>(
            vault => prompt.Ask switch
            {
                FolderAsk.New => vault.CreateGroup(string.Empty, name, out path),
                FolderAsk.Rename => vault.RenameGroup(prompt.GroupPath, name, out path),
                _ => DeleteAsAsked(vault, prompt, out deleted),
            },
            outcome => outcome is GroupOutcome.Created or GroupOutcome.Renamed or GroupOutcome.Deleted,
            DroppedEdit.Of(session.Identity, prompt.Ask == FolderAsk.New ? name : prompt.GroupPath)).ConfigureAwait(true);

        if (write.Problem("try again") is { } problem)
        {
            Refuse(prompt, problem);
            return;
        }

        if (write.Outcome == WriteOutcome.NothingToSave)
        {
            if (write.Value is not { } refused)
            {
                AskToDelete(prompt.Vault, prompt.GroupPath);
                return;
            }

            Refuse(prompt, FolderRefusal(refused));
            return;
        }

        FolderPrompt = null;

        if (prompt.Ask == FolderAsk.Delete)
        {
            FollowFolders(prompt.Vault, prompt.GroupPath, null);
            OfferFolderBack(prompt.Vault, deleted!);
            return;
        }

        FollowFolders(prompt.Vault, prompt.Ask == FolderAsk.Rename ? prompt.GroupPath : null, path);

        if (prompt.ThenMovesChosen)
        {
            Forget(EntriesInView?.MoveChosenAsync(path));
        }

        ShowToast(
            prompt.Ask == FolderAsk.New ? $"Made the folder {VaultFolders.NameOf(path)}."
                : sight is null ? $"Renamed the folder to {VaultFolders.NameOf(path)}." : $"Renamed the folder to {VaultFolders.NameOf(path)}. {sight}",
            ToastTone.Success);
    }

    /// <summary>Says in the folder's dialog why nothing changed, opening it again where a discarded edit closed it.</summary>
    private void Refuse(FolderPrompt prompt, string problem)
    {
        prompt.Problem = problem;
        FolderPrompt = prompt;
    }

    /// <summary>
    /// Shows a vault's folders as they are after one was made, renamed, deleted or put back: the sidebar and its counts, the folder in view under
    /// its new name or every item once it is gone, and the screen in view.
    /// </summary>
    /// <param name="vault">The vault whose folders changed.</param>
    /// <param name="from">The folder renamed or deleted, by the path it had, or null for one made or put back.</param>
    /// <param name="to">The path it has now, or null once deleted.</param>
    private void FollowFolders(VaultSection vault, string? from = null, string? to = null)
    {
        if (from is not null && vault == _itemsVault && _folder is { } shown && VaultFolders.Holds(from, shown, StringComparison.Ordinal))
        {
            _folder = EntriesViewModel.Followed(shown, from, to);
            _place = _folder is null ? ItemPlace.All : _place;
        }

        Count(vault.Session);

        switch (Content)
        {
            case EntriesViewModel entries:
                entries.FollowPlaces(vault == _itemsVault ? from : null, to);
                break;
            case TrashViewModel trash:
                trash.Load();
                break;
        }

        RebuildSidebar();
        OnPropertyChanged(nameof(SelectedSidebarRow));
        OnPropertyChanged(nameof(SearchPlaceholder));
        NotifyNew();
    }

    /// <summary>Reports a folder's deletion with Undo, in the notice from any screen and as ⌘Z on Items.</summary>
    private void OfferFolderBack(VaultSection vault, DeletedGroup deleted)
    {
        foreach (var item in deleted.Items)
        {
            vault.Session.NotePersonDeleted(item);
        }

        bool Reverse(Vault open) => open.RestoreDeletedGroup(deleted) == GroupOutcome.Restored;
        var offer = OfferFoldersUndo(vault.Session, UseText.DeletedFolder(deleted.Items.Count), Reverse);
        EntriesInView?.HoldFoldersUndo(Reverse, vault.Session, () => FollowFolders(vault), offer);
    }

    /// <summary>Reports a move or a folder's deletion with an Undo that works from any screen.</summary>
    /// <returns>The notice's Undo, which goes once the change is undone another way.</returns>
    private ToastAction OfferFoldersUndo(AppVaultSession session, string said, Func<Vault, bool> reverse)
    {
        var offer = FoldersUndo(session, reverse);
        ShowToast(said, ToastTone.Success, offer);
        return offer;
    }

    private ToastAction FoldersUndo(AppVaultSession session, Func<Vault, bool> reverse) =>
        new(Strings.Undo, () => Forget(UndoFoldersAsync(session, reverse)));

    private async Task UndoFoldersAsync(AppVaultSession session, Func<Vault, bool> reverse)
    {
        var write = await session.WriteAsync(reverse, reversed => reversed).ConfigureAwait(true);

        if (write.Problem("undo this again") is { } problem)
        {
            ShowToast(problem, ToastTone.Warning, write.Outcome == WriteOutcome.Locked ? null : FoldersUndo(session, reverse));
            return;
        }

        if (write.Outcome == WriteOutcome.NothingToSave)
        {
            ShowToast(EntriesViewModel.CouldNotUndo, ToastTone.Warning);
            return;
        }

        if (EntriesInView is { HoldsNoForm: false })
        {
            ShowToast(EntriesViewModel.UndoneBesideForm, ToastTone.Success);
        }

        FollowFolders(SectionOf(session));
    }

    /// <summary>
    /// What renaming a folder does to connected agents' sight of the items in it and in the folders inside it, as a move says, where a pattern
    /// kept from an earlier keypaste matches the folder's name; null when nothing changes, or for a vault other than the one whose agents the window follows.
    /// </summary>
    private string? RenameSightNote(VaultSection vault, string groupPath, string name)
    {
        using var read = vault.Session.Read();

        if (!ReferenceEquals(vault.Session, _session) || EntryActivity?.Current is not { } picture || read.Vault is not { } open)
        {
            return null;
        }

        var slash = groupPath.LastIndexOf('/', StringComparison.Ordinal);
        var renamed = slash < 0 ? name : $"{groupPath[..slash]}/{name}";
        var beneath = open.ReadEntries()
            .Where(entry => entry.GroupPath == groupPath || entry.GroupPath.StartsWith(groupPath + "/", StringComparison.Ordinal))
            .ToList();
        var changes = beneath.SelectMany(entry =>
        {
            var from = EntryName.Of(entry) with { Uuid = entry.Uuid };
            return picture.SeeingOnce(from, new NewPlace(new EntryName(renamed + entry.GroupPath[groupPath.Length..], entry.Title), IsMove: false), open.Tags(from) ?? []).Agents;
        });

        return SightNotes.Of([.. changes], several: beneath.Count > 1, moved: true);
    }

    private static string FolderRefusal(GroupOutcome outcome) => outcome switch
    {
        GroupOutcome.DestinationOccupied => "A folder of that name is already there. Choose another name.",
        GroupOutcome.DestinationUnchanged => "That is already its name. Type another, or cancel.",
        GroupOutcome.NameReserved => "keypaste keeps that name for itself. Choose another name.",
        GroupOutcome.NameRefused => "That is not a name keypaste will use. Choose another.",
        GroupOutcome.HoldsRecycleBin => Strings.ThisFolderHoldsTheTrash,
        GroupOutcome.NotEmpty => "This vault keeps no Trash, so only an empty folder can be deleted. Move its items out first.",
        GroupOutcome.DestinationAmbiguous => "That would leave two items answering to one path. Choose another name.",
        _ => "That folder is not in this vault any more.",
    };

    /// <summary>New smart group…, a smart group's Edit… or Save this search: the editor, counting the vault's items as the conditions change.</summary>
    /// <param name="vault">The vault keeping the group.</param>
    /// <param name="editing">The group changed, or null for a new one.</param>
    /// <param name="draft">What a new group starts as, or null for one empty condition.</param>
    internal void BeginSmartGroup(VaultSection vault, SmartGroup? editing, SmartGroup? draft = null)
    {
        ArgumentNullException.ThrowIfNull(vault);

        using var read = vault.Session.Read();

        if (_disposed || read.Vault is not { } open)
        {
            return;
        }

        SmartGroupEditor = new SmartGroupEditor(vault, editing, SmartGroups.ItemsOf(open, searched: true), _clock.GetLocalNow(), _clock.LocalTimeZone, SaveSmartGroupAsync, DeleteSmartGroupAsync, CloseSmartGroupEditor, draft);
    }

    /// <summary>The + beside Smart groups: a new smart group in the vault in view.</summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private void NewSmartGroup() => BeginSmartGroup(VaultForScreens, null);

    [RelayCommand]
    private void CloseSmartGroupEditor() => SmartGroupEditor = null;

    private async Task SaveSmartGroupAsync(SmartGroupEditor editor)
    {
        var group = editor.Group();

        var editing = editor.Editing;

        if (await WriteSmartGroupsAsync(editor.Vault, groups => editing is null ? [.. groups, group] : [.. groups.Select(kept => kept.Id == group.Id ? group : kept)]).ConfigureAwait(true) is { } problem)
        {
            editor.Problem = problem;
            return;
        }

        SmartGroupEditor = null;
        ShowSmartGroup(editor.Vault, group);
    }

    private async Task DeleteSmartGroupAsync(SmartGroupEditor editor)
    {
        if (editor.Editing is { } editing)
        {
            await DeleteSmartGroupAsync(editor.Vault, editing).ConfigureAwait(true);
        }

        SmartGroupEditor = null;
    }

    /// <summary>A smart group's Delete: takes it out of the vault's file; nothing it listed changes.</summary>
    internal async Task DeleteSmartGroupAsync(VaultSection vault, SmartGroup group)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(group);

        if (await WriteSmartGroupsAsync(vault, groups => [.. groups.Where(kept => kept.Id != group.Id)]).ConfigureAwait(true) is { } problem)
        {
            ShowToast(problem, ToastTone.Warning);
            return;
        }

        if (_place == ItemPlace.Smart && _smartGroup?.Id == group.Id)
        {
            ShowVault(vault);
        }

        ShowToast($"Deleted the saved search {EntryNameSanitizer.Sanitize(group.Name).Text}. Its items are where they were.", ToastTone.Success);
    }

    /// <summary>Replaces a vault's smart groups through Core and saves, unless <paramref name="change"/> answers null for no change; the problem to show, or null.</summary>
    private async Task<string?> WriteSmartGroupsAsync(VaultSection vault, Func<IReadOnlyList<SmartGroup>, IReadOnlyList<SmartGroup>?> change)
    {
        try
        {
            var write = await vault.Session.WriteAsync(
                open =>
                {
                    if (change(open.ReadSmartGroups()) is not { } changed)
                    {
                        return false;
                    }

                    open.WriteSmartGroups(changed);
                    return true;
                },
                written => written).ConfigureAwait(true);

            return write.Problem("try again");
        }
        catch (VaultException e)
        {
            return e.Message;
        }
        finally
        {
            Count(vault.Session);
        }
    }

    private void ShowSmartGroup(VaultSection vault, SmartGroup group) =>
        ShowPlace(vault, ItemPlace.Smart, smartGroup: group);
}
