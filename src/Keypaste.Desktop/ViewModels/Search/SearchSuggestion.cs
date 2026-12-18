using Keypaste.Core;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>One suggestion under the search bar: its icon or tile, its words with what matched bold, its second line, and a trailing action.</summary>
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

    /// <summary>Where what was typed lies in <see cref="Text"/>, drawn bold.</summary>
    internal IReadOnlyList<TextSpan> TextMarks { get; init; } = [];

    /// <summary>Its second line: why an item matched, or the term a folder, tag or website writes; empty for a query.</summary>
    internal string Detail { get; }

    /// <summary>Where what was typed lies in <see cref="Detail"/>, drawn bold.</summary>
    internal IReadOnlyList<TextSpan> DetailMarks { get; init; } = [];

    /// <summary>Whether it takes two lines, its second the detail, so its row is 48 tall rather than 32.</summary>
    internal bool HasDetail => Detail.Length > 0;

    /// <summary>What sits at its end: an item's folder or vault.</summary>
    internal string Trail { get; }

    internal EntryRow? Item { get; }

    /// <summary>The sidebar's row a folder or smart group suggestion opens.</summary>
    internal object? Place { get; }

    internal bool HasTile => Item is not null;

    internal string Icon => Kind switch
    {
        SuggestionKind.Recent => "clock",
        SuggestionKind.Folder => "folder",
        SuggestionKind.SmartGroup => "folder-search",
        SuggestionKind.Tag => "tag",
        SuggestionKind.Website => "globe",
        SuggestionKind.SaveSearch => "plus",
        _ => "search",
    };

    /// <summary>A recent search can be forgotten and an item's password copied, by a button at the row's end.</summary>
    internal bool HasAction => Kind is SuggestionKind.Recent or SuggestionKind.Item;

    internal string ActionIcon => Kind == SuggestionKind.Recent ? "x" : "key";

    internal string ActionLabel => Kind == SuggestionKind.Recent ? Strings.RemoveFromRecentSearches
        : _handsBack ? UseText.CopyWithKeys(ReturnKey, ShortcutText.ShiftChord("C"), ShortcutText.Chord("T"))
        : UseText.CopyOrOpenWithKeys(ShortcutText.Chord(ReturnKey), ReturnKey);

    private static string ReturnKey => OperatingSystem.IsMacOS() ? "↩" : "Enter";

    /// <summary>The search it writes into the bar: a tag's or website's term, or a whole query; none for an item or a place, which open.</summary>
    internal string? Writes { get; }

    /// <summary>Whether it is a heading, which the arrows pass over and a press does not choose.</summary>
    internal bool IsHeading => Kind == SuggestionKind.Heading;

    /// <summary>The one the arrows rest on, which Return chooses.</summary>
    [ObservableProperty]
    internal partial bool IsActive { get; set; }

    /// <summary>What a screen reader says of it: its words and second line, which hold no value.</summary>
    public override string ToString() => string.Join(", ", new[] { Text, Detail, Trail }.Where(part => part.Length > 0));
}
