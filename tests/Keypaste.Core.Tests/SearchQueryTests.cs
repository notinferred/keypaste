using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>How a search's text reads: its terms, quoted values, unknown names as words, and the text written back.</summary>
[Trait("Level", "Unit")]
public sealed class SearchQueryTests
{
    [Fact]
    public void Terms_and_words_are_read_in_order_a_quoted_value_whole()
    {
        var parts = SearchQuery.Read("tag:work  folder:\"Work / AWS\" git TITLE:Prod \"my bank\"");

        Assert.Equal(
            [new SearchTerm("tag", "work"), new SearchTerm("folder", "Work / AWS"), new SearchTerm("title", "Prod")],
            parts.Terms);
        Assert.Equal(["git", "my bank"], parts.Words);
    }

    [Theory]
    [InlineData("foo:bar", "foo:bar")]
    [InlineData("has:wings", "has:wings")]
    [InlineData("http://example.com", "http://example.com")]
    public void A_name_that_is_no_term_is_a_word(string query, string word)
    {
        var parts = SearchQuery.Read(query);

        Assert.Empty(parts.Terms);
        Assert.Equal([word], parts.Words);
    }

    [Fact]
    public void A_term_with_nothing_after_its_colon_asks_nothing()
    {
        Assert.Equal(new SearchParts([], ["work"]), SearchQuery.Read("tag: work"), new PartsComparer());
        Assert.True(SearchQuery.Parse("tag:").IsBlank);
        Assert.Empty(SearchQuery.Filters("kind:\"\""));
    }

    [Fact]
    public void An_unclosed_quote_runs_to_the_end()
    {
        Assert.Equal([new SearchTerm("folder", "Work / AW")], SearchQuery.Read("folder:\"Work / AW").Terms);
    }

    [Fact]
    public void Written_text_reads_back_as_it_was()
    {
        SearchTerm[] terms = [new("title", "git"), new("folder", "Work / AWS"), new("has", "otp")];
        var text = SearchQuery.Write(terms, ["deploy", "two words"]);

        Assert.Equal("title:git folder:\"Work / AWS\" has:otp deploy \"two words\"", text);
        Assert.Equal(new SearchParts(terms, ["deploy", "two words"]), SearchQuery.Read(text), new PartsComparer());
    }

    [Fact]
    public void Terms_reach_the_matcher_or_the_conditions_by_what_they_read()
    {
        var text = SearchQuery.Parse("title:git user:maya site:github tag:work tag:Work deploy");

        Assert.Equal(["deploy"], text.Words);
        Assert.Equal(["work"], text.Tags);
        Assert.Equal([new FieldWord(SearchField.Title, "git"), new FieldWord(SearchField.Username, "maya"), new FieldWord(SearchField.Url, "github")], text.FieldWords);
        Assert.Equal(
            [
                new SmartCondition(SmartRule.KindIs, "ApiKey"),
                new SmartCondition(SmartRule.FolderIs, "Work/AWS"),
                new SmartCondition(SmartRule.ChangedWithin, "7"),
                new SmartCondition(SmartRule.HasOneTimeCode, string.Empty),
                new SmartCondition(SmartRule.HasAttachment, string.Empty),
                new SmartCondition(SmartRule.HasField, "Recovery codes"),
                new SmartCondition(SmartRule.ExpiresWithin, "30"),
            ],
            SearchQuery.Filters("kind:APIKEY folder:\"Work / AWS\" changed:7d has:otp has:attachment field:\"Recovery codes\" expires:30 git"));
    }

    [Fact]
    public void A_whole_search_saves_as_a_condition_for_each_term_and_one_for_its_words()
    {
        Assert.Equal(
            [
                new SmartCondition(SmartRule.TagIs, "work"),
                new SmartCondition(SmartRule.TitleContains, "git"),
                new SmartCondition(SmartRule.UsernameContains, "maya"),
                new SmartCondition(SmartRule.WebsiteContains, "github"),
                new SmartCondition(SmartRule.SearchFinds, "deploy \"two words\""),
            ],
            SearchQuery.Conditions("tag:work title:git user:maya site:github deploy \"two words\""));
        Assert.Empty(SearchQuery.Conditions("  "));
    }

    [Theory]
    [InlineData("gi", 0, null, "gi")]
    [InlineData("tag:work wo", 9, null, "wo")]
    [InlineData("tag:wo", 0, "tag", "wo")]
    [InlineData("git folder:\"Work / A", 4, "folder", "Work / A")]
    [InlineData("git ", 4, null, "")]
    public void The_word_being_typed_is_the_last_one_and_the_term_it_belongs_to(string query, int start, string? term, string word) =>
        Assert.Equal((start, term, word), SearchQuery.Typing(query));

    [Theory]
    [InlineData("7d", 7)]
    [InlineData("30", 30)]
    [InlineData("3651d", null)]
    [InlineData("week", null)]
    public void Days_are_a_number_with_or_without_d(string value, int? days) => Assert.Equal(days, SearchQuery.DaysOf(value));

    [Fact]
    public void A_saved_search_with_terms_finds_by_the_item_s_conditions()
    {
        var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        var item = new SmartItem(new EntryName("Work/AWS", "AWS root"), "Login", ["work"], "https://console.aws.amazon.com", ["totp"], null)
        {
            Username = "maya",
            Modified = now.AddDays(-2),
        };

        Assert.True(SearchQuery.Finds("folder:Work has:otp changed:7d aws", item, now, TimeZoneInfo.Utc));
        Assert.True(SearchQuery.Finds("kind:login", item, now, TimeZoneInfo.Utc));
        Assert.False(SearchQuery.Finds("changed:1d", item, now, TimeZoneInfo.Utc));
        Assert.False(SearchQuery.Finds("has:attachment", item, now, TimeZoneInfo.Utc));
        Assert.False(SearchQuery.Finds("tag:", item, now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Changed_today_finds_a_change_since_local_midnight_and_none_before_it()
    {
        // 01:30 in New York is still yesterday in UTC, so a UTC midnight would take in the evening before.
        var newYork = TimeZoneInfo.CreateCustomTimeZone("Test/New_York", TimeSpan.FromHours(-5), "New York", "New York");
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 5, 6, 30, 0, TimeSpan.Zero)) { Zone = newYork };
        var now = clock.GetLocalNow();
        var localMidnight = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.FromHours(-5));
        SmartItem Changed(DateTimeOffset at) => new(new EntryName("Work", "AWS root"), "Login", [], string.Empty, [], null) { Modified = at };

        Assert.Equal(new SmartCondition(SmartRule.ChangedWithin, "0"), SearchQuery.ConditionOf(new SearchTerm(SearchQuery.Changed, "today")));
        Assert.True(SearchQuery.Finds("changed:today", Changed(localMidnight.AddMinutes(1)), now, newYork), "a change at 00:01 local is not today");
        Assert.False(SearchQuery.Finds("changed:today", Changed(localMidnight.AddMinutes(-1)), now, newYork), "a change at 23:59 local the day before is today");
        Assert.True(SearchQuery.Finds("changed:7d", Changed(localMidnight.AddDays(-6)), now, newYork), "changed:7d stopped counting seven days back");
    }

    [Theory]
    [InlineData(3, 8)]
    [InlineData(11, 1)]
    public void Changed_today_counts_from_local_midnight_on_a_daylight_saving_change_day(int month, int day)
    {
        // Midnight's offset differs from midday's on these days, so midnight at midday's offset is an hour off.
        var newYork = TimeZoneInfo.CreateCustomTimeZone(
            "Test/New_York_DST",
            TimeSpan.FromHours(-5),
            "New York",
            "Eastern Standard Time",
            "Eastern Daylight Time",
            [
                TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                    DateTime.MinValue.Date,
                    DateTime.MaxValue.Date,
                    TimeSpan.FromHours(1),
                    TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday),
                    TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday)),
            ]);
        var localMidnight = new DateTimeOffset(2026, month, day, 0, 0, 0, newYork.GetUtcOffset(new DateTime(2026, month, day)));
        var now = TimeZoneInfo.ConvertTime(localMidnight.AddHours(12), newYork);
        SmartItem Changed(DateTimeOffset at) => new(new EntryName("Work", "AWS root"), "Login", [], string.Empty, [], null) { Modified = at };

        Assert.NotEqual(localMidnight.Offset, now.Offset);
        Assert.True(SearchQuery.Finds("changed:today", Changed(localMidnight.AddMinutes(30)), now, newYork), "a change at 00:30 local is not today");
        Assert.False(SearchQuery.Finds("changed:today", Changed(localMidnight.AddMinutes(-30)), now, newYork), "a change at 23:30 local the day before is today");
    }

    private sealed class PartsComparer : IEqualityComparer<SearchParts>
    {
        public bool Equals(SearchParts? x, SearchParts? y) => x!.Terms.SequenceEqual(y!.Terms) && x.Words.SequenceEqual(y.Words);

        public int GetHashCode(SearchParts obj) => 0;
    }
}
