using System.Text;
using Keypaste.Core.Browser;
using Xunit;

namespace Keypaste.Core.Tests.Browser;

/// <summary>
/// The sites where the extension never offers to save: kept by site and day in keypaste's home, joined from every browser with the
/// earlier day kept, bounded so the list fits one frame, and never written over when the file can't be read.
/// </summary>
[Trait("Level", "Integration")]
public sealed class NeverSaveSitesTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 12, 25, 9, 30, 15, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-never-save-").FullName;
    private readonly NeverSaveSites _sites;

    public NeverSaveSitesTests() => _sites = NeverSaveSites.In(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void With_no_file_the_list_is_empty_and_reading_makes_none()
    {
        Assert.Empty(Listed().Sites);
        Assert.False(File.Exists(_sites.Path));
    }

    [Fact]
    public void A_site_is_kept_with_its_day_and_read_back_by_another_keypaste_the_last_added_first()
    {
        Add("https://app.netlify.com", _now.AddDays(-20));
        Add("http://news.ycombinator.com", _now.AddDays(-2));

        Assert.Equal(
            [new NeverSaveSite("ycombinator.com", _now.AddDays(-2)), new NeverSaveSite("netlify.com", _now.AddDays(-20))],
            NeverSaveSites.In(_directory).Read()!.Sites);
    }

    [Theory]
    [InlineData("https://login.example.co.uk", "example.co.uk")]
    [InlineData("https://alice.fly.dev", "alice.fly.dev")]
    [InlineData("https://fly.dev", "fly.dev")]
    [InlineData("https://xn--bcher-kva.example", "xn--bcher-kva.example")]
    [InlineData("http://192.168.1.10", "192.168.1.10")]
    [InlineData("http://[::1]", "[::1]")]
    [InlineData("http://localhost", "localhost")]
    [InlineData("http://nas", "nas")]
    public void A_choice_is_kept_for_the_site_of_the_page_it_was_made_on(string address, string site)
    {
        Add(address, _now);

        Assert.Equal(site, Assert.Single(Listed().Sites).Site);
    }

    [Theory]
    [InlineData("")]
    [InlineData("example.com")]
    [InlineData("https://")]
    [InlineData("https://example.com/")]
    [InlineData("https://example.com/account?token=1")]
    [InlineData("https://example.com#top")]
    [InlineData("https://example.com:8443")]
    [InlineData("https://ana@example.com")]
    [InlineData("https://EXAMPLE.com")]
    [InlineData("https://example.com ")]
    [InlineData("https://example..com")]
    [InlineData("https://bücher.example")]
    [InlineData("file://example.com")]
    [InlineData("javascript://example.com")]
    public void Anything_but_a_web_page_s_scheme_and_host_is_refused_without_naming_it(string address)
    {
        Assert.False(_sites.TryAdd(address, _now, _now, out var problem));
        Assert.Equal("the address is not a web page's scheme and host alone", problem);
        Assert.False(File.Exists(_sites.Path));
    }

    [Theory]
    [InlineData(-5, -9, -9)]
    [InlineData(-9, -5, -9)]
    [InlineData(-5, 3, -5)]
    public void Two_browsers_choices_of_one_site_are_one_row_with_the_earlier_day(int first, int second, int kept)
    {
        Add("https://example.com", _now.AddDays(first));
        Add("https://www.example.com", _now.AddDays(second));

        Assert.Equal([new NeverSaveSite("example.com", _now.AddDays(kept))], Listed().Sites);
    }

    [Fact]
    public void A_day_still_to_come_counts_as_today()
    {
        Add("https://example.com", _now.AddYears(5));

        Assert.Equal(_now, Assert.Single(Listed().Sites).Added);
    }

    [Fact]
    public void A_site_already_listed_is_not_written_again()
    {
        Add("https://example.com", _now);
        var written = File.GetLastWriteTimeUtc(_sites.Path).AddHours(-1);
        File.SetLastWriteTimeUtc(_sites.Path, written);

        Add("https://example.com", _now);

        Assert.Equal(written, File.GetLastWriteTimeUtc(_sites.Path));
    }

    [Fact]
    public void Removing_takes_one_site_and_removing_one_not_listed_changes_nothing()
    {
        Add("https://example.com", _now);
        Add("https://example.org", _now);

        Assert.True(_sites.TryRemove("example.com", out _));
        Assert.True(_sites.TryRemove("example.net", out _));

        Assert.Equal("example.org", Assert.Single(Listed().Sites).Site);
    }

    [Fact]
    public void The_fingerprint_changes_with_the_sites_and_not_with_their_days_or_order()
    {
        var empty = Listed().Fingerprint;
        Add("https://example.com", _now);
        var one = Listed().Fingerprint;
        Add("https://example.org", _now.AddDays(-1));
        var two = Listed().Fingerprint;
        Add("https://example.com", _now.AddDays(-9));

        Assert.Equal(3, new HashSet<string>([empty, one, two], StringComparer.Ordinal).Count);
        Assert.Equal(two, Listed().Fingerprint);
        Assert.Matches("^[0-9a-f]{16}$", two);

        Assert.True(_sites.TryRemove("example.org", out _));
        Assert.Equal(one, Listed().Fingerprint);
    }

    [Theory]
    [InlineData("example.com", true)]
    [InlineData("deep.login.example.com", true)]
    [InlineData("notexample.com", false)]
    [InlineData("example.com.evil.net", false)]
    [InlineData("alice.fly.dev", true)]
    [InlineData("localhost", true)]
    [InlineData("app.localhost", false)]
    public void A_listed_site_covers_itself_and_the_names_under_it(string host, bool covered)
    {
        Add("https://example.com", _now);
        Add("https://fly.dev", _now);
        Add("http://localhost", _now);

        Assert.Equal(covered, Listed().Covers(host));
    }

    [Fact]
    public void A_full_list_refuses_another_site_and_keeps_what_it_has()
    {
        Write(Enumerable.Range(0, NeverSaveSites.MaximumCount).Select(n => $"site{n}.com"));

        Assert.False(_sites.TryAdd("https://one-more.com", _now, _now, out var problem));
        Assert.Equal("the list is full", problem);
        Assert.Equal(NeverSaveSites.MaximumCount, Listed().Sites.Count);
        Assert.True(_sites.TryAdd("https://site7.com", _now, _now, out _), "a site already listed was refused by a full list");
    }

    [Fact]
    public void Names_too_long_to_fit_one_frame_together_are_a_full_list_too()
    {
        var names = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 55));
        var sites = Enumerable.Range(0, 256).Select(n => $"{names}.s{n:D3}.com").ToList();
        Assert.Equal(NeverSaveSites.MaximumCharacters, sites.Sum(site => site.Length));
        Write(sites);

        Assert.False(_sites.TryAdd("https://one-more.com", _now, _now, out var problem));
        Assert.Equal("the list is full", problem);
        Assert.Equal(sites.Count, Listed().Sites.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"v":2,"sites":[]}""")]
    [InlineData("""{"v":1}""")]
    [InlineData("""{"v":1,"sites":[],"more":1}""")]
    [InlineData("""{"v":1,"sites":["example.com"]}""")]
    [InlineData("""{"v":1,"sites":[{"site":"example.com"}]}""")]
    [InlineData("""{"v":1,"sites":[{"site":"example.com","added":"yesterday"}]}""")]
    [InlineData("""{"v":1,"sites":[{"site":7,"added":"2026-12-01T00:00:00Z"}]}""")]
    [InlineData("""{"v":1,"sites":[{"site":"example.com/path","added":"2026-12-01T00:00:00Z"}]}""")]
    [InlineData("""{"v":1,"sites":[{"site":"example.com","added":"2026-12-01T00:00:00Z"},{"site":"example.com","added":"2026-12-02T00:00:00Z"}]}""")]
    [InlineData("""{"v":1,"sites":[],"sites":[]}""")]
    public void A_file_keypaste_did_not_write_so_is_unreadable_and_left_as_it_is(string contents)
    {
        File.WriteAllText(_sites.Path, contents);

        Assert.Null(_sites.Read());
        Assert.False(_sites.TryAdd("https://example.com", _now, _now, out var problem));
        Assert.Equal("the list can't be read, so it was left as it is", problem);
        Assert.False(_sites.TryRemove("example.com", out _));
        Assert.Equal(contents, File.ReadAllText(_sites.Path));
    }

    [Fact]
    public void A_site_the_suffix_list_no_longer_calls_one_stays_readable()
    {
        Write(["app.example.com"]);

        Assert.Equal("app.example.com", Assert.Single(Listed().Sites).Site);
        Assert.True(Listed().Covers("app.example.com"));
        Assert.False(Listed().Covers("example.com"));
    }

    [Fact]
    public void Choices_made_at_once_are_all_kept()
    {
        Parallel.For(0, 24, n => Assert.True(NeverSaveSites.In(_directory).TryAdd($"https://site{n}.com", _now, _now, out var problem), problem));

        Assert.Equal(24, Listed().Sites.Count);
    }

    [Fact]
    public void The_file_is_its_owner_s_alone()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows files inherit the profile's permissions.");
        Add("https://example.com", _now);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, OperatingSystem.IsWindows() ? default : File.GetUnixFileMode(_sites.Path));
    }

    private NeverSaveList Listed() => Assert.IsType<NeverSaveList>(_sites.Read());

    private void Add(string address, DateTimeOffset added) => Assert.True(_sites.TryAdd(address, added, _now, out var problem), problem);

    private void Write(IEnumerable<string> sites) => File.WriteAllText(
        _sites.Path,
        $$"""{"v":1,"sites":[{{string.Join(',', sites.Select(site => $$"""{"site":"{{site}}","added":"2026-12-01T00:00:00Z"}"""))}}]}""",
        Encoding.ASCII);
}
