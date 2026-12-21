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
    /// Every row chosen in the list, the selected one among them: the list sets it as Command- or Shift-clicks add rows, and Move to folder and a
    /// drag act on them all.
    /// </summary>
    internal IReadOnlyList<EntryRow> Chosen
    {
        get => Selected is { } selected && _chosen.Contains(selected) ? _chosen : Selected is { } only ? [only] : [];
        set
        {
            _chosen = [.. value];
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChosenVault));
            OnPropertyChanged(nameof(MoveChoices));
            OnPropertyChanged(nameof(MoveMatches));
            OnPropertyChanged(nameof(MoveTitle));
        }
    }

    /// <summary>The vault every chosen row is in, whose folders they can move to, or null when none is chosen or they span vaults.</summary>
    internal AppVaultSession? ChosenVault =>
        Chosen is [var first, ..] && Chosen.All(row => ReferenceEquals(SessionOf(row), SessionOf(first))) ? SessionOf(first) : null;

    /// <summary>
    /// Move to folder's menu, in the item's ⋯ menu and its context menu: the folders of the chosen items' vault, its top level, and New folder…, which moves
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
                folders = VaultFolders.Read(vault);
            }
            catch (ObjectDisposedException)
            {
                return [];
            }

            return
            [
                .. folders.Select(folder => new ListOrderChoice(folder.Name, folder.Name, "folder", MoveToCommand, folder.GroupPath)),
                new(Strings.NoFolder, Strings.NoFolder, "minus", MoveToCommand, string.Empty),
                new(Strings.NewFolderLabel, Strings.NewFolderLabel, "folder-plus", NewFolderForChosenItemsCommand, null),
            ];
        }
    }

    /// <summary>One of Move to folder's folders, by its group path, or the top level for empty.</summary>
    [RelayCommand]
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

    [RelayCommand]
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
        [var one] => $"Move {one.DisplayName} to…",
        var several => $"Move {UseText.Items(several.Count)} to…",
    };

    /// <summary>
    /// Move's popover's rows (312): No folder first, which moves the items out of every folder, then the vault's folders, those whose names hold
    /// the query; the place every chosen item is in already is checked. New folder… stays apart at the popover's foot.
    /// </summary>
    internal IReadOnlyList<ListOrderChoice> MoveMatches =>
        [.. MoveChoices.Where(choice => choice.IsChoice && !ReferenceEquals(choice.Command, NewFolderForChosenItemsCommand)
            && (MoveQuery.Length == 0 || choice.Name.Contains(MoveQuery.Trim(), StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(choice => choice.Parameter is string { Length: > 0 })
            .Select(choice => choice with { IsCurrent = Equals(choice.Parameter, ChosenFolder) })];

    /// <summary>The group path every chosen row is in, empty for none, or null while they are in different places.</summary>
    private string? ChosenFolder => Chosen.Select(row => row.GroupPath).Distinct(StringComparer.Ordinal).ToList() is [var one] ? one : null;

    /// <summary>The item's ⋯ › Move to…: the popover with an empty query.</summary>
    [RelayCommand]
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
    /// <param name="groupPath">The folder's group path, or empty for the vault's top level.</param>
    internal string? MoveCaption(AppVaultSession vault, string groupPath)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(groupPath);

        if (!ReferenceEquals(ChosenVault, vault) || Moving(groupPath).Count == 0)
        {
            return null;
        }

        var moving = Moving(groupPath);
        var what = moving.Count == 1 ? moving[0].DisplayName : UseText.Items(moving.Count);
        return SightNote(moving, groupPath) is { } note
            ? $"Move {what} to {DestinationName(groupPath)}. {note}"
            : $"Move {what} to {DestinationName(groupPath)}";
    }

    /// <summary>The chosen rows not already in the folder.</summary>
    private List<EntryRow> Moving(string groupPath) => [.. Chosen.Where(row => !string.Equals(row.GroupPath, groupPath, StringComparison.Ordinal))];

    private static string DestinationName(string groupPath) => groupPath.Length == 0 ? "the vault's top level" : VaultFolders.NameOf(groupPath);

    /// <summary>
    /// Says which attached agents a move would let see more or less of the items, since an agent's globs match group paths; null when none.
    /// Only the vault in view has a picture of its agents, so a move in another listed vault says nothing.
    /// </summary>
    private string? SightNote(List<EntryRow> moving, string groupPath)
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

        return SightNotes.Of(changes, several: moving.Count > 1);
    }

    /// <summary>
    /// Move to folder: moves every chosen row into the folder in one save; a moved item the list no longer holds leaves it at once, and a toast
    /// says where they went, with Show, which opens the folder with the item, and Undo, which moves each back, and when the move changes which
    /// agents see them (replacing the item held in the list it left).
    /// </summary>
    /// <param name="groupPath">The folder's group path, or empty for the vault's top level.</param>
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
        var note = SightNote(moving, groupPath);
        var selected = Selected;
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
            result => result.Moved.Count > 0).ConfigureAwait(true);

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
        var followed = selected is not null && moves.FirstOrDefault(move => move.From == selected.Name) is { To: { } to } ? to : null;

        // The selected item is let go before the list is read again, so a list that no longer holds it lets it leave rather than holding it in place.
        if (followed is not null)
        {
            Select(null);
        }

        Reload();

        if (followed is not null && Rows.Any(row => row.Is(followed) && SameVault(row, session)))
        {
            SelectIfListed(followed, session);
        }

        var undo = new Undoable(vault => MoveBack(vault, moves), () => Reload(), Vault: session);
        _undo = undo;
        Notice = null;
        NotifyUndoChanged();
        var shown = followed ?? moves[0].To;
        var said = moves.Count == 1 ? $"Moved to {DestinationName(groupPath)}." : $"Moved {UseText.Items(moves.Count)} to {DestinationName(groupPath)}.";
        OfferInToast?.Invoke(
            note is null ? said : $"{said} {note}",
            new ToastAction(Strings.Show, () => ShowMoved?.Invoke(shown, session)),
            new ToastAction(Strings.Undo, () =>
            {
                if (ReferenceEquals(_undo, undo))
                {
                    UndoCommand.Execute(null);
                }
            }));
        FoldersChanged?.Invoke(session);
        return true;
    }

    /// <summary>Says a change in a toast with two things it offers, such as a move's Show and Undo.</summary>
    internal Action<string, ToastAction, ToastAction>? OfferInToast { get; init; }

    /// <summary>Opens where a moved item now is, with it selected.</summary>
    internal Action<EntryName, AppVaultSession>? ShowMoved { get; init; }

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

    /// <summary>The vault of the item the pane shows, or null while none is open.</summary>
    internal AppVaultSession? OpenItemVault => Detail is null ? null : _selectionVault ?? _session;

    /// <summary>Tells the shell a vault's folders or their counts changed, so its sidebar counts them again.</summary>
    internal Action<AppVaultSession>? FoldersChanged { get; init; }
}
