using Keypaste.Core.Web;

namespace Keypaste.Core;

/// <summary>Which kind of name a search matched, each ranked by <see cref="SearchMatcher"/> from the title down to a field's name.</summary>
public enum SearchField
{
    /// <summary>The item's title.</summary>
    Title,

    /// <summary>The host of its website, or the host an agent sees for it.</summary>
    Host,

    /// <summary>Its username.</summary>
    Username,

    /// <summary>The group path it is in.</summary>
    Group,

    /// <summary>One of its own tags, or a project its tags make it a member of.</summary>
    Tag,

    /// <summary>Its whole website address, path included.</summary>
    Url,

    /// <summary>The name of one of its fields, never the field's value.</summary>
    FieldName,

    /// <summary>What one of its fields says, only where the item's page shows it unmasked (<see cref="FieldTypes.ShowsValue"/>).</summary>
    FieldValue,

    /// <summary>Its own notes, only where the item's page shows them unmasked.</summary>
    Notes,

    /// <summary>The name of one of its attachments, never the content.</summary>
    Attachment,
}

/// <summary>Where one match lies in the text it was found in, in UTF-16 code units.</summary>
/// <param name="Start">The index of its first character.</param>
/// <param name="Length">How many characters it covers.</param>
public readonly record struct TextSpan(int Start, int Length);

/// <summary>One name of an item a search compares, of a kind that sets its weight.</summary>
/// <param name="Field">What kind of name it is.</param>
/// <param name="Text">The name as the vault holds it.</param>
public sealed record SearchName(SearchField Field, string Text)
{
    /// <summary>The field's own name, when <see cref="Text"/> is what a field says; null otherwise.</summary>
    public string? Label { get; init; }
}

/// <summary>A name the search found words in, and where each word's best match lies in it.</summary>
/// <param name="Name">The name.</param>
/// <param name="Spans">The matches in <see cref="SearchName.Text"/>, in order, never overlapping.</param>
public sealed record NameHit(SearchName Name, IReadOnlyList<TextSpan> Spans);

/// <summary>An item a search found: how well, and in which of its names.</summary>
/// <param name="Score">Higher ranks first; zero only for blank text, which every item meets.</param>
/// <param name="Names">Each name a word or the tag was found in, in the order they were given.</param>
public sealed record SearchHit(int Score, IReadOnlyList<NameHit> Names);

/// <summary>One word a search asks to find in one kind of name only, as <c>title:</c>, <c>user:</c> and <c>site:</c> ask.</summary>
/// <param name="Field">The kind of name; <see cref="SearchField.Url"/> takes in the website's host too.</param>
/// <param name="Text">What to find inside it, spaces and all.</param>
public sealed record FieldWord(SearchField Field, string Text);

/// <summary>What a search's text asks the matcher for once read: words, each to be found in some name, words for one kind of name, and tags to be held whole.</summary>
/// <remarks>Each further term the text may carry becomes a member here, so a front end and the matcher read one shape.</remarks>
public sealed record SearchText
{
    /// <summary>Text asking for nothing, which every item meets.</summary>
    public static SearchText Blank { get; } = new();

    /// <summary>The words, each found in some name of an item for it to match, each once in any case.</summary>
    public IReadOnlyList<string> Words { get; init; } = [];

    /// <summary>The tags the item must hold whole, each in any case.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>The words each to be found inside a name of its own kind.</summary>
    public IReadOnlyList<FieldWord> FieldWords { get; init; } = [];

    /// <summary>Whether it asks for nothing.</summary>
    public bool IsBlank => Words.Count == 0 && Tags.Count == 0 && FieldWords.Count == 0;

    /// <summary>The words of a text, split at whitespace, each once ignoring case.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Text holding only those words.</returns>
    public static SearchText OfWords(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new() { Words = [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase)] };
    }
}

/// <summary>
/// The one matcher people's search and agents' search share: every word must be found, ignoring case, in some name of the item,
/// and each word counts by the weight of the best name it is in and by where in that name it lies.
/// </summary>
/// <remarks>
/// <para>
/// A name's kind outweighs where a word lies in it, from the title down to a field's name (<see cref="SearchField"/>'s order), then a field's value, the notes and an attachment's name alike, so a
/// word inside a title still ranks above a whole host. Within one kind, a name the whole text equals ranks first, then a word at the
/// name's start, then at the start of a word inside it (after a space or punctuation, at a lower-to-upper case change, or where
/// letters meet digits), then anywhere inside a word. An item's score is the sum of its words' scores.
/// </para>
/// <para>
/// Comparison is ordinal ignoring case, so results never change with the machine's locale; accents are compared as written.
/// Only the names a caller passes are compared, so what may be matched is decided where names are read, never here.
/// </para>
/// </remarks>
public static class SearchMatcher
{
    private const int _placesPerField = 5;

    private enum Place
    {
        Inside = 1,
        WordStart = 2,
        NameStart = 3,
        Whole = 4,
    }

    /// <summary>How an item's names meet a search's text.</summary>
    /// <param name="text">What to find.</param>
    /// <param name="names">The item's names; only these are compared.</param>
    /// <returns>The item's hit, or null when a word is in none of its names or it holds no such tag.</returns>
    public static SearchHit? Match(SearchText text, IReadOnlyList<SearchName> names)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(names);

        if (text.IsBlank)
        {
            return new SearchHit(0, []);
        }

        // BestIn already recognises a single word that fills the whole name.
        var phrase = text.Words.Count > 1 ? string.Join(' ', text.Words) : null;
        int[] bestByWord = text.Words.Count == 0 ? [] : new int[text.Words.Count];
        int[] bestByFieldWord = text.FieldWords.Count == 0 ? [] : new int[text.FieldWords.Count];
        bool[] tagsHeld = text.Tags.Count == 0 ? [] : new bool[text.Tags.Count];
        List<NameHit>? hits = null;

        foreach (var name in names)
        {
            List<TextSpan>? spans = null;

            if (name.Field == SearchField.Tag)
            {
                for (var tag = 0; tag < text.Tags.Count; tag++)
                {
                    if (name.Text.Equals(text.Tags[tag], StringComparison.OrdinalIgnoreCase))
                    {
                        tagsHeld[tag] = true;
                        (spans ??= []).Add(new TextSpan(0, name.Text.Length));
                    }
                }
            }

            var whole = phrase is not null && name.Text.Equals(phrase, StringComparison.OrdinalIgnoreCase);

            for (var word = 0; word < text.Words.Count; word++)
            {
                if (BestIn(name.Text, text.Words[word]) is not var (at, place))
                {
                    continue;
                }

                (spans ??= []).Add(new TextSpan(at, text.Words[word].Length));
                bestByWord[word] = Math.Max(bestByWord[word], ScoreOf(name.Field, whole ? Place.Whole : place));
            }

            for (var word = 0; word < text.FieldWords.Count; word++)
            {
                var asked = text.FieldWords[word];

                if (!Covers(asked.Field, name.Field) || BestIn(name.Text, asked.Text) is not var (at, place))
                {
                    continue;
                }

                (spans ??= []).Add(new TextSpan(at, asked.Text.Length));
                bestByFieldWord[word] = Math.Max(bestByFieldWord[word], ScoreOf(name.Field, place));
            }

            if (spans is not null)
            {
                (hits ??= []).Add(new NameHit(name, spans.Count == 1 ? spans : Merged(spans)));
            }
        }

        return tagsHeld.All(held => held) && bestByWord.All(score => score > 0) && bestByFieldWord.All(score => score > 0)
            ? new SearchHit(bestByWord.Sum() + bestByFieldWord.Sum() + (text.Tags.Count * ScoreOf(SearchField.Tag, Place.Whole)), hits ?? [])
            : null;
    }

    /// <summary>How an item's names meet a search's text, reading what else its page shows only when its names alone don't.</summary>
    /// <param name="text">What to find.</param>
    /// <param name="names">The item's names.</param>
    /// <param name="shown">Reads what else the item's page shows unmasked; asked only for a word no name holds.</param>
    /// <returns>The item's hit, or null. An item its names alone find keeps the score and the reasons they give it.</returns>
    internal static SearchHit? Match(SearchText text, IReadOnlyList<SearchName> names, Func<IReadOnlyList<SearchName>> shown) =>
        Match(text, names) ?? (text.Words.Count == 0 ? null : Match(text, [.. names, .. shown()]));

    /// <summary>Whether a word asked of one kind of name may be found in another: a website's words in its host as well as its whole address.</summary>
    private static bool Covers(SearchField asked, SearchField name) => asked == name || (asked == SearchField.Url && name == SearchField.Host);

    /// <summary>The names people's search compares: title, group, username, the website's host and whole address, and the item's own tags.</summary>
    /// <param name="name">The item's group and title.</param>
    /// <param name="username">Its username, or empty.</param>
    /// <param name="url">Its website as written, or empty.</param>
    /// <param name="tags">Its own tags.</param>
    /// <returns>The names, the host first among the website's two when the address holds one as written.</returns>
    public static IReadOnlyList<SearchName> PeopleNames(EntryName name, string username, string url, IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(tags);

        List<SearchName> names = [new(SearchField.Title, name.Title), new(SearchField.Group, name.GroupPath), new(SearchField.Username, username)];

        if (HostIn(url) is { } host)
        {
            names.Add(new(SearchField.Host, url.Substring(host.Start, host.Length)));
        }

        names.Add(new(SearchField.Url, url));
        names.AddRange(tags.Select(tag => new SearchName(SearchField.Tag, tag)));
        return names;
    }

    /// <summary>Where a website's host lies in the address as written, or null when it gives none that reads back verbatim.</summary>
    /// <param name="url">The address as written.</param>
    /// <returns>The host's span in <paramref name="url"/>.</returns>
    public static TextSpan? HostIn(string url)
    {
        ArgumentNullException.ThrowIfNull(url);

        if (!WebOrigin.TryReadItem(url.Trim(), out var origin))
        {
            return null;
        }

        var after = url.IndexOf("://", StringComparison.Ordinal) is var scheme and >= 0 ? scheme + 3 : 0;
        var at = url.IndexOf(origin.Host, after, StringComparison.OrdinalIgnoreCase);

        return at < 0 ? null : new TextSpan(at, origin.Host.Length);
    }

    private static int ScoreOf(SearchField field, Place place) => (Weight(field) * _placesPerField) + (int)place;

    private static int Weight(SearchField field) => field switch
    {
        SearchField.Title => 7,
        SearchField.Host => 6,
        SearchField.Username => 5,
        SearchField.Group => 4,
        SearchField.Tag => 3,
        SearchField.Url => 2,
        SearchField.FieldName => 1,
        _ => 0,
    };

    /// <summary>The word's best-placed occurrence in a text, the earliest among equals, or null when it is not there.</summary>
    private static (int At, Place Place)? BestIn(string text, string word)
    {
        (int At, Place Place)? best = null;

        for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = at + 1 < text.Length ? text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase) : -1)
        {
            var place = at > 0 ? (StartsWord(text, at) ? Place.WordStart : Place.Inside)
                : word.Length == text.Length ? Place.Whole
                : Place.NameStart;

            if (best is null || place > best.Value.Place)
            {
                best = (at, place);
            }

            if (place >= Place.WordStart)
            {
                break;
            }
        }

        return best;
    }

    private static bool StartsWord(string text, int at)
    {
        char before = text[at - 1], here = text[at];

        return !char.IsLetterOrDigit(before)
            || (char.IsLower(before) && char.IsUpper(here))
            || char.IsLetter(before) != char.IsLetter(here);
    }

    /// <summary>Spans in order, those that overlap or touch joined into one.</summary>
    internal static List<TextSpan> Merged(IEnumerable<TextSpan> spans)
    {
        List<TextSpan> merged = [];

        foreach (var span in spans.OrderBy(span => span.Start))
        {
            if (merged.Count > 0 && merged[^1] is var last && span.Start <= last.Start + last.Length)
            {
                merged[^1] = last with { Length = Math.Max(last.Length, span.Start + span.Length - last.Start) };
            }
            else
            {
                merged.Add(span);
            }
        }

        return merged;
    }
}
