using Keypaste.Core.Approval;

namespace Keypaste.Core;

/// <summary>What an agent searches for: any of text, a host, a kind, an item it is related to and a project, all of which must match.</summary>
/// <param name="Text">Words, each found ignoring case in a title, host, username, group, project, stage or field name, as <see cref="SearchMatcher"/> matches them.</param>
/// <param name="Host">A host or URL, matched by its registrable domain, its own host ranked first.</param>
/// <param name="Kind">The kind of item.</param>
/// <param name="RelatedTo">An entry's handle as <see cref="EntryHandle.For"/> makes it, matching the items linked to that one; one no entry has, or two, matches nothing.</param>
/// <param name="Project">A project, matched ordinally, matching its members in any environment.</param>
public sealed record AccessQuery(string? Text = null, string? Host = null, ItemKind? Kind = null, string? RelatedTo = null, string? Project = null)
{
    /// <summary>The longest text, host, handle or project a search carries to the vault's owner.</summary>
    public const int MaximumPartLength = 256;

    /// <summary>How many of the best matches to pass over, because earlier pages of the same search gave them.</summary>
    public int Skip { get; init; }

    /// <summary>The handle of the last item those pages gave, or null for the first page or where none can be named.</summary>
    /// <remarks>The vault may have changed since, so this and not <see cref="Skip"/> alone says where the page starts (<see cref="AccessIndex.Find"/>).</remarks>
    public string? After { get; init; }

    /// <summary>Whether it asks for nothing, which <see cref="AccessIndex.Find"/> refuses.</summary>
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
/// <param name="Links">The items it is linked to, the most shared first, at most <see cref="AccessIndex.MaximumLinks"/>.</param>
public sealed record FoundAccess(IndexedEntry Entry, IReadOnlyList<AccessLink> Links)
{
    /// <summary>The ids of the project key the search named that another match holds too, on this page or another; empty for any other search.</summary>
    public IReadOnlyList<string> SharedKeys { get; init; } = [];

    /// <summary>Whether its names alone are larger than one message, so a bridge is sent only its handle.</summary>
    public bool IsTooLarge { get; init; }

    /// <summary>The links a bridge is sent with the item, none for one too large.</summary>
    internal IReadOnlyList<AccessLink> SentLinks => IsTooLarge ? [] : Links;
}

/// <summary>One page of a search.</summary>
/// <param name="Found">The page's items, best first.</param>
/// <param name="Matched">How many items matched in all, those passed over included.</param>
/// <param name="Passed">How many matches come before the page.</param>
public sealed record AccessPage(IReadOnlyList<FoundAccess> Found, int Matched, int Passed);

/// <summary>A project the items a search found belong to, as the searched items show it.</summary>
/// <param name="Name">The project.</param>
/// <param name="Environments">The environments its searched members are in, ordinally, at most <see cref="AccessIndex.MaximumEnvironments"/>.</param>
/// <param name="Items">How many searched items are its members.</param>
public sealed record AccessProject(string Name, IReadOnlyList<string> Environments, int Items);

/// <summary>Searches the entries an exposure admits, links each one found to the others it shares a site, a project or an account with or references, and names their projects.</summary>
/// <remarks>Links are found only among the entries searched, so an entry the exposure leaves out is never named by one.</remarks>
public static class AccessIndex
{
    /// <summary>The most names one listing will walk out of a vault.</summary>
    /// <remarks>
    /// <para>
    /// It bounds a listing only: a search reads every item the exposure reaches, so that no match is missed and its count is true.
    /// </para>
    /// <para>
    /// <b>This bounds the work, not the answer.</b> What an agent sees of a listing is bounded by what
    /// one frame can carry, decided in <see cref="Ipc.ApproverProtocol"/>, the only place that
    /// knows what a name costs once it is escaped.
    /// </para>
    /// <para>
    /// <b>It sits deliberately above the most names any frame could hold</b>, under nine hundred, since each name carries its item's
    /// handle. A cap below that would drop names the encoder never sees, and the encoder would then report as complete a listing that
    /// was not. <c>ApproverProtocolTests.NoFrameCanHoldMoreNamesThanTheListersCap</c> keeps the two numbers apart.
    /// </para>
    /// </remarks>
    public const int MaximumNames = 4096;

    /// <summary>The most items one search's reply carries between a vault's owner and a bridge.</summary>
    public const int MaximumResults = 25;

    /// <summary>The most items an agent is shown at once; a search says how many more matched and gives the next ones when asked again.</summary>
    public const int MaximumShown = 5;

    /// <summary>The most links one item carries.</summary>
    public const int MaximumLinks = 8;

    /// <summary>The most projects one search names.</summary>
    public const int MaximumProjects = 8;

    /// <summary>The most environments one project names.</summary>
    public const int MaximumEnvironments = 8;

    /// <summary>The entries an exposure reaches, each as its reach shows it.</summary>
    /// <param name="index">Every entry, as <see cref="Vault.ReadSavedIndex"/> reads them.</param>
    /// <param name="sight">What may be named.</param>
    /// <returns>The admitted entries, in the vault's order.</returns>
    public static IReadOnlyList<IndexedEntry> Admitted(IEnumerable<IndexedEntry> index, IAgentSight sight)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(sight);

        return
        [
            .. index
                .Select(entry => (Entry: entry, Reach: sight.Reach(entry.Listing.Name, entry.Listing.Tags)))
                .Where(admitted => admitted.Reach != ExposureReach.None)
                .Select(admitted => admitted.Entry.Within(admitted.Reach)),
        ];
    }

    /// <summary>The entries matching a query, best first, each with its links among <paramref name="entries"/>.</summary>
    /// <param name="entries">The entries to search, which the exposure has already admitted.</param>
    /// <param name="query">What to match; every part given must match, and <see cref="AccessQuery.Skip"/> with <see cref="AccessQuery.After"/> says where the page starts.</param>
    /// <param name="limit">The most items on the page.</param>
    /// <returns>
    /// The page, how many matched and how many of those come before it. With <see cref="AccessQuery.After"/> it starts just after that item
    /// wherever it stands now, but never later than <see cref="AccessQuery.Skip"/>, and at the first match when the item no longer matches:
    /// so an item removed or added between two pages may show one again and never makes the page pass one over; only an item that itself
    /// moved ahead of the last one shown is not on it. The order is <see cref="AccessMatch.Rank"/>'s: a field of exactly that name, then the exact host, then every word
    /// in the title, then the same site, then every word in its other names; within each, the host above its site, then the text's score
    /// (<see cref="SearchMatcher"/>), then how much each shares with the related item, then group, title and UUID ordinally, so asking again
    /// gives the same order. A host that does not parse, or a handle no entry or more than one has, matches nothing; a project matches its
    /// members in any environment.
    /// </returns>
    /// <exception cref="ArgumentException">The query is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is below 1.</exception>
    public static AccessPage Find(IReadOnlyList<IndexedEntry> entries, AccessQuery query, int limit = MaximumResults)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var matcher = new AccessMatcher(query);
        var handle = string.IsNullOrWhiteSpace(query.RelatedTo) ? null : query.RelatedTo.Trim();
        IndexedEntry? related = null;

        if (handle is not null)
        {
            if (entries.Where(entry => IsNamed(entry, handle)).Take(2).ToList() is not [var only])
            {
                return new AccessPage([], 0, 0);
            }

            related = only;
        }

        List<(IndexedEntry Entry, string? Variable)> matched =
        [
            .. entries
                .Select(entry => (Entry: entry, Match: matcher.Match(entry), Link: related is null ? null : Link(related, entry)))
                .Where(found => found.Match is not null && (related is null || found.Link is not null))
                .OrderByDescending(found => found.Match!.Rank)
                .ThenByDescending(found => found.Link?.Strength ?? 0)
                .ThenBy(found => found.Entry.Listing.Name.GroupPath, StringComparer.Ordinal)
                .ThenBy(found => found.Entry.Listing.Name.Title, StringComparer.Ordinal)
                .ThenBy(found => found.Entry.Listing.Name.Uuid, StringComparer.Ordinal)
                .Select(found => (found.Entry, found.Match!.Variable)),
        ];
        var shared = matched.SelectMany(found => KeysNamed(found.Entry, found.Variable)).GroupBy(key => key).Where(same => same.Skip(1).Any()).Select(same => same.Key).ToHashSet();

        var passed = Math.Min(query.Skip, query.After is { } after ? matched.FindLastIndex(found => IsNamed(found.Entry, after)) + 1 : matched.Count);

        return new AccessPage([.. matched.Skip(passed).Take(limit).Select(found => new FoundAccess(found.Entry, Linked(found.Entry, entries))
        {
            SharedKeys = [.. KeysNamed(found.Entry, found.Variable).Where(shared.Contains).Select(key => key.ToString())],
        })], matched.Count, passed);
    }

    /// <summary>Each key of a project an item holds, whether it has a value or not, once for every environment it is in.</summary>
    /// <param name="entry">The item.</param>
    public static IEnumerable<EnvReference> KeysOf(ListedEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return from tag in entry.Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).DistinctBy(tag => (tag.Project, tag.Environment)).OrderBy(tag => tag.Project, StringComparer.Ordinal)
               where tag.Project is not null && tag.Environment is not null
               from name in entry.Fields.Concat(entry.WithoutValue)
               where EnvConvention.IsVariableField(name, entry.Name.Title)
               select new EnvReference(tag.Project!, tag.Environment!, name);
    }

    private static IEnumerable<EnvReference> KeysNamed(IndexedEntry entry, string? variable) =>
        variable is null ? [] : KeysOf(entry.Listing).Where(key => string.Equals(key.Key, variable, StringComparison.Ordinal));

    private static bool IsNamed(IndexedEntry entry, string handle) => string.Equals(EntryHandle.OfItem(entry.Listing.Name), handle, StringComparison.Ordinal);

    /// <summary>The projects the items found are members of, each with the environments and the count of its members among <paramref name="entries"/>.</summary>
    /// <param name="found">The items a search returns.</param>
    /// <param name="entries">The entries searched, which the exposure has already admitted, so a project only a hidden item belongs to is never named.</param>
    /// <returns>At most <see cref="MaximumProjects"/>, the most members first, then by name ordinally.</returns>
    public static IReadOnlyList<AccessProject> Projects(IEnumerable<FoundAccess> found, IReadOnlyList<IndexedEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(entries);

        AccessProject Of(string project)
        {
            List<IndexedEntry> members = [.. entries.Where(entry => entry.Projects.Contains(project, StringComparer.Ordinal))];
            List<string> environments =
            [
                .. members
                    .SelectMany(member => member.Listing.Tags)
                    .Select(ProjectTag.Read)
                    .Where(tag => tag.Kind == ProjectTagKind.Member && tag.Project == project)
                    .Select(tag => tag.Environment!)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .Take(MaximumEnvironments),
            ];

            return new AccessProject(project, environments, members.Count);
        }

        return
        [
            .. found
                .SelectMany(item => item.Entry.Projects)
                .Distinct(StringComparer.Ordinal)
                .Select(Of)
                .OrderByDescending(project => project.Items)
                .ThenBy(project => project.Name, StringComparer.Ordinal)
                .Take(MaximumProjects),
        ];
    }

    /// <summary>The items one entry is linked to among <paramref name="entries"/>, exactly as a search that found it names them.</summary>
    /// <param name="entry">The entry, one of <paramref name="entries"/>.</param>
    /// <param name="entries">The entries searched, which the exposure has already admitted.</param>
    /// <returns>At most <see cref="MaximumLinks"/>, the most shared first.</returns>
    public static IReadOnlyList<AccessLink> LinksOf(IndexedEntry entry, IReadOnlyList<IndexedEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(entries);

        return Linked(entry, entries);
    }

    private static List<AccessLink> Linked(IndexedEntry entry, IReadOnlyList<IndexedEntry> entries) =>
        [
            .. entries
                .Select(other => Link(entry, other))
                .OfType<AccessLink>()
                .OrderByDescending(link => link.Strength)
                .ThenBy(link => link.Name.GroupPath, StringComparer.Ordinal)
                .ThenBy(link => link.Name.Title, StringComparer.Ordinal)
                .ThenBy(link => link.Name.Uuid, StringComparer.Ordinal)
                .Take(MaximumLinks),
        ];

    private static AccessLink? Link(IndexedEntry entry, IndexedEntry other)
    {
        if (ReferenceEquals(entry, other))
        {
            return null;
        }

        var site = entry.Origin?.Site is { } own && own == other.Origin?.Site ? own : null;
        IReadOnlyList<string> projects = entry.Projects.Count == 0 || other.Projects.Count == 0 ? [] : [.. entry.Projects.Intersect(other.Projects, StringComparer.Ordinal)];
        var link = new AccessLink(other.Listing.Name, site, projects)
        {
            SameAccount = entry.Username is { } username && username == other.Username,
            References = References(entry, other),
            ReferencedBy = References(other, entry),
        };

        return link.IsEmpty ? null : link;
    }

    private static bool References(IndexedEntry entry, IndexedEntry other) =>
        other.Listing.Name.Uuid is { } uuid && entry.References.Contains(uuid, StringComparer.OrdinalIgnoreCase);
}
