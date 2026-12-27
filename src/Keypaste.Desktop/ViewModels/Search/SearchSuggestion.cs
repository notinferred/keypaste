using Keypaste.Core;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One row of the menu under the search bar: its icon, its words with what matched in the accent, its second line, what sits at its end and a trailing action.</summary>
internal sealed partial class SearchSuggestion : ObservableObject
{
    /// <summary>Whether the search shortcut began the search, so Return copies rather than opens.</summary>
    private readonly bool _handsBack;

    internal SearchSuggestion(SuggestionKind kind, string text, string detail = "", string trail = "", EntryRow? item = null, object? place = null, string? writes = null, bool handsBack = false)
    {
        Kind = kind;
        Text = text;
        Detail = detail;
        Trail = trail;
        Item = item;
        Place = place;
        Writes = writes;
        _handsBack = handsBack;
    }

    internal SuggestionKind Kind { get; }

    /// <summary>What it says; an item's title, a folder's or tag's name, a query.</summary>
    internal string Text { get; }

    /// <summary>Where what was typed lies in <see cref="Text"/>, drawn in the accent.</summary>
    internal IReadOnlyList<TextSpan> TextMarks { get; init; } = [];

    /// <summary>Its second line: an item's username, why it matched and where it is, or the term a folder, tag or website writes; empty for a query.</summary>
    internal string Detail { get; }

    /// <summary>Where what was typed lies in <see cref="Detail"/>, drawn in the accent.</summary>
    internal IReadOnlyList<TextSpan> DetailMarks { get; init; } = [];

    /// <summary>Whether it takes two lines, its second the detail.</summary>
    internal bool HasDetail => Detail.Length > 0;

    /// <summary>What sits at its end: an item's place, a saved search's count.</summary>
    internal string Trail { get; }

    internal EntryRow? Item { get; }

    /// <summary>What a folder, smart group, project or environment suggestion opens.</summary>
    internal object? Place { get; }

    /// <summary>Whether a line parts it from the rows above, as it begins a group of the menu.</summary>
    internal bool StartsGroup { get; set; }

    /// <summary>Whether its words are a machine name, such as a project's and its variables', drawn in the monospace as Items' list draws them.</summary>
    internal bool IsMono => Kind is SuggestionKind.Project or SuggestionKind.Environment || Item?.IsMachineName == true;

    /// <summary>The icon at its start: an item's kind, or what the row is.</summary>
    internal string Icon => Kind switch
    {
        SuggestionKind.Item => Item!.Icon,
        SuggestionKind.Recent => "clock",
        SuggestionKind.Folder => "folder",
        SuggestionKind.SmartGroup => "search",
        SuggestionKind.Project or SuggestionKind.Environment => "box",
        SuggestionKind.Tag => "hash",
        SuggestionKind.Website => "globe",
        SuggestionKind.SaveSearch => "plus",
        _ => "search",
    };

    /// <summary>A recent search can be forgotten by a button at the row's end, shown while the row is pointed at or chosen.</summary>
    internal bool HasAction => Kind is SuggestionKind.Recent;

    /// <summary>What the row's tooltip says: how an item is copied or opened from the keyboard; nothing for other rows.</summary>
    internal string? KeysHint => Kind != SuggestionKind.Item ? null
        : _handsBack ? UseText.CopyWithKeys(ShortcutText.ReturnKey, ShortcutText.ShiftChord("C"), ShortcutText.Chord("T"))
        : UseText.CopyOrOpenWithKeys(ShortcutText.Chord(ShortcutText.ReturnKey), ShortcutText.ReturnKey);

    /// <summary>The search it writes into the bar: a tag's or website's term, or a whole query; none for an item or a place, which open.</summary>
    internal string? Writes { get; }

    /// <summary>Whether it is a heading, which the arrows pass over and a press does not choose.</summary>
    internal bool IsHeading => Kind == SuggestionKind.Heading;

    /// <summary>The one the arrows rest on, which Return chooses.</summary>
    [ObservableProperty]
    internal partial bool IsActive { get; set; }

    /// <summary>Whether <paramref name="other"/>, from an earlier reading, stands for the same item, place or search.</summary>
    internal bool IsSameAs(SearchSuggestion other) => Kind == other.Kind && (Item, Place, other.Item, other.Place) switch
    {
        ({ } item, _, { } earlier, _) => item.IsSameItem(earlier),
        (_, FolderRow folder, _, FolderRow earlier) => folder.Vault == earlier.Vault && string.Equals(folder.GroupPath, earlier.GroupPath, StringComparison.Ordinal),
        (_, SmartGroupRow smart, _, SmartGroupRow earlier) => smart.Vault == earlier.Vault && string.Equals(smart.Group.Id, earlier.Group.Id, StringComparison.Ordinal),
        (_, ProjectRow or ProjectStage, _, _) => Place!.Equals(other.Place),
        _ => string.Equals(Text, other.Text, StringComparison.Ordinal),
    };

    /// <summary>What a screen reader says of it: its words and second line, which hold no value.</summary>
    public override string ToString() => string.Join(", ", new[] { Text, Detail, Trail }.Where(part => part.Length > 0));
}
