using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A page's new password, made by the person in keypaste's generator window: it gets one only once they apply it, and only while it waits.</summary>
public sealed partial class SessionBrowsersTests
{
    private const string _signUp = "https://shop.example/signup";

    // What the window was opened for last.
    private PageGenerator? _page;

    [Fact]
    public async Task A_page_gets_no_password_however_often_it_asks_until_the_person_applies_one()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var opened = (await link.GenerateAsync(Generate(_signUp), Token))!;

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Generated = opened.Generated }, await link.GenerateAsync(Ask(_signUp, opened.Generated), Token));
        }

        _page!.Close();
        var closed = await link.GenerateAsync(Ask(_signUp, opened.Generated), Token);

        Assert.Equal((BrowserOutcome.Done, string.Empty), (opened.Outcome, opened.Password));
        Assert.Equal((BrowserOutcome.Refused, string.Empty), (closed!.Outcome, closed.Password));
        Assert.False(_page.TryApply("too-late", "id"));
        Assert.Empty(_vault.ReadGeneratorHistory());
        Assert.Equal(before, _log.Lines().Count);
    }

    [Fact]
    public async Task What_the_person_applies_is_recorded_and_sent_once_to_the_page_that_waits()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;
        var opened = (await link.GenerateAsync(Generate(_signUp), Token))!;
        Assert.Equal(("shop.example", "Chrome", "laptop", VaultIdentity.Of(_directory, VaultPath).Path), (_page!.Site, _page.Browser, _page.Pairing, _page.VaultPath));

        var kept = Apply(_page, "made-by-the-person");
        var sent = await link.GenerateAsync(Ask(_signUp, opened.Generated), Token);
        var again = await link.GenerateAsync(Ask(_signUp, opened.Generated), Token);

        Assert.Equal((BrowserOutcome.Done, "made-by-the-person", kept), (sent!.Outcome, sent.Password, sent.Generated));
        Assert.Equal((BrowserOutcome.Refused, string.Empty), (again!.Outcome, again.Password));
        Assert.Equal(PageGeneratorEnd.Given, await _page.Ended);
        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal(("generate", "granted", "prompt"), Field(line));
        Assert.EndsWith("on https://shop.example:443", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("made-by-the-person", _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_site_another_browser_and_another_id_get_nothing_of_it()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await PairedAsync(owner, "office");
        await using var office = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        Assert.Equal(BrowserOutcome.Done, (await office.CheckAsync(Check("office", _key), Token))?.Outcome);
        var opened = (await link.GenerateAsync(Generate(_signUp), Token))!;
        Apply(_page!, "made-by-the-person");

        var others = new[]
        {
            await link.GenerateAsync(Ask("https://evil.example/", opened.Generated), Token),
            await link.GenerateAsync(Ask("http://shop.example/", opened.Generated), Token),
            await link.GenerateAsync(Ask(_signUp, "0123456789abcdef0123456789abcdef"), Token),
            await office.GenerateAsync(new BrowserGenerateRequest("office", _key, _signUp) { Window = opened.Generated, Vault = VaultPath, Session = "session-one" }, Token),
        };

        Assert.All(others, other => Assert.Equal((BrowserOutcome.Refused, string.Empty), (other!.Outcome, other.Password)));
        Assert.Equal("made-by-the-person", (await link.GenerateAsync(Ask(_signUp, opened.Generated), Token))!.Password);
    }

    [Theory]
    [InlineData("says so")]
    [InlineData("stops asking")]
    [InlineData("another asks")]
    [InlineData("unpaired")]
    [InlineData("locked")]
    public async Task A_page_that_no_longer_waits_gets_nothing_applied_after(string why)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var opened = (await link.GenerateAsync(Generate(_signUp), Token))!;
        var first = _page!;
        _fixture.Clock.Advance(PageGenerator.Lease - TimeSpan.FromSeconds(1));
        await link.GenerateAsync(Ask(_signUp, opened.Generated), Token);
        _fixture.Clock.Advance(PageGenerator.Lease - TimeSpan.FromSeconds(1));
        Assert.False(first.Ended.IsCompleted);

        switch (why)
        {
            case "says so":
                await link.GenerateAsync(Ask(_signUp, opened.Generated) with { Left = true }, Token);
                break;
            case "stops asking":
                _fixture.Clock.Advance(TimeSpan.FromSeconds(1));
                break;
            case "another asks":
                await link.GenerateAsync(Generate("https://other.example/"), Token);
                Assert.Equal("other.example", _page!.Site);
                break;
            case "unpaired":
                Assert.True(owner.Browsers.Remove("laptop").Removed);
                break;
            default:
                _lifetime.End();
                break;
        }

        Assert.Equal(PageGeneratorEnd.Left, await first.Ended.WaitAsync(_wait, Token));
        Assert.False(first.TryApply("too-late", "id"));

        if (why is not ("unpaired" or "locked"))
        {
            Assert.Equal((BrowserOutcome.Refused, string.Empty), ((await link.GenerateAsync(Ask(_signUp, opened.Generated), Token))!.Outcome, string.Empty));
        }
    }

    [Fact]
    public async Task Two_connections_that_ask_together_are_given_what_was_applied_once()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await link.GenerateAsync(Generate(_signUp), Token);
        var page = _page!;
        Apply(page, "made-by-the-person");

        var given = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 32, _ =>
        {
            if (page.Ask() is { } applied)
            {
                given.Add(applied.Value);
            }
        });

        Assert.Equal(["made-by-the-person"], given);
        Assert.False(page.TryApply("another", "id"));
    }

    [Fact]
    public async Task What_the_log_cannot_record_is_not_sent()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var opened = (await link.GenerateAsync(Generate(_signUp), Token))!;
        Apply(_page!, "made-by-the-person");
        _log.Log.Dispose();

        var sent = await link.GenerateAsync(Ask(_signUp, opened.Generated), Token);

        Assert.Equal((BrowserOutcome.Refused, string.Empty), (sent!.Outcome, sent.Password));
        Assert.NotEqual(PageGeneratorEnd.Given, _page!.Ended.IsCompleted ? await _page.Ended : PageGeneratorEnd.Left);
    }

    [Fact]
    public async Task An_extension_that_made_passwords_in_the_page_gets_none_and_the_window_says_so_once()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var first = await link.GenerateAsync(Generate(_signUp) with { Opens = false }, Token);
        var told = _page!;
        _page = null;
        var second = await link.GenerateAsync(Generate(_signUp) with { Opens = false }, Token);

        Assert.All([first, second], reply => Assert.Equal((BrowserOutcome.Refused, string.Empty, string.Empty), (reply!.Outcome, reply.Password, reply.Generated)));
        Assert.Equal(PageGeneratorEnd.Outdated, await told.Ended);
        Assert.Null(_page);
    }

    [Fact]
    public async Task A_pairing_can_bring_the_window_up_only_so_often()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        for (var i = 0; i < OwnerPairings.GenerationsPerPairing; i++)
        {
            Assert.Equal(BrowserOutcome.Done, (await link.GenerateAsync(Generate(_signUp), Token))?.Outcome);
        }

        _page = null;
        var past = await link.GenerateAsync(Generate(_signUp), Token);
        Assert.Null(_page);
        _fixture.Clock.Advance(OwnerPairings.ProposalWindow);
        var later = await link.GenerateAsync(Generate(_signUp), Token);

        Assert.Equal((BrowserOutcome.Refused, BrowserOutcome.Done), (past!.Outcome, later!.Outcome));
        Assert.Contains("too many", past.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_field_no_password_can_meet_opens_no_window()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        Assert.Equal(BrowserOutcome.Refused, (await link.GenerateAsync(Generate(_signUp) with { MaxLength = 6 }, Token))?.Outcome);
        Assert.Null(_page);
    }

    [Fact]
    public async Task A_page_whose_window_could_not_open_waits_for_none()
    {
        await using var owner = Owner.Start(this, showRefusal: "this keypaste has no window to show");
        await using var link = await PairedLinkAsync(owner);

        Assert.Equal(BrowserOutcome.Refused, (await link.GenerateAsync(Generate(_signUp), Token))?.Outcome);
        Assert.Equal(PageGeneratorEnd.Left, await _page!.Ended);
    }

    private BrowserGenerateRequest Generate(string url) => new("laptop", _key, url) { Opens = true, Vault = VaultPath, Session = "session-one" };

    private BrowserGenerateRequest Ask(string url, string window) => new("laptop", _key, url) { Window = window, Vault = VaultPath, Session = "session-one" };

    /// <summary>The person applies a password in the window, which keeps it first.</summary>
    /// <returns>The history's id for it.</returns>
    private string Apply(PageGenerator page, string password)
    {
        using var value = new SecretBuffer();
        value.Append(password);
        var kept = _vault.KeepGeneratedForBrowser(value, page.Pairing);
        _vault.Save();
        Assert.True(page.TryApply(password, kept));
        return kept;
    }

    /// <summary>A page asks, the person applies a password, and the page gets it.</summary>
    private async Task<BrowserGenerateReply?> MadeAsync(BrowserLink link, string url)
    {
        var opened = await link.GenerateAsync(Generate(url), Token);
        Apply(_page!, "made-by-the-person");
        return await link.GenerateAsync(Ask(url, opened!.Generated), Token);
    }
}
