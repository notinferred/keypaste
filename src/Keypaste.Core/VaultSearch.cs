namespace Keypaste.Core;

/// <summary>
/// Which of an entry's addressable fields a query matched.
/// </summary>
/// <remarks>
/// <para>
/// <b>A field name, never a value.</b> This is the whole of what a search tells a caller about the
/// inside of an entry, and it is a fixed vocabulary of five: nothing that came out of the vault can
/// travel in it. A front end can say why a row is in a result without becoming a surface that
/// displays a username, which is the line <see cref="VaultEntry"/> draws for a listing and
/// <c>keypaste ls</c> draws for a terminal. A tag is a label rather than a value, so
/// <see cref="EntryMatch.Tags"/> names the tags a query was in.
/// </para>
/// <para>
/// <b>There is no member for a password or a note, and that is not an omission.</b>
/// <see cref="Vault.Search"/> does not read those fields at all — a match on them is not suppressed
/// on the way out, it never happens. Secret values are never indexed or matched, and a flag
/// for one would be the first step to indexing it.
/// </para>
/// </remarks>
[Flags]
public enum MatchedFields
{
    /// <summary>Nothing was compared. What an empty query reports for every entry.</summary>
    None = 0,

    /// <summary>The entry's title.</summary>
    Title = 1,

    /// <summary>The group path the entry was found at, joined as a listing joins it.</summary>
    GroupPath = 2,

    /// <summary>The entry's username.</summary>
    Username = 4,

    /// <summary>The entry's URL.</summary>
    Url = 8,

    /// <summary>One of the entry's own tags, never its group's; <see cref="EntryMatch.Tags"/> names which.</summary>
    Tag = 16,
}

/// <summary>One entry a query found, which of its fields the query was in, and how well it matched.</summary>
/// <param name="Name">What addresses the entry: its group and its title.</param>
/// <param name="Fields">Every field that matched, or <see cref="MatchedFields.None"/>.</param>
/// <remarks>
/// The identity rather than the joined path, for the reason <see cref="EntryName"/> gives: joining
/// is lossy, and a caller that looked a result up by its path could reach a different entry than the
/// one that matched.
/// </remarks>
public sealed record EntryMatch(EntryName Name, MatchedFields Fields)
{
    /// <summary>The KDBX UUID as hex, which tells apart two matches of one name.</summary>
    public required string Uuid { get; init; }

    /// <summary>The entry's own tags the query was in, in the entry's order; empty unless <see cref="Fields"/> holds <see cref="MatchedFields.Tag"/>.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>How well it matched, as <see cref="SearchMatcher"/> scores it: higher ranks first; zero for a blank query.</summary>
    public int Score { get; init; }

    /// <summary>Where the query's words lie in each field that matched, so a front end can mark them; positions only, never the text.</summary>
    public IReadOnlyList<MatchMarks> Marks { get; init; } = [];

    /// <summary>The match a search hit makes, or null for no hit.</summary>
    /// <param name="name">The entry's group and title, without its UUID.</param>
    /// <param name="uuid">Its UUID as hex.</param>
    /// <param name="hit">How its names met the query, from <see cref="SearchMatcher.PeopleNames"/>.</param>
    /// <param name="url">Its website as written, which a host's marks are moved into.</param>
    internal static EntryMatch? Of(EntryName name, string uuid, SearchHit? hit, string url)
    {
        if (hit is null)
        {
            return null;
        }

        var marks = new List<MatchMarks>(hit.Names.Count);
        Dictionary<(MatchedFields Field, string? Tag), int>? positions = hit.Names.Count > 1 ? new(hit.Names.Count) : null;
        var fields = MatchedFields.None;
        List<string>? tags = null;

        foreach (var found in hit.Names)
        {
            var field = FieldOf(found.Name.Field);
            var tag = field == MatchedFields.Tag ? found.Name.Text : null;
            IEnumerable<TextSpan> spans = found.Spans;
            if (found.Name.Field == SearchField.Host)
            {
                var host = SearchMatcher.HostIn(url)?.Start ?? 0;
                spans = found.Spans.Select(span => span with { Start = span.Start + host });
            }

            if (positions is not null && positions.TryGetValue((field, tag), out var at))
            {
                marks[at] = marks[at] with { Spans = SearchMatcher.Merged(marks[at].Spans.Concat(spans)) };
            }
            else
            {
                positions?.Add((field, tag), marks.Count);
                marks.Add(new MatchMarks(field, [.. spans]) { Tag = tag });
                fields |= field;
                if (tag is not null)
                {
                    (tags ??= []).Add(tag);
                }
            }
        }

        return new EntryMatch(name, fields)
        {
            Uuid = uuid,
            Tags = tags is null ? [] : [.. tags],
            Score = hit.Score,
            Marks = marks,
        };
    }

    private static MatchedFields FieldOf(SearchField field) => field switch
    {
        SearchField.Title => MatchedFields.Title,
        SearchField.Group => MatchedFields.GroupPath,
        SearchField.Username => MatchedFields.Username,
        SearchField.Host or SearchField.Url => MatchedFields.Url,
        SearchField.Tag => MatchedFields.Tag,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "people's search compares no field name"),
    };
}

/// <summary>Where a query's words lie in one field of an entry it found.</summary>
/// <param name="Field">The field: its title, group path, username, website address or one of its tags.</param>
/// <param name="Spans">The positions in the field as the vault holds it, in order; for the website, in the whole address.</param>
public sealed record MatchMarks(MatchedFields Field, IReadOnlyList<TextSpan> Spans)
{
    /// <summary>The tag, when <see cref="Field"/> is <see cref="MatchedFields.Tag"/>: a label, never a value.</summary>
    public string? Tag { get; init; }
}
