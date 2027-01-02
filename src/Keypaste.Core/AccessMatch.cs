namespace Keypaste.Core;

/// <summary>Why a search found an item; a greater value comes first.</summary>
public enum AccessMatchReason
{
    /// <summary>It is of the kind, or in the project, the search names, which names nothing closer.</summary>
    Listed = 0,

    /// <summary>It is linked to the item the search names.</summary>
    Related = 1,

    /// <summary>Its names together hold every word: a host, username, group, project, stage or field's name.</summary>
    Names = 2,

    /// <summary>Its website is on the same site as the host searched for.</summary>
    Site = 3,

    /// <summary>Its title holds every word.</summary>
    Title = 4,

    /// <summary>Its website's host is the one searched for.</summary>
    Host = 5,

    /// <summary>A field without a value has exactly the name searched for, in the same case.</summary>
    EmptyVariable = 6,

    /// <summary>One of its fields has exactly the name searched for, in the same case.</summary>
    Variable = 7,
}

/// <summary>How an item matched a search, which orders one match against another.</summary>
/// <param name="Reason">Why it matched.</param>
/// <param name="Site">2 when its host is the one searched for, 1 when only its site is, otherwise 0.</param>
/// <param name="Score">Its text's score by <see cref="SearchMatcher"/>.</param>
/// <param name="Variable">The field the search named exactly, or null.</param>
public sealed record AccessMatch(AccessMatchReason Reason, int Site, int Score, string? Variable)
{
    /// <summary>What orders matches, the greatest first: the reason, then the host, then the score.</summary>
    public (AccessMatchReason Reason, int Site, int Score) Rank => (Reason, Site, Score);

    /// <summary>The reason in the fixed words an agent reads, which hold nothing from the vault.</summary>
    public string Why => Reason switch
    {
        AccessMatchReason.Variable => "exact field name",
        AccessMatchReason.EmptyVariable => "exact field name, without a value",
        AccessMatchReason.Host => "exact host",
        AccessMatchReason.Title => "title",
        AccessMatchReason.Site => "same site",
        AccessMatchReason.Names => "other names",
        AccessMatchReason.Related => "linked item",
        _ => "kind or project",
    };
}

/// <summary>One search, ready to compare with items; only what an item, narrowed to its reach, shows an agent is compared.</summary>
/// <remarks>
/// Whoever holds the item can work out why it matched, so a bridge explains what its owner sent from the item itself instead of being told.
/// Vault text is only ever compared here: nothing in it decides more than whether and where its own item is listed.
/// </remarks>
public sealed class AccessMatcher
{
    private readonly AccessQuery _query;
    private readonly string? _exact;
    private readonly SearchText? _text;
    private readonly SearchText? _named;
    private readonly WebOrigin? _host;
    private readonly WebOrigin? _textHost;
    private readonly string? _project;
    private readonly bool _isImpossible;

    /// <summary>Reads a search.</summary>
    /// <param name="query">What to match; every part given must match.</param>
    /// <exception cref="ArgumentException">The query is empty.</exception>
    public AccessMatcher(AccessQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.IsEmpty)
        {
            throw new ArgumentException("a search names text, a host, a kind, a related item or a project", nameof(query));
        }

        _query = query;
        _project = string.IsNullOrWhiteSpace(query.Project) ? null : query.Project.Trim();

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            _exact = query.Text.Trim();
            _text = SearchText.OfWords(query.Text);

            // Every item has a password, so the word for one narrows nothing and beside others is passed over.
            _named = SearchText.OfWords(string.Join(' ', _text.Words.Where(word => !CredentialFields.IsRequestWord(word))));
            _textHost = _text.Words.Count == 1 && WebOrigin.TryReadItem(_exact, out var written) ? written : null;
        }

        if (!string.IsNullOrWhiteSpace(query.Host))
        {
            _isImpossible = !WebOrigin.TryReadItem(query.Host.Trim(), out _host);
        }
    }

    /// <summary>How an item matches everything the search names but the item it must be related to, which needs the other items.</summary>
    /// <param name="entry">The item, narrowed to what may be shown.</param>
    /// <returns>The match, or null when some part does not match or the host does not parse.</returns>
    public AccessMatch? Match(IndexedEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (_isImpossible
            || (_query.Kind is { } kind && entry.Kind != kind)
            || (_project is not null && !entry.Projects.Contains(_project, StringComparer.Ordinal)))
        {
            return null;
        }

        var site = _host is null ? 0 : HostRank(entry, _host);

        if (_host is not null && site == 0)
        {
            return null;
        }

        if (_text is null)
        {
            var reason = site switch
            {
                2 => AccessMatchReason.Host,
                1 => AccessMatchReason.Site,
                _ => string.IsNullOrWhiteSpace(_query.RelatedTo) ? AccessMatchReason.Listed : AccessMatchReason.Related,
            };

            return new AccessMatch(reason, site, 0, null);
        }

        var names = AgentNames(entry);

        if ((SearchMatcher.Match(_text, names) ?? (_named is { Words.Count: > 0 } named && named.Words.Count < _text.Words.Count ? SearchMatcher.Match(named, names) : null)) is not { } hit)
        {
            return null;
        }

        // The words a request uses for a standard field name no variable: every item has a password.
        bool IsExact(string field) => string.Equals(field, _exact, StringComparison.Ordinal) && !CredentialFields.IsRequestWord(field);
        var held = entry.Listing.Fields.FirstOrDefault(IsExact);
        var variable = held ?? entry.Listing.WithoutValue.FirstOrDefault(IsExact);
        var why = held is not null ? AccessMatchReason.Variable
            : variable is not null ? AccessMatchReason.EmptyVariable
            : site == 2 || (_textHost is not null && HostRank(entry, _textHost) == 2) ? AccessMatchReason.Host
            : SearchMatcher.Match(_text, [new(SearchField.Title, entry.Listing.Name.Title)]) is not null ? AccessMatchReason.Title
            : site == 1 ? AccessMatchReason.Site
            : AccessMatchReason.Names;

        return new AccessMatch(why, site, hit.Score, variable);
    }

    private static int HostRank(IndexedEntry entry, WebOrigin host) =>
        entry.Origin is not { } origin ? 0
        : origin.Host == host.Host ? 2
        : host.Site is not null && origin.Site == host.Site ? 1
        : 0;

    /// <summary>The names an agent's text is compared with: only what the entry, narrowed to its reach, shows an agent.</summary>
    /// <remarks>Its ordinary tags and its website's path are not here: neither is part of what an agent is shown (THREATS.md T-4, T-55).</remarks>
    private static List<SearchName> AgentNames(IndexedEntry entry)
    {
        var name = entry.Listing.Name;
        List<SearchName> names = [new(SearchField.Title, name.Title)];

        if (entry.Origin is { } origin)
        {
            names.Add(new(SearchField.Host, origin.Host));
        }

        if (entry.Username is { } username)
        {
            names.Add(new(SearchField.Username, username));
        }

        names.Add(new(SearchField.Group, entry.Listing.ToldGroupPath));
        names.AddRange(entry.Projects.Concat(entry.Listing.Stages).Select(projectPart => new SearchName(SearchField.Tag, projectPart)));
        names.AddRange(entry.Listing.Fields.Concat(entry.Listing.WithoutValue).Where(field => !CredentialFields.IsRequestWord(field)).Select(field => new SearchName(SearchField.FieldName, field)));
        return names;
    }
}
