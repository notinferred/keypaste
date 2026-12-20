using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The one matcher people's and agents' search share: words found separately, word starts above insides, a name's kind above both.</summary>
[Trait("Level", "Unit")]
public sealed class SearchMatcherTests
{
    [Fact]
    public void Each_distinct_tag_keeps_its_own_marks_and_missing_requirements_still_reject_the_item()
    {
        var query = new SearchText
        {
            Words = ["blue"],
            Tags = ["ops", "OPS"],
            FieldWords = [new FieldWord(SearchField.Title, "desk")],
        };
        SearchName[] names =
        [
            new(SearchField.Tag, "Ops"),
            new(SearchField.Username, "other"),
            new(SearchField.Title, "Blue Desk"),
            new(SearchField.Tag, "OPS"),
            new(SearchField.Tag, "Ops"),
        ];

        var hit = SearchMatcher.Match(query, names);
        Assert.NotNull(hit);
        var match = EntryMatch.Of(new EntryName("North", "Blue Desk"), "id", hit, "https://example.test");
        Assert.NotNull(match);
        Assert.Equal(hit.Score, match.Score);
        Assert.Equal(MatchedFields.Tag | MatchedFields.Title, match.Fields);
        Assert.Equal(["Ops", "OPS"], match.Tags);
        Assert.Equal(["Ops", null, "OPS"], match.Marks.Select(mark => mark.Tag));
        Assert.Equal([new TextSpan(0, 4), new TextSpan(5, 4)], match.Marks[1].Spans);
        Assert.All(match.Marks.Where(mark => mark.Tag is not null), mark => Assert.Equal([new TextSpan(0, 3)], mark.Spans));

        Assert.Null(SearchMatcher.Match(query with { Tags = ["ops", "other"] }, names));
        Assert.Null(SearchMatcher.Match(query with { FieldWords = [new FieldWord(SearchField.Username, "desk")] }, names));
        Assert.Null(SearchMatcher.Match(query with { Words = ["blue", "missing"] }, names));
    }

    [Theory]
    [InlineData("github prod", new[] { "github", "prod" })]
    [InlineData("  github\tprod \n", new[] { "github", "prod" })]
    [InlineData("GitHub github", new[] { "GitHub" })]
    [InlineData("", new string[0])]
    [InlineData("   ", new string[0])]
    public void Words_are_split_at_whitespace_each_once_in_any_case(string text, string[] words) =>
        Assert.Equal(words, SearchText.OfWords(text).Words);

    [Fact]
    public void A_tag_term_asks_for_the_whole_tag_and_anything_else_for_words()
    {
        Assert.Equal(("work", 1), Read(SearchQuery.Parse(" TAG:work shop ")));
        Assert.Equal(("work shop", 0), Read(SearchQuery.Parse("tag:\"work shop\"")));
        Assert.Equal((null, 2), Read(SearchQuery.Parse("work shop")));
        Assert.True(SearchQuery.Parse(" ").IsBlank);

        static (string?, int) Read(SearchText text) => (text.Tags.SingleOrDefault(), text.Words.Count);
    }

    [Fact]
    public void Every_word_must_be_in_some_name()
    {
        SearchName[] names = [new(SearchField.Title, "GitHub"), new(SearchField.Group, "Work/Prod")];

        Assert.NotNull(Match("github prod", names));
        Assert.NotNull(Match("PROD GITHUB", names));
        Assert.Null(Match("github staging", names));
    }

    [Fact]
    public void Blank_text_meets_every_item_with_no_score_and_no_names()
    {
        var hit = SearchMatcher.Match(SearchText.OfWords("  "), [new(SearchField.Title, "GitHub")]);

        Assert.Equal(new SearchHit(0, []), hit);
    }

    [Fact]
    public void A_whole_name_ranks_above_its_start_above_a_word_start_above_inside_a_word()
    {
        int Score(string title) => Match("hub", [new(SearchField.Title, title)])!.Score;

        Assert.True(Score("Hub") > Score("Hub Admin"));
        Assert.True(Score("Hub Admin") > Score("My hub"));
        Assert.True(Score("My hub") > Score("Github admin"));
    }

    [Theory]
    [InlineData("my.hub")]
    [InlineData("my-hub")]
    [InlineData("my_hub")]
    [InlineData("my/hub")]
    [InlineData("me@hub")]
    [InlineData("my:hub")]
    [InlineData("myHub")]
    [InlineData("v2hub")]
    public void A_word_starts_after_a_space_punctuation_a_case_change_or_a_digit(string title)
    {
        int Score(string text) => Match("hub", [new(SearchField.Title, text)])!.Score;

        Assert.Equal(Score("my hub"), Score(title));
        Assert.True(Score(title) > Score("myhub"));
    }

    [Fact]
    public void A_names_kind_outweighs_where_the_word_lies_in_it()
    {
        int Score(SearchField field, string text) => Match("github", [new(field, text)])!.Score;

        Assert.True(Score(SearchField.Title, "mygithub") > Score(SearchField.Host, "github"));
        Assert.True(Score(SearchField.Host, "mygithub") > Score(SearchField.Username, "github"));
        Assert.True(Score(SearchField.Username, "mygithub") > Score(SearchField.Group, "github"));
        Assert.True(Score(SearchField.Group, "mygithub") > Score(SearchField.Tag, "github"));
        Assert.True(Score(SearchField.Tag, "mygithub") > Score(SearchField.Url, "github"));
        Assert.True(Score(SearchField.Url, "mygithub") > Score(SearchField.FieldName, "github"));
    }

    [Fact]
    public void A_name_the_whole_text_equals_ranks_above_one_holding_its_words()
    {
        int Score(string title) => Match("aws console", [new(SearchField.Title, title)])!.Score;

        Assert.True(Score("AWS Console") > Score("AWS Console prod"));
    }

    [Fact]
    public void Each_word_counts_its_best_name()
    {
        var both = Match("git prod", [new(SearchField.Title, "git prod")])!.Score;
        var split = Match("git prod", [new(SearchField.Title, "git"), new(SearchField.FieldName, "prod")])!.Score;

        Assert.True(both > split);
    }

    [Fact]
    public void Each_name_hit_carries_its_words_spans_in_order_joined_where_they_overlap()
    {
        var hit = Match("prod git github", [new(SearchField.Title, "GitHub prod"), new(SearchField.Group, "Work"), new(SearchField.Username, "dev")])!;

        var title = Assert.Single(hit.Names);
        Assert.Equal(SearchField.Title, title.Name.Field);
        Assert.Equal([new TextSpan(0, 6), new TextSpan(7, 4)], title.Spans);
    }

    [Fact]
    public void A_word_is_marked_where_it_starts_a_word_rather_than_where_it_first_appears()
    {
        var hit = Match("hub", [new(SearchField.Title, "Githubs hub")])!;

        Assert.Equal([new TextSpan(8, 3)], Assert.Single(hit.Names).Spans);
    }

    [Fact]
    public void A_tag_query_needs_one_whole_tag_in_any_case()
    {
        SearchName[] names = [new(SearchField.Title, "Work laptop"), new(SearchField.Tag, "Workshop"), new(SearchField.Tag, "Work")];

        var hit = SearchMatcher.Match(new SearchText { Tags = ["work"] }, names)!;
        var tag = Assert.Single(hit.Names);
        Assert.Equal(("Work", new TextSpan(0, 4)), (tag.Name.Text, Assert.Single(tag.Spans)));
        Assert.Null(SearchMatcher.Match(new SearchText { Tags = ["work"] }, [new(SearchField.Title, "Work"), new(SearchField.Tag, "workshop")]));
        Assert.Null(SearchMatcher.Match(new SearchText { Tags = ["work", "home"] }, names));
    }

    [Fact]
    public void A_field_word_is_found_only_in_its_own_kind_of_name_and_a_website_word_in_its_host_too()
    {
        SearchName[] names = [new(SearchField.Title, "Bank"), new(SearchField.Username, "maya"), new(SearchField.Host, "github.com"), new(SearchField.Url, "https://github.com/login")];

        Assert.NotNull(SearchMatcher.Match(new SearchText { FieldWords = [new(SearchField.Title, "an")] }, names));
        Assert.Null(SearchMatcher.Match(new SearchText { FieldWords = [new(SearchField.Title, "maya")] }, names));
        Assert.NotNull(SearchMatcher.Match(new SearchText { FieldWords = [new(SearchField.Username, "AY")] }, names));

        var site = SearchMatcher.Match(new SearchText { FieldWords = [new(SearchField.Url, "hub")] }, names)!;
        Assert.Contains(site.Names, found => found.Name.Field == SearchField.Host && found.Spans is [{ Start: 3, Length: 3 }]);
        Assert.NotNull(SearchMatcher.Match(new SearchText { FieldWords = [new(SearchField.Url, "login")] }, names));
    }

    [Fact]
    public void Case_is_ignored_beyond_ascii_and_accents_are_compared_as_written()
    {
        SearchName[] names = [new(SearchField.Title, "Zürich Bank ΣΟΦΙΑ")];

        Assert.NotNull(Match("ZÜRICH σοφια", names));
        Assert.Null(Match("zurich", names));
        Assert.Equal(new TextSpan(12, 5), Assert.Single(Match("σοφια", names)!.Names).Spans[0]);
    }

    [Fact]
    public void People_compare_the_websites_host_as_written_and_its_whole_address()
    {
        var names = SearchMatcher.PeopleNames(new EntryName("Work", "Mail"), "alex", "https://Mail.Example.com/inbox", ["finance"]);

        Assert.Equal(
            [(SearchField.Title, "Mail"), (SearchField.Group, "Work"), (SearchField.Username, "alex"), (SearchField.Host, "Mail.Example.com"), (SearchField.Url, "https://Mail.Example.com/inbox"), (SearchField.Tag, "finance")],
            names.Select(name => (name.Field, name.Text)));
        Assert.Equal(new TextSpan(8, 16), SearchMatcher.HostIn("https://Mail.Example.com/inbox"));
        Assert.Null(SearchMatcher.HostIn("not a website"));
    }

    private static SearchHit? Match(string text, IReadOnlyList<SearchName> names) => SearchMatcher.Match(SearchText.OfWords(text), names);
}
