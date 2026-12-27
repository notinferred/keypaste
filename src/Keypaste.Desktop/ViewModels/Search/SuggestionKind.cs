namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>What kind of thing a suggestion under the search bar is.</summary>
internal enum SuggestionKind
{
    Recent,
    Item,
    Folder,
    SmartGroup,
    Project,

    /// <summary>One environment of a project.</summary>
    Environment,
    Tag,
    Website,
    Search,

    /// <summary>Save this search, offered while a search is in effect.</summary>
    SaveSearch,

    /// <summary>A heading over a group, such as Saved searches, which takes no choice.</summary>
    Heading,
}
