using System.Globalization;

namespace Keypaste.Core;

/// <summary>One term of a search's text, such as <c>tag:work</c>: what it narrows by and the value asked.</summary>
/// <param name="Name">One of <see cref="SearchQuery.TermNames"/>, in lower case.</param>
/// <param name="Value">The value as typed, without its quotes; never empty.</param>
public sealed record SearchTerm(string Name, string Value);

/// <summary>A search's text read into its terms and its words, each in the order typed.</summary>
/// <param name="Terms">The terms, such as <c>tag:work</c>.</param>
/// <param name="Words">Everything else: the words the matcher finds, a quoted phrase as one word.</param>
public sealed record SearchParts(IReadOnlyList<SearchTerm> Terms, IReadOnlyList<string> Words);

/// <summary>
/// How a search's text reads. <c>title:</c>, <c>user:</c> and <c>site:</c> ask for text inside the title, the username or the website;
/// <c>tag:</c> for a whole tag; <c>kind:</c> for a kind; <c>folder:</c> for a folder and the folders inside it; <c>changed:</c> and
/// <c>expires:</c> for a number of days, such as <c>7d</c>, and <c>changed:today</c> for a change since local midnight; <c>field:</c> for a field by name; <c>has:otp</c> and <c>has:attachment</c>
/// for a one-time code or an attachment. A value holding a space is quoted, such as <c>folder:"Work / AWS"</c>. Each term narrows the
/// search, and the rest is words, each found by <see cref="SearchMatcher"/> in an item's title, folder, username, website or tags and, in the app, in what else its page shows unmasked; a
/// name before a colon that is none of these, such as <c>foo:bar</c>, is a word. A hidden value is never read.
/// </summary>
public static class SearchQuery
{
    /// <summary>The term asking for text inside the title.</summary>
    public const string Title = "title";

    /// <summary>The term asking for text inside the username.</summary>
    public const string User = "user";

    /// <summary>The term asking for text inside the website.</summary>
    public const string Site = "site";

    /// <summary>The term asking for a whole tag.</summary>
    public const string Tag = "tag";

    /// <summary>The term asking for a kind, one of <see cref="SmartGroups.Kinds"/> in any case.</summary>
    public const string Kind = "kind";

    /// <summary>The term asking for a folder, as the app names it, or a folder inside it.</summary>
    public const string Folder = "folder";

    /// <summary>The term asking for a change within a number of days, or today.</summary>
    public const string Changed = "changed";

    /// <summary>The <c>changed:</c> value asking for a change since local midnight.</summary>
    public const string Today = "today";

    /// <summary>The term asking for an expiry within a number of days.</summary>
    public const string Expires = "expires";

    /// <summary>The term asking for a field by name, holding something.</summary>
    public const string Field = "field";

    /// <summary>The term asking for a one-time code (<see cref="OneTimeCode"/>) or an attachment (<see cref="Attachment"/>).</summary>
    public const string Has = "has";

    /// <summary><c>has:</c>'s value for an item with a one-time code.</summary>
    public const string OneTimeCode = "otp";

    /// <summary><c>has:</c>'s value for an item with an attachment.</summary>
    public const string Attachment = "attachment";

    /// <summary>What starts a term asking for one whole tag.</summary>
    public const string TagPrefix = Tag + ":";

    /// <summary>Every term's name, in the order the filter form writes them.</summary>
    public static IReadOnlyList<string> TermNames { get; } = [Title, User, Site, Tag, Kind, Folder, Changed, Has, Field, Expires];

    /// <summary>A search's text read into its terms and words.</summary>
    /// <param name="query">The text as typed.</param>
    /// <returns>Its terms and words; a term with nothing after its colon asks nothing and is left out.</returns>
    public static SearchParts Read(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        List<SearchTerm> terms = [];
        List<string> words = [];
        var at = 0;

        while (true)
        {
            while (at < query.Length && char.IsWhiteSpace(query[at]))
            {
                at++;
            }

            if (at == query.Length)
            {
                return new SearchParts(terms, words);
            }

            if (NameAt(query, at) is { } name)
            {
                var start = at;
                at += name.Length + 1;
                var value = ValueAt(query, ref at);

                if (value.Length == 0)
                {
                    continue;
                }

                if (name == Has && !IsHasValue(value))
                {
                    words.Add(query[start..at]);
                    continue;
                }

                terms.Add(new SearchTerm(name, value));
            }
            else if (ValueAt(query, ref at) is { Length: > 0 } word)
            {
                words.Add(word);
            }
        }
    }

    /// <summary>Terms and words written as a search's text, each value holding a space quoted.</summary>
    /// <param name="terms">The terms, in order.</param>
    /// <param name="words">The words, in order.</param>
    /// <returns>The text, terms first, one space apart.</returns>
    public static string Write(IEnumerable<SearchTerm> terms, IEnumerable<string> words)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(words);

        return string.Join(' ', terms.Where(term => term.Value.Trim().Length > 0).Select(Written).Concat(words.Where(word => word.Trim().Length > 0).Select(Quoted)));
    }

    /// <summary>One term as the bar writes it, such as <c>folder:"Work / AWS"</c>.</summary>
    /// <param name="term">The term.</param>
    /// <returns>Its text.</returns>
    public static string Written(SearchTerm term)
    {
        ArgumentNullException.ThrowIfNull(term);

        return term.Name + ":" + Quoted(term.Value.Trim());
    }

    /// <summary>The term a folder writes, named as the app names it.</summary>
    /// <param name="groupPath">The folder's group path, such as <c>Work/AWS</c>.</param>
    /// <returns>The term, such as <c>folder:"Work / AWS"</c> once written.</returns>
    public static SearchTerm FolderTerm(string groupPath)
    {
        ArgumentNullException.ThrowIfNull(groupPath);

        return new SearchTerm(Folder, string.Join(VaultFolders.Separator, groupPath.Split('/')));
    }

    /// <summary>A folder term's value as a group path: its names split at <c>/</c> and trimmed, so <c>Work / AWS</c> is <c>Work/AWS</c>.</summary>
    /// <param name="value">The value as typed.</param>
    /// <returns>The group path.</returns>
    public static string GroupPathOf(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return string.Join('/', value.Split('/').Select(part => part.Trim()));
    }

    /// <summary>A number of days as <c>changed:</c> and <c>expires:</c> write it, such as <c>7d</c>.</summary>
    /// <param name="days">The days.</param>
    /// <returns>The value.</returns>
    public static string DaysValue(int days) => days.ToString(CultureInfo.InvariantCulture) + "d";

    /// <summary>The days a <c>changed:</c> or <c>expires:</c> value names, <c>7d</c> or <c>7</c>, or null for another value.</summary>
    /// <param name="value">The value as typed.</param>
    /// <returns>The days, at most <see cref="SmartGroups.MaximumDays"/>.</returns>
    public static int? DaysOf(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var trimmed = value.Trim();
        var number = trimmed.EndsWith('d', StringComparison.Ordinal) || trimmed.EndsWith('D', StringComparison.Ordinal) ? trimmed[..^1] : trimmed;

        return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days <= SmartGroups.MaximumDays ? days : null;
    }

    /// <summary>The word being typed at the text's end, and the term it is the value of, if any; none once a space follows it.</summary>
    /// <param name="query">The text as typed.</param>
    /// <returns>Where the word starts, the term's name or null, and the word typed so far, without a term's name or an opening quote.</returns>
    public static (int Start, string? Term, string Word) Typing(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var start = 0;
        var quoted = false;

        for (var at = 0; at < query.Length; at++)
        {
            if (query[at] == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && char.IsWhiteSpace(query[at]))
            {
                start = at + 1;
            }
        }

        var word = query[start..];
        var name = NameAt(query, start);
        var value = name is null ? word : word[(name.Length + 1)..];

        return (start, name, value.TrimStart('"').TrimEnd('"'));
    }

    /// <summary>What a query asks the matcher for: its words, its tags, and its title, username and website terms.</summary>
    /// <param name="query">The query as typed.</param>
    /// <returns>The query read; <see cref="SearchText.IsBlank"/> when it asks the matcher nothing.</returns>
    public static SearchText Parse(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var parts = Read(query);

        return new SearchText
        {
            Words = [.. parts.Words.Distinct(StringComparer.OrdinalIgnoreCase)],
            Tags = [.. parts.Terms.Where(term => term.Name == Tag).Select(term => term.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)],
            FieldWords =
            [
                .. parts.Terms.Select(term => FieldOf(term.Name) is { } field ? new FieldWord(field, term.Value.Trim()) : null).OfType<FieldWord>(),
            ],
        };
    }

    /// <summary>The terms of a query the matcher does not read, as smart group conditions: kind, folder, changed, expires, field and has.</summary>
    /// <param name="query">The query as typed.</param>
    /// <returns>The conditions, in order; none when it holds no such term.</returns>
    public static IReadOnlyList<SmartCondition> Filters(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        return [.. Read(query).Terms.Where(term => FieldOf(term.Name) is null && term.Name != Tag).Select(ConditionOf)];
    }

    /// <summary>A whole query as a smart group's conditions: each term its own, and the words one saved search.</summary>
    /// <param name="query">The query as typed.</param>
    /// <returns>The conditions; none for a blank query.</returns>
    public static IReadOnlyList<SmartCondition> Conditions(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var parts = Read(query);
        List<SmartCondition> conditions = [.. parts.Terms.Select(ConditionOf)];

        if (parts.Words.Count > 0)
        {
            conditions.Add(new SmartCondition(SmartRule.SearchFinds, Write([], parts.Words)));
        }

        return conditions;
    }

    /// <summary>The smart group condition a term asks for.</summary>
    /// <param name="term">The term.</param>
    /// <returns>The condition; a kind in the case <see cref="SmartGroups.Kinds"/> spells it, a folder as its group path, days as a number, today as 0 days.</returns>
    public static SmartCondition ConditionOf(SearchTerm term)
    {
        ArgumentNullException.ThrowIfNull(term);

        var value = term.Value.Trim();

        return term.Name switch
        {
            Title => new(SmartRule.TitleContains, value),
            User => new(SmartRule.UsernameContains, value),
            Site => new(SmartRule.WebsiteContains, value),
            Tag => new(SmartRule.TagIs, value),
            Kind => new(SmartRule.KindIs, SmartGroups.Kinds.FirstOrDefault(kind => kind.Equals(value, StringComparison.OrdinalIgnoreCase)) ?? value),
            Folder => new(SmartRule.FolderIs, GroupPathOf(value)),
            Changed when value.Equals(Today, StringComparison.OrdinalIgnoreCase) => new(SmartRule.ChangedWithin, "0"),
            Changed => new(SmartRule.ChangedWithin, DaysOf(value)?.ToString(CultureInfo.InvariantCulture) ?? value),
            Expires => new(SmartRule.ExpiresWithin, DaysOf(value)?.ToString(CultureInfo.InvariantCulture) ?? value),
            Field => new(SmartRule.HasField, value),
            Has when value.Equals(Attachment, StringComparison.OrdinalIgnoreCase) => new(SmartRule.HasAttachment, string.Empty),
            Has => new(SmartRule.HasOneTimeCode, string.Empty),
            _ => throw new ArgumentOutOfRangeException(nameof(term), term.Name, "not a search term"),
        };
    }

    /// <summary>Whether a query finds an item, as <see cref="Vault.SearchShown"/> finds it: the matcher by its names, and its other terms by the item's smart group conditions.</summary>
    /// <param name="query">The query as typed.</param>
    /// <param name="item">The item, as a smart group's conditions read it.</param>
    /// <param name="now">The time <c>changed:</c> and <c>expires:</c> count from.</param>
    /// <param name="zone">The person's time zone, whose midnight <c>changed:today</c> counts from.</param>
    /// <returns><see langword="true"/> when the query asks something and the item meets all of it.</returns>
    public static bool Finds(string query, SmartItem item, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(item);

        var text = Parse(query);
        var filters = Filters(query);

        return (!text.IsBlank || filters.Count > 0)
            && SearchMatcher.Match(text, SearchMatcher.PeopleNames(item.Name, item.Username, item.Url, item.Tags), () => item.Shown) is not null
            && filters.All(condition => SmartGroups.Meets(condition, item, now, zone));
    }

    private static SearchField? FieldOf(string name) => name switch
    {
        Title => SearchField.Title,
        User => SearchField.Username,
        Site => SearchField.Url,
        _ => null,
    };

    private static bool IsHasValue(string value) =>
        value.Equals(OneTimeCode, StringComparison.OrdinalIgnoreCase) || value.Equals(Attachment, StringComparison.OrdinalIgnoreCase);

    /// <summary>The term's name, in lower case, when the text at a place starts with one and its colon, or null.</summary>
    private static string? NameAt(string query, int at)
    {
        var colon = query.IndexOf(':', at, StringComparison.Ordinal);

        return colon <= at || query.AsSpan(at, colon - at).ContainsAny(" \t\r\n\"")
            ? null
            : TermNames.FirstOrDefault(name => query.AsSpan(at, colon - at).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The value at a place, quoted to its closing quote or the text's end, or bare to the next whitespace, moving past it.</summary>
    private static string ValueAt(string query, ref int at)
    {
        if (at < query.Length && query[at] == '"')
        {
            var close = query.IndexOf('"', at + 1, StringComparison.Ordinal);
            var end = close < 0 ? query.Length : close;
            var quoted = query[(at + 1)..end];
            at = close < 0 ? query.Length : close + 1;
            return quoted.Trim();
        }

        var start = at;

        while (at < query.Length && !char.IsWhiteSpace(query[at]))
        {
            at++;
        }

        return query[start..at];
    }

    private static string Quoted(string value)
    {
        if (value.Length > 0 && !value.Any(char.IsWhiteSpace) && !value.Contains('"', StringComparison.Ordinal))
        {
            return value;
        }

        // A quote inside a value cannot be written in one; it is dropped rather than end the value early.
        return "\"" + value.Replace("\"", string.Empty, StringComparison.Ordinal) + "\"";
    }
}
