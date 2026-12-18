using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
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

    /// <summary>New folder…: asks for a name and makes a folder at the vault's top level.</summary>
    [RelayCommand]
    internal void NewFolder(VaultSection? vault) => AskFolderName(vault ?? VaultForScreens, thenMoves: false);

    /// <summary>New's Folder…: a folder in the vault in view.</summary>
    [RelayCommand]
    private void NewFolderInView() => NewFolder(null);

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

    /// <summary>A folder's menu: Delete folder…, which asks first, naming what goes with it: its items and any folder under it, to Trash where the vault keeps one.</summary>
    internal void DeleteFolder(FolderRow folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var going = VaultFolders.Beneath(folder.Vault.Folders, folder.GroupPath);
        var items = going.Sum(beneath => beneath.Count);
        var recycles = folder.Vault.Session.Read(vault => vault.RecyclesDeletedEntries, false);
        var others = going.Where(beneath => beneath.GroupPath != folder.GroupPath).Select(beneath => beneath.Name).ToList();
        var holds = items == 1 ? "1 item" : $"{items.ToString(CultureInfo.CurrentCulture)} items";
        var with = others.Count == 0 ? string.Empty : $", with the {(others.Count == 1 ? "folder" : "folders")} {string.Join(", ", others)} inside it";

        FolderPrompt = new FolderPrompt(FolderAsk.Delete, folder.Vault, folder.GroupPath, ConfirmFolderAsync, CloseFolderPrompt)
        {
            Heading = $"Delete the folder {folder.Name}?",
            Detail = recycles
                ? $"It and its {holds}{with} go to Trash, where each item can be restored."
                : items == 0 && others.Count == 0
                    ? "This vault keeps no Trash, so the folder is deleted for good."
                    : "This vault keeps no Trash, so only an empty folder can be deleted. Move its items out first.",
            ConfirmLabel = recycles ? Strings.MoveToTrash : Strings.DeleteForGood,
        };
    }

    [RelayCommand]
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

        var sight = prompt.Ask == FolderAsk.Rename ? RenameSightNote(prompt.Vault, prompt.GroupPath, name) : null;
        var path = string.Empty;
        var write = await session.WriteAsync(
            vault => prompt.Ask switch
            {
                FolderAsk.New => vault.CreateGroup(string.Empty, name, out path),
                FolderAsk.Rename => vault.RenameGroup(prompt.GroupPath, name, out path),
                _ => vault.DeleteGroup(prompt.GroupPath),
            },
            outcome => outcome is GroupOutcome.Created or GroupOutcome.Renamed or GroupOutcome.Recycled or GroupOutcome.DeletedPermanently).ConfigureAwait(true);

        if (write.Problem("try again") is { } problem)
        {
            prompt.Problem = problem;
            return;
        }

        if (write.Outcome == WriteOutcome.NothingToSave)
        {
            prompt.Problem = FolderRefusal(write.Value);
            return;
        }

        FolderPrompt = null;
        Count(session);

        if (prompt.Ask == FolderAsk.Delete && _folder is { } shown && (shown == prompt.GroupPath || shown.StartsWith(prompt.GroupPath + "/", StringComparison.Ordinal)))
        {
            ShowVault(prompt.Vault);
        }
        else if (prompt.Ask == FolderAsk.Rename && _place == ItemPlace.Folder && _folder is { } renamed && prompt.Vault == _itemsVault
                 && (renamed == prompt.GroupPath || renamed.StartsWith(prompt.GroupPath + "/", StringComparison.Ordinal)))
        {
            var now = path + renamed[prompt.GroupPath.Length..];
            ShowPlace(prompt.Vault, ItemPlace.Folder, (object?)SidebarRows.OfType<FolderRow>().FirstOrDefault(row => row.Vault == prompt.Vault && row.GroupPath == now) ?? prompt.Vault, folder: now);
        }
        else if (prompt.Ask == FolderAsk.New && prompt.ThenMovesChosen)
        {
            _ = EntriesInView?.MoveChosenAsync(path);
        }
        else
        {
            EntriesInView?.Reload();
        }

        ShowToast(
            prompt.Ask switch
            {
                FolderAsk.New => $"Made the folder {VaultFolders.NameOf(path)}.",
                FolderAsk.Rename => sight is null ? $"Renamed the folder to {VaultFolders.NameOf(path)}." : $"Renamed the folder to {VaultFolders.NameOf(path)}. {sight}",
                _ => write.Value == GroupOutcome.Recycled ? "Moved the folder and its items to Trash." : "Deleted the folder.",
            },
            ToastTone.Success);
    }

    /// <summary>
    /// What renaming a folder does to connected agents' sight of the items in it and in the folders inside it, as a move says, since agents' globs
    /// match group paths; null when nothing changes, or for a vault other than the one whose agents the window follows.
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
            return picture.SeeingAfterMove(from, new EntryName(renamed + entry.GroupPath[groupPath.Length..], entry.Title), open.Tags(from) ?? []).Agents;
        });

        return SightNotes.Of([.. changes], several: beneath.Count > 1);
    }

    private static string FolderRefusal(GroupOutcome outcome) => outcome switch
    {
        GroupOutcome.DestinationOccupied => "A folder of that name is already there. Choose another name.",
        GroupOutcome.DestinationUnchanged => "That is already its name. Type another, or cancel.",
        GroupOutcome.NameReserved => "keypaste keeps that name for itself. Choose another name.",
        GroupOutcome.NameRefused => "That is not a name keypaste will use. Choose another.",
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

        SmartGroupEditor = new SmartGroupEditor(vault, editing, SmartGroups.ItemsOf(open), _clock.GetLocalNow(), _clock.LocalTimeZone, SaveSmartGroupAsync, DeleteSmartGroupAsync, CloseSmartGroupEditor, draft);
    }

    /// <summary>The + beside Smart groups: a new smart group in the vault in view.</summary>
    [RelayCommand]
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

    /// <summary>
    /// A tag's Make a smart group, from a tag chip or the tag picker: one click makes a group listing every item carrying it, in the vault of the item
    /// the tag is on, or shows the one that already does.
    /// </summary>
    internal async Task MakeSmartGroupOfTagAsync(AppVaultSession session, string tag)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(tag);

        var vault = SectionOf(session);
        var group = SmartGroups.ForTag(tag);
        SmartGroup? existing = null;

        // Checked where it is written, so a second click before the first save lands shows the group it made.
        var problem = await WriteSmartGroupsAsync(vault, groups =>
        {
            existing = groups.FirstOrDefault(kept => kept.Conditions is [{ Rule: SmartRule.TagIs } only] && string.Equals(only.Value, tag, StringComparison.OrdinalIgnoreCase));
            return existing is null ? [.. groups, group] : null;
        }).ConfigureAwait(true);

        if (problem is not null)
        {
            ShowToast(problem, ToastTone.Warning);
            return;
        }

        ShowSmartGroup(vault, existing ?? group);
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
        ShowPlace(vault, ItemPlace.Smart, vault, smartGroup: group);
}
