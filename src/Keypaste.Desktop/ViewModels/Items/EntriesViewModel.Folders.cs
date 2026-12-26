using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>Moving items between a vault's folders: the rows chosen together, Move to folder and a drag onto a folder.</summary>
internal sealed partial class EntriesViewModel
{
    private IReadOnlyList<EntryRow> _chosen = [];

    /// <summary>
    /// Every row chosen in the list, the selected one among them: the list sets it as Command- or Shift-clicks add rows, and Move to folder, a
    /// drag, Duplicate and Move to Trash act on them all.
    /// </summary>
    internal IReadOnlyList<EntryRow> Chosen
    {
        get => Selected is { } selected && _chosen.Contains(selected) ? _chosen : Selected is { } only ? [only] : [];
        set
        {
            _chosen = [.. value];
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChosenVault));
            OnPropertyChanged(nameof(OffersRowCopy));
            OnPropertyChanged(nameof(HasSeveralChosen));
            OnPropertyChanged(nameof(MoveTitle));

            FoldersMayDiffer();
        }
    }

    // Move's rows read the vault's folders, and each letter typed in the search can choose another item; opening the popover reads them anew.
    private void FoldersMayDiffer()
    {
        if (IsChoosingMove)
        {
            OnPropertyChanged(nameof(MoveMatches));
        }
    }

    /// <summary>Whether several items are chosen, so what is about one item has none to act on.</summary>
    internal bool HasSeveralChosen => Chosen.Count > 1;

    /// <summary>The vault every chosen row is in, whose folders they can move to, or null when none is chosen or they span vaults.</summary>
    internal AppVaultSession? ChosenVault =>
        Chosen is [var first, ..] && Chosen.All(row => ReferenceEquals(SessionOf(row), SessionOf(first))) ? SessionOf(first) : null;

    /// <summary>Whether the vault of every chosen row can be changed.</summary>
    private bool ChosenCanChange => Chosen.All(row => SessionOf(row).Changes.Allowed);

    /// <summary>
    /// Move to folder's menu, in the item's ⋯ menu and its context menu: the folders of the chosen items' vault, No folder, and New folder…, which moves
    /// them into the folder it makes. Only a heading while nothing, or items of two vaults, are chosen.
    /// </summary>
    internal IReadOnlyList<ListOrderChoice> MoveChoices
    {
        get
        {
            using var read = ChosenVault?.Read() ?? VaultRead.Locked;

            if (read.Vault is not { } vault)
            {
                return [new(Strings.MoveToFolder, Strings.MoveToFolder, null, null, null)];
            }

            IReadOnlyList<VaultFolder> folders;

            try
            {
                folders = VaultSection.FoldersOf(vault);
            }
            catch (ObjectDisposedException)
            {
                return [];
            }

            return
            [
                .. folders.Select(folder => new ListOrderChoice(folder.Name, folder.Name, "folder", MoveToCommand, folder.GroupPath) { Count = UseText.Count(folder.Count, hideZero: true) }),
                new(Strings.NoFolder, Strings.NoFolder, "minus", MoveToCommand, string.Empty),
                new(Strings.NewFolderLabel, Strings.NewFolderLabel, "folder-plus", NewFolderForChosenItemsCommand, null),
            ];
        }
    }

    /// <summary>One of Move to folder's folders, by its group path, or No folder for an empty path.</summary>
    [RelayCommand(CanExecute = nameof(ChosenCanChange))]
    private async Task MoveToAsync(string? groupPath)
    {
        IsChoosingMove = false;

        if (groupPath is not null)
        {
            await MoveChosenAsync(groupPath).ConfigureAwait(true);
        }
    }

    /// <summary>Move to folder's New folder…; the shell asks for the name.</summary>
    internal Action? NewFolderForChosen { get; init; }

    [RelayCommand(CanExecute = nameof(ChosenCanChange))]
    private void NewFolderForChosenItems()
    {
        IsChoosingMove = false;
        NewFolderForChosen?.Invoke();
    }

    /// <summary>Whether DESIGN's Move popover is open under the item's ⋯: a query, the folders it matches and New folder….</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MoveMatches), nameof(MoveTitle))]
    internal partial bool IsChoosingMove { get; set; }

    /// <summary>What the Move popover's query narrows its folders to, by name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MoveMatches))]
    internal partial string MoveQuery { get; set; } = string.Empty;

    /// <summary>The Move popover's prompt, naming what moves.</summary>
    internal string MoveTitle => Chosen switch
    {
        [var one] => $"Move {one.SentenceName} to…",
        var several => $"Move {UseText.Items(several.Count)} to…",
    };

    /// <summary>
    /// Move's popover's rows (312): No folder first, which moves the items out of every folder, then the vault's folders, those whose names hold
    /// the query, each with its count; the place every chosen item is in already is checked instead. New folder… stays apart at the popover's foot.
    /// </summary>
    internal IReadOnlyList<ListOrderChoice> MoveMatches =>
        [.. MoveChoices.Where(choice => choice.IsChoice && !ReferenceEquals(choice.Command, NewFolderForChosenItemsCommand)
            && (MoveQuery.Length == 0 || choice.Name.Contains(MoveQuery.Trim(), StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(choice => choice.Parameter is string { Length: > 0 })
            .Select(choice => choice with { IsCurrent = Equals(choice.Parameter, ChosenFolder) })];

    /// <summary>The group path every chosen row is in, empty for none, or null while they are in different places.</summary>
    private string? ChosenFolder => Chosen.Select(row => row.GroupPath).Distinct(StringComparer.Ordinal).ToList() is [var one] ? one : null;

    /// <summary>The item's ⋯ › Move to…: the popover with an empty query.</summary>
    [RelayCommand(CanExecute = nameof(ChosenCanChange))]
    private void BeginMove()
    {
        MoveQuery = string.Empty;
        IsChoosingMove = true;
    }

    /// <summary>Return in the query: the first folder it matches.</summary>
    [RelayCommand]
    private Task MoveToFirstMatchAsync() => MoveMatches is [var first, ..] ? MoveToAsync(first.Parameter as string) : Task.CompletedTask;

    [RelayCommand]
    private void CloseMove() => IsChoosingMove = false;

    /// <summary>What a drag of the chosen rows onto a folder says it would do, or null when they cannot go there.</summary>
    /// <param name="vault">The folder's vault.</param>
    /// <param name="groupPath">The folder's group path, or empty for No folder.</param>
    internal string? MoveCaption(AppVaultSession vault, string groupPath)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(groupPath);

        if (!vault.Changes.Allowed || !ReferenceEquals(ChosenVault, vault) || Moving(groupPath).Count == 0)
        {
            return null;
        }

        var moving = Moving(groupPath);
        var what = moving.Count == 1 ? moving[0].SentenceName : UseText.Items(moving.Count);
        return SightNote(moving, groupPath, moved: false) is { } note
            ? $"Move {what} to {DestinationName(groupPath)}. {note}"
            : $"Move {what} to {DestinationName(groupPath)}";
    }

    /// <summary>The chosen rows not already in the folder.</summary>
    private List<EntryRow> Moving(string groupPath) => [.. Chosen.Where(row => !string.Equals(row.GroupPath, groupPath, StringComparison.Ordinal))];

    private static string DestinationName(string groupPath) => groupPath.Length == 0 ? Strings.NoFolder : VaultFolders.NameOf(groupPath);

    /// <summary>
    /// Says which attached agents a move lets see more or less of the items, since an agent's globs match group paths; null when none.
    /// Only the vault in view has a picture of its agents, so a move in another listed vault says nothing.
    /// </summary>
    private string? SightNote(List<EntryRow> moving, string groupPath, bool moved)
    {
        using var read = _session.Read();

        if (_activity?.Current is not { } picture || read.Vault is not { } vault)
        {
            return null;
        }

        List<AgentSightChange> changes = [];

        foreach (var row in moving.Where(IsHome))
        {
            changes.AddRange(picture.SeeingAfterMove(row.Name, new EntryName(groupPath, row.Title), vault.Tags(row.Name) ?? []).Agents);
        }

        return SightNotes.Of(changes, several: moving.Count > 1, moved);
    }

    /// <summary>
    /// Move to folder: moves every chosen row into the folder in one save; a moved item the list no longer holds leaves it at once, and a toast
    /// says where they went, with Undo, which moves each back, and when the move changes which
    /// agents see them (replacing the item held in the list it left).
    /// </summary>
    /// <param name="groupPath">The folder's group path, or empty for No folder.</param>
    /// <returns>Whether anything moved.</returns>
    internal async Task<bool> MoveChosenAsync(string groupPath)
    {
        ArgumentNullException.ThrowIfNull(groupPath);

        if (ChosenVault is not { } session)
        {
            Error = Chosen.Count == 0 ? "Choose an item to move first." : "Items from two vaults cannot move to one folder. Choose items of one vault.";
            return false;
        }

        var moving = Moving(groupPath);

        if (moving.Count == 0)
        {
            return false;
        }

        CloseOtherForms();
        var note = SightNote(moving, groupPath, moved: true);
        var write = await session.WriteAsync(
            vault =>
            {
                // Every refusal is found before anything moves, so a move is all or none; two items of one title cannot share the folder.
                foreach (var row in moving)
                {
                    var refusal = moving.Count(other => string.Equals(other.Title, row.Title, StringComparison.Ordinal)) > 1
                        ? OrganizeOutcome.DestinationOccupied
                        : vault.RelocationRefusal(row.Name, new EntryName(groupPath, row.Title));

                    if (refusal is { } refused)
                    {
                        return new FolderMove([], row, refused);
                    }
                }

                List<(EntryName From, EntryName To)> moved = [];

                foreach (var row in moving)
                {
                    if (vault.MoveEntry(row.Name, groupPath, out var to) == OrganizeOutcome.Moved && to is not null)
                    {
                        moved.Add((row.Name, to with { Uuid = row.Uuid }));
                    }
                }

                return new FolderMove(moved, null, default);
            },
            result => result.Moved.Count > 0,
            About(session, moving)).ConfigureAwait(true);

        if (write.Problem("move them again") is { } problem)
        {
            Error = problem;
            return false;
        }

        if (write.Value is { RefusedRow: { } refusedRow } refused)
        {
            Error = Refusal(refused.Refusal, new EntryName(groupPath, refusedRow.Title));
            return false;
        }

        var moves = write.Value!.Moved;
        Error = null;
        FollowPlaces();
        bool Reverse(Vault vault) => MoveBack(vault, moves);
        var said = moves.Count == 1 ? $"Moved to {DestinationName(groupPath)}." : $"Moved {UseText.Items(moves.Count)} to {DestinationName(groupPath)}.";
        var offer = OfferFoldersUndo?.Invoke(session, note is null ? said : $"{said} {note}", Reverse);
        HoldFoldersUndo(Reverse, session, () => FollowPlaces(), offer);
        FoldersChanged?.Invoke(session);
        return true;
    }

    /// <summary>Reports a move in a notice whose Undo works from any screen; the shell shows it and answers that Undo.</summary>
    internal Func<AppVaultSession, string, Func<Vault, bool>, ToastAction>? OfferFoldersUndo { get; init; }

    /// <summary>Takes away the notice offering an Undo already done.</summary>
    internal Action<ToastAction>? WithdrawOffer { get; init; }

    /// <summary>Keeps the undo of a move or a folder's deletion for ⌘Z here, its report being in a notice.</summary>
    internal void HoldFoldersUndo(Func<Vault, bool> reverse, AppVaultSession session, Action show, ToastAction? offer) =>
        Offer(new Undoable(reverse, show, Vault: session, InNotice: offer), null);

    /// <summary>The folder whose item this screen has an unsaved edit or a new item's draft in, or null while it holds neither.</summary>
    internal (AppVaultSession Vault, string GroupPath)? DraftPlace =>
        _newItem is { UnsavedDraft: not null } form ? (_session, form.Folder)
        : Detail is { UnsavedDraft: not null } pane ? (_selectionVault ?? _session, pane.GroupPath)
        : null;

    /// <summary>
    /// Shows where everything is once items or folders changed place, whichever way: the list, its sections by folder and the open item's
    /// pane. The open item closes where the list no longer holds it, unless a form is open.
    /// </summary>
    /// <param name="from">A folder renamed or deleted, by the path it had, or null when only items moved.</param>
    /// <param name="to">The path it has now, or null once deleted.</param>
    internal void FollowPlaces(string? from = null, string? to = null)
    {
        if (from is not null && _folder is { } shown && VaultFolders.Holds(from, shown, StringComparison.Ordinal))
        {
            _folder = Followed(shown, from, to);
            _place = _folder is null ? ItemPlace.All : _place;
            OnPropertyChanged(nameof(Place));
            OnPropertyChanged(nameof(OrderChoices));
            OnPropertyChanged(nameof(ListTitle));
        }

        if (from is not null && _newItem is { } form && VaultFolders.Holds(from, form.Folder, StringComparison.Ordinal))
        {
            form.Folder = Followed(form.Folder, from, to) ?? string.Empty;
        }

        _pinned = null;
        ReadList(holdsOpenItem: !HoldsNoForm);
    }

    /// <summary>The path a folder beneath <paramref name="from"/> has once that folder is at <paramref name="to"/>, or null once it is deleted.</summary>
    internal static string? Followed(string path, string from, string? to) => to is null ? null : to + path[from.Length..];

    /// <summary>Undo of a move: every item back where it was, or none when any one's place is taken or it is gone, so an undo never half applies.</summary>
    private static bool MoveBack(Vault vault, IReadOnlyList<(EntryName From, EntryName To)> moves)
    {
        if (moves.Any(move => vault.RelocationRefusal(move.To, new EntryName(move.From.GroupPath, move.To.Title)) is not null))
        {
            return false;
        }

        foreach (var (from, to) in moves)
        {
            vault.MoveEntry(to, from.GroupPath, out _);
        }

        return true;
    }

    /// <summary>What one Move to folder did: each item's name before and after, or the row refused and why, when nothing moved.</summary>
    private sealed record FolderMove(IReadOnlyList<(EntryName From, EntryName To)> Moved, EntryRow? RefusedRow, OrganizeOutcome Refusal);

    /// <summary>Tells the shell a vault's folders or their counts changed, so its sidebar counts them again.</summary>
    internal Action<AppVaultSession>? FoldersChanged { get; init; }
}
