using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>Items' list narrowed to one kind of item from the list header's All kinds menu, inside whatever place it shows.</summary>
internal sealed partial class EntriesViewModel
{
    /// <summary>The kinds the All kinds menu offers, after All kinds itself.</summary>
    internal static IReadOnlyList<ItemPlace> Kinds { get; } =
        [ItemPlace.Logins, ItemPlace.ApiKeys, ItemPlace.Notes, ItemPlace.Databases, ItemPlace.Servers, ItemPlace.Cards, ItemPlace.Other];

    private ItemPlace _kind = ItemPlace.All;

    /// <summary>The kind the list is narrowed to, or <see cref="ItemPlace.All"/>; set by the shell when the screen is made, and by the menu.</summary>
    internal ItemPlace Kind
    {
        get => _kind;
        set
        {
            var kind = value == ItemPlace.All || Kinds.Contains(value) ? value : ItemPlace.All;

            if (_kind == kind)
            {
                return;
            }

            _kind = kind;
            OnPropertyChanged(nameof(Kind));
            OnPropertyChanged(nameof(KindTitle));
            OnPropertyChanged(nameof(KindChoices));
            _pinned = null;
            Filter();
            ClosePaneTheListHid();
            KindChanged?.Invoke(kind);
        }
    }

    /// <summary>Tells the shell the kind chosen, which it keeps while the screen is rebuilt.</summary>
    internal Action<ItemPlace>? KindChanged { get; init; }

    /// <summary>What the All kinds menu's button reads: All kinds, or the kind chosen.</summary>
    internal string KindTitle => _kind == ItemPlace.All ? Strings.AllKinds : ItemPlaces.Title(_kind);

    /// <summary>The All kinds menu's rows: All kinds, a line, then each kind, the one in force marked.</summary>
    internal IReadOnlyList<KindChoice> KindChoices =>
        [new KindChoice(ItemPlace.All, _kind == ItemPlace.All, ChooseKindCommand), KindChoice.Line, .. Kinds.Select(kind => new KindChoice(kind, kind == _kind, ChooseKindCommand))];

    [RelayCommand]
    private void ChooseKind(ItemPlace kind)
    {
        // A kind change also releases an item pinned outside its current search or place.
        if (kind != Kind && Selected is { } row && PaneDraft is { } draft && AskDiscard is { } ask
            && ((kind != ItemPlace.All && !ItemPlaces.Holds(kind, row.Kind)) || !InScope(row)
                || (IsSearching && !_matches.ContainsKey((SessionOf(row), row.Uuid, row.Name)))))
        {
            ask(draft, () => Kind = kind, null);
            return;
        }

        Kind = kind;
    }

    /// <summary>What the list header's order menu reads: the sort in force, such as Recent.</summary>
    internal string OrderTitle => SortChoices.FirstOrDefault(sort => sort.Arrow is not null)?.Name ?? Strings.SortBy;

    /// <summary>The kind the list is narrowed to, else the place it shows, whose kind New makes.</summary>
    internal ItemPlace KindOrPlace => _kind == ItemPlace.All ? Place : _kind;

    /// <summary>Whether a row is of the kind the list is narrowed to.</summary>
    private bool OfKind(EntryRow row) => _kind == ItemPlace.All || ItemPlaces.Holds(_kind, row.Kind);
}
