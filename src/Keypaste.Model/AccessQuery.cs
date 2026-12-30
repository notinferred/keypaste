namespace Keypaste.Model;

/// <summary>What an agent searches for: any of text, a host, a kind, an item it is related to and a project, all of which must match.</summary>
/// <param name="Text">Words, each found ignoring case in a title, host, username, group, project, stage or field name, as <c>SearchMatcher</c> matches them.</param>
/// <param name="Host">A host or URL, matched by its registrable domain, its own host ranked first.</param>
/// <param name="Kind">The kind of item.</param>
/// <param name="RelatedTo">An entry's handle as <see cref="EntryHandle.For"/> makes it, matching the items linked to that one; one no entry has, or two, matches nothing.</param>
/// <param name="Project">A project, matched ordinally, matching its members in any environment.</param>
public sealed record AccessQuery(string? Text = null, string? Host = null, ItemKind? Kind = null, string? RelatedTo = null, string? Project = null)
{
    /// <summary>The most items one search's reply carries between a vault's owner and a bridge.</summary>
    public const int MaximumResults = 25;

    /// <summary>The most links one item carries.</summary>
    public const int MaximumLinks = 8;

    /// <summary>The most projects one search names.</summary>
    public const int MaximumProjects = 8;

    /// <summary>The most environments one project names.</summary>
    public const int MaximumEnvironments = 8;

    /// <summary>The longest text, host, handle or project a search carries to the vault's owner.</summary>
    public const int MaximumPartLength = 256;

    /// <summary>How many of the best matches to pass over, because earlier pages of the same search gave them.</summary>
    public int Skip { get; init; }

    /// <summary>The handle of the last item those pages gave, or null for the first page or where none can be named.</summary>
    /// <remarks>The vault may have changed since, so this and not <see cref="Skip"/> alone says where the page starts (<c>AccessIndex.Find</c>).</remarks>
    public string? After { get; init; }

    /// <summary>Whether it asks for nothing, which <c>AccessIndex.Find</c> refuses.</summary>
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Text) && string.IsNullOrWhiteSpace(Host) && Kind is null && string.IsNullOrWhiteSpace(RelatedTo)
        && string.IsNullOrWhiteSpace(Project);
}

/// <summary>Another item one shares a site, a project or an account with, or that one's fields reference or are referenced by.</summary>
/// <param name="Name">The other item.</param>
/// <param name="Site">The registrable domain both origins belong to, or null when they share none.</param>
/// <param name="Projects">The projects both are members of, in any environment, ordinally.</param>
public sealed record AccessLink(EntryName Name, string? Site, IReadOnlyList<string> Projects)
{
    /// <summary>Whether both show the same username, ordinally; only an item a search shows whole carries one.</summary>
    public bool SameAccount { get; init; }

    /// <summary>Whether one of this item's fields holds a KeePass reference to the other by its UUID.</summary>
    public bool References { get; init; }

    /// <summary>Whether one of the other item's fields holds a KeePass reference to this one by its UUID.</summary>
    public bool ReferencedBy { get; init; }

    /// <summary>Whether it links by nothing, which no link carries.</summary>
    public bool IsEmpty => Site is null && Projects.Count == 0 && !SameAccount && !References && !ReferencedBy;

    internal int Strength => (Site is null ? 0 : 1) + Projects.Count + (SameAccount ? 1 : 0) + (References || ReferencedBy ? 1 : 0);
}

/// <summary>An item a search found, with the items it is linked to.</summary>
/// <param name="Entry">The item.</param>
/// <param name="Links">The items it is linked to, the most shared first, at most <see cref="AccessQuery.MaximumLinks"/>.</param>
public sealed record FoundAccess(IndexedEntry Entry, IReadOnlyList<AccessLink> Links)
{
    /// <summary>The ids of the project key the search named that another match holds too, on this page or another; empty for any other search.</summary>
    public IReadOnlyList<string> SharedKeys { get; init; } = [];

    /// <summary>Whether its names alone are larger than one message, so a bridge is sent only its handle.</summary>
    public bool IsTooLarge { get; init; }

    /// <summary>The links a bridge is sent with the item, none for one too large.</summary>
    internal IReadOnlyList<AccessLink> SentLinks => IsTooLarge ? [] : Links;
}

/// <summary>A project the items a search found belong to, as the searched items show it.</summary>
/// <param name="Name">The project.</param>
/// <param name="Environments">The environments its searched members are in, ordinally, at most <see cref="AccessQuery.MaximumEnvironments"/>.</param>
/// <param name="Items">How many searched items are its members.</param>
public sealed record AccessProject(string Name, IReadOnlyList<string> Environments, int Items);
