using Keypaste.Core.Browser;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

// The sites where keypaste never offers to save, handed over by each browser and read back by all (THREATS.md T-68): only under a
// proven pairing with a vault open, never removed by a browser, and never named in the activity log.
public sealed partial class SessionBrowsersTests
{
    private static readonly DateTimeOffset _chosen = new(2026, 1, 3, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_site_a_browser_hands_over_is_listed_and_the_next_check_names_the_new_list_with_no_line_in_the_log()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = await link.CheckAsync(Check("laptop", _key), Token);
        var lines = _log.Lines().Count;
        var changed = 0;
        owner.Pairings.Changed += (_, _) => changed++;

        var added = await link.NeverSitesAsync(Never("https://app.example.com"), Token);

        Assert.Equal((BrowserOutcome.Done, 1), (added?.Outcome, changed));
        Assert.Equal(["example.com"], added!.Sites);
        Assert.NotEqual(before!.NeverSites, added.Fingerprint);
        Assert.Equal(added.Fingerprint, (await link.CheckAsync(Check("laptop", _key), Token))?.NeverSites);
        Assert.Equal(new NeverSaveSite("example.com", _chosen), Assert.Single(owner.Pairings.NeverSave.Read()!.Sites));
        Assert.Equal(lines, _log.Lines().Count);
        Assert.DoesNotContain("example.com", _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(_vault.ReadEntries(includeReserved: true), entry => $"{entry.Title} {entry.Url} {entry.Notes}".Contains("example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_browsers_lists_are_joined_and_each_reads_both()
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        await using var first = await CheckedLinkAsync(owner);
        await using var second = await CheckedLinkAsync(owner);

        await first.NeverSitesAsync(Never("https://example.com"), Token);
        await first.NeverSitesAsync(Never("https://example.com"), Token);
        await second.NeverSitesAsync(Never("https://www.example.com", _chosen.AddDays(-4)), Token);
        await second.NeverSitesAsync(Never("https://example.org"), Token);

        var read = await first.NeverSitesAsync(Never(null), Token);
        Assert.Equal(["example.org", "example.com"], read!.Sites);
        Assert.Equal(_chosen.AddDays(-4), owner.Pairings.NeverSave.Read()!.Sites[1].Added);
    }

    [Fact]
    public async Task A_site_the_person_takes_off_is_gone_from_the_next_check()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var empty = (await link.NeverSitesAsync(Never(null), Token))!.Fingerprint;
        await link.NeverSitesAsync(Never("https://example.com"), Token);

        Assert.True(owner.Pairings.AllowSaving("example.com").Removed);

        Assert.Equal(empty, (await link.CheckAsync(Check("laptop", _key), Token))?.NeverSites);
        Assert.Empty((await link.NeverSitesAsync(Never(null), Token))!.Sites);
    }

    [Theory]
    [InlineData("unproven")]
    [InlineData("another key")]
    [InlineData("locked")]
    public async Task Without_a_proven_pairing_and_an_open_vault_the_list_is_neither_read_nor_changed(string without)
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        Assert.True(owner.Pairings.NeverSave.TryAdd("https://example.org", _chosen, _chosen, out _));
        await using var link = without == "unproven" ? await owner.AttachAsync(BrowserIdentity.ChromeWebStore) : await CheckedLinkAsync(owner);
        var request = Never("https://example.com");

        if (without == "another key")
        {
            request = request with { IdentificationKey = Convert.ToBase64String(new byte[32]) };
        }

        if (without == "locked")
        {
            _lifetime.End();
        }

        var reply = await link.NeverSitesAsync(request, Token);

        Assert.True(reply is null or { Outcome: not BrowserOutcome.Done, Sites.Count: 0, Fingerprint: "" }, reply?.ToString());
        Assert.Equal("example.org", Assert.Single(owner.Pairings.NeverSave.Read()!.Sites).Site);
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("full")]
    public async Task A_choice_that_can_not_be_kept_is_refused_so_the_extension_keeps_it(string why)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var rows = Enumerable.Range(0, NeverSaveList.MaximumCount).Select(n => $$"""{"site":"s{{n}}.com","added":"2026-01-01T00:00:00Z"}""");
        var contents = why == "full" ? $$"""{"v":1,"sites":[{{string.Join(',', rows)}}]}""" : "not a list";
        await File.WriteAllTextAsync(owner.Pairings.NeverSave.Path, contents, Token);

        var reply = await link.NeverSitesAsync(Never("https://example.com"), Token);
        var check = await link.CheckAsync(Check("laptop", _key), Token);

        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
        Assert.DoesNotContain("example", reply!.Reason, StringComparison.Ordinal);
        Assert.Equal(why == "full", check?.NeverSites is not null);
        Assert.Equal(BrowserOutcome.Done, check?.Outcome);
        Assert.Equal(contents, await File.ReadAllTextAsync(owner.Pairings.NeverSave.Path, Token));
    }

    [Fact]
    public async Task On_a_listed_site_a_login_never_saves_by_itself_nor_is_asked_about_and_one_the_person_saves_still_is()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await link.NeverSitesAsync(Never("https://shop.example"), Token);
        var before = _log.Lines().Count;

        var unasked = await link.SaveLoginAsync(Write("https://www.shop.example/login", BrowserWrite.Automatic, "dana", "pw-one"), Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.None, string.Empty), (unasked?.Outcome, unasked?.Written, unasked?.Uuid));
        Assert.Equal(before, _log.Lines().Count);
        Assert.DoesNotContain(_vault.ReadEntries(), entry => entry.Password == "pw-one");

        var asked = await link.SaveLoginAsync(Write("https://www.shop.example/login", BrowserWrite.Save, "dana", "pw-two"), Token);
        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Saved), (asked?.Outcome, asked?.Written));
    }

    [Fact]
    public async Task While_the_list_can_not_be_read_a_login_is_asked_about_rather_than_saved_by_itself()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await File.WriteAllTextAsync(owner.Pairings.NeverSave.Path, "not a list", Token);

        var reply = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", "pw-one"), Token);

        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
        Assert.DoesNotContain(_vault.ReadEntries(), entry => entry.Password == "pw-one");
    }

    private BrowserNeverSitesRequest Never(string? address, DateTimeOffset? added = null) =>
        new("laptop", _key) { Add = address is null ? null : new NeverSiteChoice(address, added ?? _chosen), Vault = VaultPath, Session = "session-one" };
}
