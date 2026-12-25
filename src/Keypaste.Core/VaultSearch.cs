namespace Keypaste.Core;

/// <summary>
/// Which of an entry's addressable fields a query matched.
/// </summary>
/// <remarks>
/// <para>
/// <b>A field name, never a value.</b> This is the whole of what a search tells a caller about the
/// inside of an entry, and it is a fixed vocabulary: nothing that came out of the vault can
/// travel in it. A front end can say why a row is in a result without becoming a surface that
/// displays a username, which is the line <see cref="VaultEntry"/> draws for a listing and
/// <c>keypaste ls</c> draws for a terminal. A tag is a label rather than a value, so
/// <see cref="EntryMatch.Tags"/> names the tags a query was in.
/// </para>
/// <para>
/// <b>There is no member for a hidden value, and that is not an omission.</b> No search reads a password or a field that starts
/// hidden: a match on one is not suppressed on the way out, it never happens. <see cref="FieldName"/> and those after it come only from
/// <see cref="Vault.SearchShown"/>, the app's own search; <see cref="Vault.Search"/>, which the terminal uses, never reports them.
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

    /// <summary>The name of one of the entry's fields.</summary>
    FieldName = 32,

    /// <summary>What a field says that the item's page shows unmasked; <see cref="MatchMarks.Label"/> names the field, and nothing says what it holds.</summary>
    FieldValue = 64,

    /// <summary>The entry's own notes, where its page shows them unmasked.</summary>
    Notes = 128,

    /// <summary>The name of one of the entry's attachments.</summary>
    Attachment = 256,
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
        Dictionary<(MatchedFields Field, string? Label), int>? positions = hit.Names.Count > 1 ? new(hit.Names.Count) : null;
        var fields = MatchedFields.None;
        List<string>? tags = null;

        foreach (var found in hit.Names)
        {
            var field = FieldOf(found.Name.Field);
            var tag = field == MatchedFields.Tag ? found.Name.Text : null;
            var label = field is MatchedFields.FieldName or MatchedFields.Attachment ? found.Name.Text : found.Name.Label;

            // Where a word lies in a value or a note is not told, so a caller learns only which field it was in.
            IEnumerable<TextSpan> spans = field is MatchedFields.FieldValue or MatchedFields.Notes ? [] : found.Spans;
            if (found.Name.Field == SearchField.Host)
            {
                var host = SearchMatcher.HostIn(url)?.Start ?? 0;
                spans = found.Spans.Select(span => span with { Start = span.Start + host });
            }

            if (positions is not null && positions.TryGetValue((field, tag ?? label), out var at))
            {
                marks[at] = marks[at] with { Spans = SearchMatcher.Merged(marks[at].Spans.Concat(spans)) };
            }
            else
            {
                positions?.Add((field, tag ?? label), marks.Count);
                marks.Add(new MatchMarks(field, [.. spans]) { Tag = tag, Label = label });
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
        SearchField.FieldName => MatchedFields.FieldName,
        SearchField.FieldValue => MatchedFields.FieldValue,
        SearchField.Notes => MatchedFields.Notes,
        SearchField.Attachment => MatchedFields.Attachment,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "not a kind of name search compares"),
    };
}

/// <summary>Where a query's words lie in one field of an entry it found.</summary>
/// <param name="Field">What the words were found in.</param>
/// <param name="Spans">The positions in it as the vault holds it, in order; for the website, in the whole address; none for a field's value or the notes.</param>
public sealed record MatchMarks(MatchedFields Field, IReadOnlyList<TextSpan> Spans)
{
    /// <summary>The tag, when <see cref="Field"/> is <see cref="MatchedFields.Tag"/>: a label, never a value.</summary>
    public string? Tag { get; init; }

    /// <summary>The name of the field or attachment found, or of the field whose value was; null for the rest.</summary>
    public string? Label { get; init; }
}
