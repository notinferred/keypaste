using System.Text;
using System.Text.Json.Nodes;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A sign-in split across pages and frames: a pick releases only the parts the page shows, the next click in the tab continues it
/// once per part within two minutes on the same site, a one-time code leaves only through a code fill and without its seed, and a
/// frame of another site is offered only its own site's logins once it is a known sign-in frame or the person trusted it
/// (THREATS.md T-59, T-80).
/// </summary>
public sealed partial class SessionBrowsersTests
{
    [Fact]
    public async Task A_username_only_page_gets_the_username_and_no_password_leaves_keypaste()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var reply = await link.ReleaseAsync(Release("https://github.com/login", github) with { Fill = BrowserFill.Username }, Token);

        var login = Assert.Single(reply!.Logins);
        Assert.Equal(("dana", string.Empty), (login.Login, login.Password));
        Assert.DoesNotContain("s3cret", Encoding.UTF8.GetString(ApproverProtocol.Encode(reply)), StringComparison.Ordinal);
        Assert.Equal(("github.com", 120), (reply.ContinueSite, reply.ContinueSeconds));

        var line = _log.Lines()[^1];
        Assert.Equal(("fill", "granted", "picked"), (line.GetProperty("args").GetProperty("field").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.Equal("the person picked it in the page's list, its username, on https://github.com:443", line.GetProperty("reason").GetString());
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>The email goes only where the page asks only for one, the username is none itself and the Email field holds one address and nothing else.</summary>
    [Theory]
    [InlineData("dana", "dana@mail.example", "dana@mail.example")]
    [InlineData("", "dana@mail.example", "dana@mail.example")]
    [InlineData("dana@work.example", "dana@mail.example", "dana@work.example")]
    [InlineData("dana", null, "dana")]
    [InlineData("dana", "", "dana")]
    [InlineData("dana", "not an address", "dana")]
    [InlineData("dana", "{USERNAME}@mail.example", "dana")]
    [InlineData("dana", "{REF:U@I:00000000000000000000000000000000}", "dana")]
    [InlineData("dana", "{CMD:/echo dana@mail.example/}", "dana")]
    [InlineData("dana", "kp:///web/Bank#email", "dana")]
    public async Task A_box_that_asks_only_for_an_email_gets_the_login_s_email_or_else_its_username(string username, string? email, string filled)
    {
        var shop = AddLogin("web", "Shop", username, "s3cret", "https://shop.example");
        var name = _vault.EntryNameOf(shop.ToUpperInvariant())!;

        if (email is not null)
        {
            _vault.SetFieldsUnchecked(name, [new FieldWrite("email", email)]);
            _vault.Save();
        }

        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://shop.example/"), Token);
        var asked = await link.ReleaseAsync(Release("https://shop.example/", shop) with { EmailOnly = true }, Token);
        var line = _log.Lines()[^1].GetProperty("reason").GetString();
        var plain = await link.ReleaseAsync(Release("https://shop.example/", shop), Token);

        Assert.Equal((filled, "s3cret"), (Assert.Single(asked!.Logins).Login, asked.Logins[0].Password));
        Assert.Equal(username, Assert.Single(plain!.Logins).Login);
        Assert.Equal(username, Assert.Single(listed!.Names).Username);
        Assert.Equal(
            filled == username ? "the person picked it in the page's list, on https://shop.example:443" : "the person picked it in the page's list, its email and password, on https://shop.example:443",
            line);

        if (filled != username)
        {
            Assert.DoesNotContain(filled, Encoding.UTF8.GetString(ApproverProtocol.Encode(listed)), StringComparison.Ordinal);
            Assert.DoesNotContain(filled, _log.Text(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_page_with_only_an_email_box_gets_the_email_and_the_password_still_follows()
    {
        var shop = AddLogin("web", "Shop", "dana", "s3cret", "https://shop.example");
        _vault.SetFields(_vault.EntryNameOf(shop.ToUpperInvariant())!, [new FieldWrite("Email", "dana@mail.example")]);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var email = await link.ReleaseAsync(Release("https://shop.example/", shop) with { Fill = BrowserFill.Username, EmailOnly = true }, Token);
        var line = _log.Lines()[^1].GetProperty("reason").GetString();
        var password = await link.ReleaseAsync(Release("https://shop.example/next", shop) with { Fill = BrowserFill.Password, Continued = true }, Token);

        Assert.Equal(("dana@mail.example", string.Empty), (Assert.Single(email!.Logins).Login, email.Logins[0].Password));
        Assert.Equal("the person picked it in the page's list, its email, on https://shop.example:443", line);
        Assert.Equal((string.Empty, "s3cret"), (Assert.Single(password!.Logins).Login, password.Logins[0].Password));
    }

    [Fact]
    public async Task An_email_is_filled_as_the_vault_holds_it_at_the_pick_and_never_one_of_several()
    {
        var shop = AddLogin("web", "Shop", "dana", "s3cret", "https://shop.example");
        var name = _vault.EntryNameOf(shop.ToUpperInvariant())!;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        async Task<string> FilledWith(params FieldWrite[] fields)
        {
            _vault.SetFieldsUnchecked(name, fields);
            _vault.Save();
            var reply = await link.ReleaseAsync(Release("https://shop.example/", shop) with { EmailOnly = true }, Token);
            return Assert.Single(reply!.Logins).Login;
        }

        Assert.Equal("dana", await FilledWith(new FieldWrite("Recovery email", "other@mail.example", Type: FieldType.Email)));
        Assert.Equal("dana@mail.example", await FilledWith(new FieldWrite("Email", "dana@mail.example")));
        Assert.Equal("new@mail.example", await FilledWith(new FieldWrite("Email", "new@mail.example")));
        Assert.Equal("dana", await FilledWith(new FieldWrite("EMAIL", "dana@mail.example")));
        Assert.Equal("new@mail.example", await FilledWith(new FieldWrite("EMAIL", "New@mail.example"), new FieldWrite("Email", "new@mail.example")), ignoreCase: true);
        Assert.Equal("dana", await FilledWith(new FieldWrite("EMAIL", "new@mail.example"), new FieldWrite("email", "{PASSWORD}")));
    }

    [Fact]
    public async Task An_email_field_whose_type_lets_nothing_leave_gives_no_email()
    {
        var shop = AddLogin("web", "Shop", "dana", "s3cret", "https://shop.example");
        _vault.SetFieldsUnchecked(_vault.EntryNameOf(shop.ToUpperInvariant())!, [new FieldWrite("Email", "dana@mail.example", true, FieldType.PrivateKey)]);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var reply = await link.ReleaseAsync(Release("https://shop.example/", shop) with { EmailOnly = true }, Token);

        Assert.Equal("dana", Assert.Single(reply!.Logins).Login);
    }

    [Fact]
    public async Task A_password_only_page_gets_the_password_alone_and_an_item_with_no_username_still_fills_it()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        var router = AddLogin("web", "Router", "{REF:U@I:00000000000000000000000000000000}", "r0uter", "https://router.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var password = await link.ReleaseAsync(Release("https://github.com/session", github) with { Fill = BrowserFill.Password }, Token);
        var noUsername = await link.ReleaseAsync(Release("https://router.example/", router) with { Fill = BrowserFill.Password }, Token);
        var both = await link.ReleaseAsync(Release("https://router.example/", router), Token);

        Assert.Equal((string.Empty, "s3cret"), (Assert.Single(password!.Logins).Login, password.Logins[0].Password));
        Assert.Equal("r0uter", Assert.Single(noUsername!.Logins).Password);
        Assert.Empty(both!.Logins);
        Assert.Equal("unfillable", _log.Lines()[^1].GetProperty("method").GetString());
    }

    [Fact]
    public async Task The_next_click_within_two_minutes_on_the_same_site_fills_the_password_once_with_no_pick()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        await link.ReleaseAsync(Release("https://github.com/login", github) with { Fill = BrowserFill.Username }, Token);
        _fixture.Clock.Advance(TimeSpan.FromSeconds(119));
        var continued = await link.ReleaseAsync(Release("https://gist.github.com/session", github) with { Fill = BrowserFill.Password, Continued = true }, Token);
        var again = await link.ReleaseAsync(Release("https://github.com/session", github) with { Fill = BrowserFill.Password, Continued = true }, Token);

        var login = Assert.Single(continued!.Logins);
        Assert.Equal((string.Empty, "s3cret"), (login.Login, login.Password));
        Assert.Equal((string.Empty, 0), (continued.ContinueSite, continued.ContinueSeconds));
        Assert.Empty(again!.Logins);
        Assert.Equal(0, _fixture.Channel.Asked);

        var lines = _log.Lines().TakeLast(2).ToList();
        Assert.Equal(("granted", "continued"), (lines[0].GetProperty("decision").GetString(), lines[0].GetProperty("method").GetString()));
        Assert.Equal(
            "it continued, within two minutes, the person's pick on https://github.com:443, its password, on https://gist.github.com:443",
            lines[0].GetProperty("reason").GetString());
        Assert.Equal(github, lines[0].GetProperty("args").GetProperty("item").GetString(), ignoreCase: true);
        Assert.Equal(("denied", "out-of-scope"), (lines[1].GetProperty("decision").GetString(), lines[1].GetProperty("method").GetString()));
        Assert.Contains("nothing filled in this browser", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_continuation_is_refused_with_no_pick_after_two_minutes_on_another_site_or_scheme_and_for_another_item()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        var other = AddLogin("web", "GitHub work", "sam", "w0rk", "https://github.com");
        AddLogin("web", "GitLab", "dana", "l4b", "https://gitlab.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var password = (string url, string item) => Release(url, item) with { Fill = BrowserFill.Password, Continued = true };

        var unpicked = await link.ReleaseAsync(password("https://github.com/session", github), Token);
        await link.ReleaseAsync(Release("https://github.com/login", github) with { Fill = BrowserFill.Username }, Token);
        var otherItem = await link.ReleaseAsync(password("https://github.com/session", other), Token);
        var otherSite = await link.ReleaseAsync(password("https://gitlab.com/session", github), Token);
        var otherScheme = await link.ReleaseAsync(password("http://github.com/session", github), Token);
        var username = await link.ReleaseAsync(Release("https://github.com/session", github) with { Fill = BrowserFill.Username, Continued = true }, Token);
        _fixture.Clock.Advance(ContinuedFill.Window + TimeSpan.FromSeconds(1));
        var late = await link.ReleaseAsync(password("https://github.com/session", github), Token);

        Assert.All([unpicked, otherItem, otherSite, otherScheme, username, late], reply => Assert.Empty(reply!.Logins));
        Assert.Equal(
            [
                "nothing filled in this browser in the last two minutes is left to continue",
                "the fill it continues was of another login",
                "the fill it continues was on another site",
                "the fill it continues was on another site",
                "the fill it continues has no username left to fill",
                "the fill it continues was more than two minutes ago",
            ],
            _log.Lines().Where(line => line.GetProperty("decision").GetString() == "denied")
                .Select(line => line.GetProperty("reason").GetString()![..line.GetProperty("reason").GetString()!.LastIndexOf(", on ", StringComparison.Ordinal)]));
        Assert.DoesNotContain("s3cret", _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lock_continues_no_fill()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        using var other = new SecondVault(this, "acme");
        await using var owner = Owner.Start(this, () => [new PairingVault(_vault, edit => Write(_lifetime, edit)), other.Pairing]);
        other.Serve(owner);
        await using var link = await PairedLinkAsync(owner);

        await link.ReleaseAsync(Release("https://github.com/login", github) with { Fill = BrowserFill.Username }, Token);
        other.Lifetime.End();
        var continued = await link.ReleaseAsync(Release("https://github.com/session", github) with { Fill = BrowserFill.Password, Continued = true }, Token);

        Assert.Empty(continued!.Logins);
        Assert.Contains("nothing filled in this browser", _log.Lines()[^1].GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_the_username_the_next_clicks_fill_the_password_and_then_the_one_time_code_once_each_and_never_its_seed()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        _vault.SetTotp(_vault.EntryNameOf(github.ToUpperInvariant())!, _base32Secret);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var username = await link.ReleaseAsync(Release("https://github.com/login", github) with { Fill = BrowserFill.Username }, Token);
        _fixture.Clock.Advance(TimeSpan.FromSeconds(100));
        var password = await link.ReleaseAsync(Release("https://github.com/session", github) with { Fill = BrowserFill.Password, Continued = true }, Token);
        _fixture.Clock.Advance(TimeSpan.FromSeconds(100));
        var code = await link.CodeAsync(Code("https://github.com/sessions/two-factor", github) with { Continued = true }, Token);
        var again = await link.CodeAsync(Code("https://github.com/sessions/two-factor", github) with { Continued = true }, Token);

        Assert.Equal(("github.com", 120), (username!.ContinueSite, username.ContinueSeconds));
        Assert.Equal(("github.com", 120), (password!.ContinueSite, password.ContinueSeconds));
        Assert.Equal(BrowserOutcome.Done, code!.Outcome);
        using (var spec = _vault.ReadTotp(_vault.EntryNameOf(github.ToUpperInvariant())!, out _)!)
        {
            Assert.Equal(spec.Code(_fixture.Clock).Value, code.Code);
        }

        Assert.Equal((string.Empty, 0), (code.ContinueSite, code.ContinueSeconds));
        Assert.Equal((BrowserOutcome.Refused, string.Empty), (again!.Outcome, again.Code));
        Assert.Equal(0, _fixture.Channel.Asked);

        foreach (var wire in new[] { ApproverProtocol.Encode(username), ApproverProtocol.Encode(password), ApproverProtocol.Encode(code) })
        {
            Assert.DoesNotContain(_base32Secret, Encoding.UTF8.GetString(wire), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(_base32Secret, _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(code.Code, _log.Text(), StringComparison.Ordinal);
        var lines = _log.Lines().TakeLast(2).ToList();
        Assert.Equal(("code", "granted", "continued"), Field(lines[0]));
        Assert.Equal(
            "it continued, within two minutes, the person's pick on https://github.com:443, its one-time code, on https://github.com:443",
            lines[0].GetProperty("reason").GetString());
        Assert.Equal(("code", "denied", "out-of-scope"), Field(lines[1]));
        Assert.Contains("nothing filled in this browser", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Site code", _base32Secret, FieldType.OneTimeCode, true)]
    [InlineData("Site code", _base32Secret, FieldType.Secret, false)]
    [InlineData("Site code", "", FieldType.OneTimeCode, false)]
    public async Task The_next_click_fills_a_code_kept_in_a_field_of_that_type_where_the_list_marks_one(string field, string value, FieldType type, bool has)
    {
        var shop = AddLogin("web", "Shop", "dana", "pw", "https://shop.example");
        var name = _vault.EntryNameOf(shop.ToUpperInvariant())!;
        _vault.SetFields(name, [new FieldWrite(field, value, true, type)]);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://shop.example/login"), Token);
        var login = await link.ReleaseAsync(Release("https://shop.example/login", shop), Token);
        var code = await link.CodeAsync(Code("https://shop.example/verify", shop) with { Continued = true }, Token);

        Assert.Equal(has, Assert.Single(listed!.Names).HasCode);
        Assert.Equal(has ? ("shop.example", 120) : (string.Empty, 0), (login!.ContinueSite, login.ContinueSeconds));
        Assert.Equal(has ? BrowserOutcome.Done : BrowserOutcome.Refused, code!.Outcome);

        using var spec = _vault.ReadTotp(name, out _);
        Assert.Equal(spec?.Code(_fixture.Clock).Value ?? string.Empty, code.Code);
        Assert.DoesNotContain(_base32Secret, _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_picked_code_leaves_the_login_to_continue_and_no_code_continues_where_none_is_left()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        _vault.SetTotp(_vault.EntryNameOf(github.ToUpperInvariant())!, _base32Secret);
        var plain = AddLogin("web", "GitHub work", "sam", "w0rk", "https://github.com");
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var picked = await link.CodeAsync(Code("https://github.com/sessions/two-factor", github), Token);
        var codeAgain = await link.CodeAsync(Code("https://github.com/sessions/two-factor", github) with { Continued = true }, Token);
        var login = await link.ReleaseAsync(Release("https://github.com/login", github) with { Continued = true }, Token);
        await link.ReleaseAsync(Release("https://github.com/login", plain) with { Fill = BrowserFill.Username }, Token);
        var plainCode = await link.CodeAsync(Code("https://github.com/sessions/two-factor", plain) with { Continued = true }, Token);
        var plainPassword = await link.ReleaseAsync(Release("https://github.com/session", plain) with { Fill = BrowserFill.Password, Continued = true }, Token);

        Assert.Equal((BrowserOutcome.Done, "github.com", 120), (picked!.Outcome, picked.ContinueSite, picked.ContinueSeconds));
        Assert.Equal(BrowserOutcome.Refused, codeAgain!.Outcome);
        Assert.Equal(("dana", "s3cret"), (Assert.Single(login!.Logins).Login, login.Logins[0].Password));
        Assert.Equal(BrowserOutcome.Refused, plainCode!.Outcome);
        Assert.Equal((string.Empty, 0), (plainPassword!.ContinueSite, plainPassword.ContinueSeconds));
        Assert.Equal(
            [
                "the fill it continues has no one-time code left to fill",
                "the fill it continues has no one-time code left to fill",
            ],
            _log.Lines().Where(line => line.GetProperty("decision").GetString() == "denied")
                .Select(line => line.GetProperty("reason").GetString()![..line.GetProperty("reason").GetString()!.LastIndexOf(", on ", StringComparison.Ordinal)]));
        Assert.Equal(("code", "granted", "picked"), Field(_log.Lines().First(line => line.GetProperty("decision").GetString() == "granted" && line.GetProperty("args").GetProperty("field").GetString() == "code")));
    }

    [Fact]
    public async Task A_code_in_a_sign_in_frame_of_another_site_fills_only_where_keypaste_already_fills_the_frame()
    {
        var apple = AddLogin("web", "Apple Account", "dana@example.com", "4pple", "https://idmsa.apple.com");
        _vault.SetTotp(_vault.EntryNameOf(apple.ToUpperInvariant())!, _base32Secret);
        var sso = AddLogin("web", "Shop sign-in", "dana@sso", "ss0", "https://login.sso.example");
        _vault.SetTotp(_vault.EntryNameOf(sso.ToUpperInvariant())!, _base32Secret);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var known = await link.CodeAsync(Code("https://idmsa.apple.com/appleauth/auth/verify", apple) with { TopUrl = "https://www.icloud.com/" }, Token);
        var untrusted = await link.CodeAsync(Code("https://login.sso.example/frame", sso) with { TopUrl = "https://www.shop.example/" }, Token);
        var plain = await link.CodeAsync(Code("http://login.sso.example/frame", sso) with { TopUrl = "https://www.shop.example/" }, Token);

        Assert.Equal(BrowserOutcome.Done, known!.Outcome);
        Assert.Equal(6, known.Code.Length);
        Assert.Equal((BrowserOutcome.Refused, "sign-in from login.sso.example on www.shop.example is not trusted"), (untrusted!.Outcome, untrusted.Reason));
        Assert.Equal((BrowserOutcome.Refused, "keypaste fills a frame of another origin only over https"), (plain!.Outcome, plain.Reason));
        Assert.Empty(_fixture.Channel.FramePrompts);
        var filled = _log.Lines().Single(line => line.GetProperty("decision").GetString() == "granted" && line.GetProperty("args").GetProperty("field").GetString() == "code");
        Assert.Equal(
            "filled the one-time code of the login the person picked in the page's list in a sign-in frame on https://www.icloud.com:443, on https://idmsa.apple.com:443",
            filled.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task A_frame_of_another_site_is_asked_about_once_and_then_offered_only_its_own_site_s_logins()
    {
        var shop = AddLogin("web", "Shop", "dana", "sh0p", "https://www.shop.example");
        var sso = AddLogin("web", "Shop sign-in", "dana@sso", "ss0", "https://login.sso.example");
        _fixture.Channel.AnswerFrame = _ => ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var framed = (string url) => List(url) with { TopUrl = "https://www.shop.example/checkout" };

        var first = await link.ListAsync(framed("https://login.sso.example/frame"), Token);
        var again = await link.ListAsync(framed("https://login.sso.example/frame"), Token);
        var fill = await link.ReleaseAsync(Release("https://login.sso.example/frame", sso) with { TopUrl = "https://www.shop.example/checkout" }, Token);
        var tabLogin = await link.ReleaseAsync(Release("https://login.sso.example/frame", shop) with { TopUrl = "https://www.shop.example/checkout" }, Token);

        var prompt = Assert.Single(_fixture.Channel.FramePrompts);
        Assert.Equal(("laptop", "www.shop.example", "login.sso.example"), (prompt.Pairing, prompt.Top, prompt.Frame));
        Assert.Equal("Allow sign-in from login.sso.example on www.shop.example?", prompt.Question);
        Assert.Equal("login.sso.example", first!.Site);
        Assert.Equal(["Shop sign-in"], first.Names.Select(name => name.Title));
        Assert.Equal(first.Names, again!.Names);
        Assert.Equal("ss0", Assert.Single(fill!.Logins).Password);
        Assert.Empty(tabLogin!.Logins);
        var trust = Assert.Single(owner.Browsers.FrameTrusts());
        Assert.Equal(("laptop", "www.shop.example", "login.sso.example"), (trust.Pairing, trust.Top, trust.Frame));

        var trusted = _log.Lines().Single(line => line.GetProperty("args").GetProperty("field").GetString() == "trust");
        Assert.Equal(("granted", "prompt", "a person trusted sign-in from login.sso.example on www.shop.example"), (trusted.GetProperty("decision").GetString(), trusted.GetProperty("method").GetString(), trusted.GetProperty("reason").GetString()));
        var filled = _log.Lines().Last(line => line.GetProperty("decision").GetString() == "granted" && line.GetProperty("args").GetProperty("field").GetString() == "fill");
        Assert.Equal("the person picked it in the page's list in a sign-in frame on https://www.shop.example:443, on https://login.sso.example:443", filled.GetProperty("reason").GetString());
        Assert.DoesNotContain("sh0p", _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_frame_the_person_does_not_trust_lists_nothing_is_not_asked_again_at_once_and_a_fill_there_is_refused_unasked()
    {
        var sso = AddLogin("web", "Shop sign-in", "dana@sso", "ss0", "https://login.sso.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var framed = List("https://login.sso.example/frame") with { TopUrl = "https://www.shop.example/" };

        var denied = await link.ListAsync(framed, Token);
        var heldBack = await link.ListAsync(framed, Token);
        var fill = await link.ReleaseAsync(Release("https://login.sso.example/frame", sso) with { TopUrl = "https://www.shop.example/" }, Token);

        Assert.Equal((BrowserOutcome.Refused, "a person did not trust sign-in from login.sso.example on www.shop.example"), (denied!.Outcome, denied.Reason));
        Assert.Empty(denied.Names);
        Assert.Equal(BrowserOutcome.Refused, heldBack!.Outcome);
        Assert.Contains("a moment ago", heldBack.Reason, StringComparison.Ordinal);
        Assert.Single(_fixture.Channel.FramePrompts);
        Assert.Empty(fill!.Logins);
        Assert.Contains("is not trusted", _log.Lines()[^1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Empty(owner.Browsers.FrameTrusts());
    }

    /// <summary>The fill shortcut reaching into a frame asks nobody: a frame keypaste knows, trusts or takes for the page lists, and any other is refused.</summary>
    [Fact]
    public async Task A_list_the_fill_shortcut_reached_asks_no_trust_and_lists_only_a_frame_keypaste_already_fills()
    {
        AddLogin("web", "Shop sign-in", "dana@sso", "ss0", "https://login.sso.example");
        AddLogin("web", "Apple Account", "dana@example.com", "4pple", "https://idmsa.apple.com");
        AddLogin("web", "Shop login", "dana@login", "l0gin", "https://login.shop.example");
        _fixture.Channel.AnswerFrame = _ => ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var reached = (string url, string top) => List(url) with { TopUrl = top, AsksTrust = false };

        var unknown = await link.ListAsync(reached("https://login.sso.example/frame", "https://www.shop.example/"), Token);
        var apple = await link.ListAsync(reached("https://idmsa.apple.com/appleauth/auth/authorize/signin", "https://www.icloud.com/"), Token);
        var ownSite = await link.ListAsync(reached("https://login.shop.example/frame", "https://www.shop.example/"), Token);

        Assert.Equal(BrowserOutcome.Refused, unknown!.Outcome);
        Assert.Empty(unknown.Names);
        Assert.Empty(_fixture.Channel.FramePrompts);
        Assert.Equal(["Apple Account"], apple!.Names.Select(name => name.Title));
        Assert.Equal(["Shop login"], ownSite!.Names.Select(name => name.Title));
        var refused = _log.Lines().Single(line => line.GetProperty("decision").GetString() == "denied");
        Assert.Equal(("list", "out-of-scope"), (refused.GetProperty("args").GetProperty("field").GetString(), refused.GetProperty("method").GetString()));
        Assert.Equal("sign-in from login.sso.example on www.shop.example is not trusted, and the fill shortcut asks nobody, on https://login.sso.example:443", refused.GetProperty("reason").GetString());

        // Once the person trusts it at a click, the shortcut reaches it too.
        await link.ListAsync(List("https://login.sso.example/frame") with { TopUrl = "https://www.shop.example/" }, Token);
        var trusted = await link.ListAsync(reached("https://login.sso.example/frame", "https://www.shop.example/"), Token);

        Assert.Single(_fixture.Channel.FramePrompts);
        Assert.Equal(["Shop sign-in"], trusted!.Names.Select(name => name.Title));
    }

    [Theory]
    [InlineData("https://www.icloud.com/")]
    [InlineData("https://icloud.com/")]
    // Apple's own pages are on the list's frame's own site, so they are filled as their pages, with no entry of their own.
    [InlineData("https://appleid.apple.com/sign-in")]
    [InlineData("https://account.apple.com/")]
    public async Task Apple_s_sign_in_frame_is_offered_apple_s_logins_on_icloud_and_apple_account_unasked(string page)
    {
        AddLogin("web", "Apple Account", "dana@example.com", "4pple", "https://idmsa.apple.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://idmsa.apple.com/appleauth/auth/authorize/signin") with { TopUrl = page }, Token);

        Assert.Equal(["Apple Account"], listed!.Names.Select(name => name.Title));
        Assert.Empty(_fixture.Channel.FramePrompts);
    }

    [Fact]
    public async Task Apple_s_sign_in_frame_on_another_site_is_asked_about_as_any_other()
    {
        AddLogin("web", "Apple Account", "dana@example.com", "4pple", "https://idmsa.apple.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://idmsa.apple.com/appleauth/auth/authorize/signin") with { TopUrl = "https://icloud.example/" }, Token);

        Assert.Empty(listed!.Names);
        Assert.Equal("icloud.example", Assert.Single(_fixture.Channel.FramePrompts).Top);
    }

    [Fact]
    public async Task A_frame_of_another_origin_over_http_is_refused_unasked_and_one_of_the_tab_s_own_origin_is_its_page()
    {
        AddLogin("web", "Shop", "dana", "sh0p", "https://www.shop.example");
        AddLogin("web", "Shop sign-in", "dana@sso", "ss0", "http://login.sso.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var plain = await link.ListAsync(List("http://login.sso.example/frame") with { TopUrl = "https://www.shop.example/" }, Token);
        var own = await link.ListAsync(List("https://www.shop.example/frame") with { TopUrl = "https://www.shop.example/checkout" }, Token);

        Assert.Equal((BrowserOutcome.Refused, "keypaste fills a frame of another origin only over https"), (plain!.Outcome, plain.Reason));
        Assert.Equal(["Shop"], own!.Names.Select(name => name.Title));
        Assert.Empty(_fixture.Channel.FramePrompts);
    }

    [Fact]
    public async Task An_https_frame_of_the_page_s_own_site_is_filled_as_the_page_with_its_own_logins_and_no_question()
    {
        AddLogin("web", "Shop checkout", "dana", "sh0p", "https://www.shop.example");
        var login = AddLogin("web", "Shop sign-in", "dana@login", "l0gin", "https://login.shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        const string tab = "https://www.shop.example/checkout";

        var listed = await link.ListAsync(List("https://login.shop.example/frame") with { TopUrl = tab }, Token);
        var filled = await link.ReleaseAsync(Release("https://login.shop.example/frame", login) with { TopUrl = tab }, Token);
        var otherScheme = await link.ListAsync(List("https://login.shop.example/frame") with { TopUrl = "http://www.shop.example/" }, Token);
        var plain = await link.ListAsync(List("http://login.shop.example/frame") with { TopUrl = "http://www.shop.example/" }, Token);

        Assert.Equal(["Shop sign-in"], listed!.Names.Select(name => name.Title));
        Assert.Equal("login.shop.example", listed.Site);
        Assert.Equal("l0gin", Assert.Single(filled!.Logins).Password);
        Assert.Equal("the person picked it in the page's list, on https://login.shop.example:443", _log.Lines().Last(line => line.GetProperty("decision").GetString() == "granted" && line.GetProperty("args").GetProperty("field").GetString() == "fill").GetProperty("reason").GetString());
        Assert.Equal((BrowserOutcome.Refused, "keypaste fills a sign-in frame of another site only on an https page"), (otherScheme!.Outcome, otherScheme.Reason));
        Assert.Equal((BrowserOutcome.Refused, "keypaste fills a frame of another origin only over https"), (plain!.Outcome, plain.Reason));
        Assert.Empty(_fixture.Channel.FramePrompts);
        Assert.Empty(owner.Browsers.FrameTrusts());
    }

    /// <summary>Anyone on the network answers for an http page, so a frame of another site there is refused unasked, known or trusted.</summary>
    [Fact]
    public async Task A_frame_of_another_site_in_an_http_page_is_refused_even_when_known_or_trusted_over_https()
    {
        var apple = AddLogin("web", "Apple Account", "dana@example.com", "4pple", "https://idmsa.apple.com");
        var sso = AddLogin("web", "Shop sign-in", "dana@sso", "ss0", "https://login.sso.example");
        _fixture.Channel.AnswerFrame = _ => ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var trusted = await link.ListAsync(List("https://login.sso.example/frame") with { TopUrl = "https://www.shop.example/" }, Token);
        var plainList = await link.ListAsync(List("https://login.sso.example/frame") with { TopUrl = "http://www.shop.example/" }, Token);
        var plainFill = await link.ReleaseAsync(Release("https://login.sso.example/frame", sso) with { TopUrl = "http://www.shop.example/" }, Token);
        var plainApple = await link.ReleaseAsync(Release("https://idmsa.apple.com/signin", apple) with { TopUrl = "http://www.icloud.com/" }, Token);
        var plainCode = await link.CodeAsync(Code("https://idmsa.apple.com/verify", apple) with { TopUrl = "http://www.icloud.com/" }, Token);

        Assert.Single(trusted!.Names);
        Assert.Single(_fixture.Channel.FramePrompts);
        const string refusal = "keypaste fills a sign-in frame of another site only on an https page";
        Assert.Equal((BrowserOutcome.Refused, refusal), (plainList!.Outcome, plainList.Reason));
        Assert.Empty(plainList.Names);
        Assert.Empty(plainFill!.Logins);
        Assert.Empty(plainApple!.Logins);
        Assert.Equal((BrowserOutcome.Refused, refusal), (plainCode!.Outcome, plainCode.Reason));
        Assert.DoesNotContain("ss0", _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_frame_none_of_whose_logins_the_vault_holds_is_not_asked_about_and_the_refusal_is_logged()
    {
        AddLogin("web", "Shop", "dana", "sh0p", "https://www.shop.example");
        _fixture.Channel.AnswerFrame = _ => ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://login.sso.example/frame") with { TopUrl = "https://www.shop.example/" }, Token);

        Assert.Equal(BrowserOutcome.Done, listed!.Outcome);
        Assert.Empty(listed.Names);
        Assert.Empty(_fixture.Channel.FramePrompts);
        Assert.Empty(owner.Browsers.FrameTrusts());
        var line = _log.Lines()[^1];
        Assert.Equal(("list", "denied", "out-of-scope"), Field(line));
        Assert.Equal("no login matches sign-in from login.sso.example on www.shop.example, so nobody was asked, on https://login.sso.example:443", line.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task A_trust_whose_line_cannot_be_written_is_not_kept_and_lists_nothing()
    {
        AddLogin("web", "Shop sign-in", "dana@sso", "ss0", "https://login.sso.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        _fixture.Channel.AnswerFrame = _ =>
        {
            _log.Log.Dispose();
            return ApprovalAnswer.ApprovedOnce;
        };

        var listed = await link.ListAsync(List("https://login.sso.example/frame") with { TopUrl = "https://www.shop.example/" }, Token);

        Assert.Equal((BrowserOutcome.Refused, "the audit log could not be written, so nothing was trusted"), (listed!.Outcome, listed.Reason));
        Assert.Empty(listed.Names);
        Assert.Empty(owner.Browsers.FrameTrusts());
        Assert.DoesNotContain("login.sso.example", File.ReadAllText(PairingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pairing_whose_line_cannot_be_written_is_not_kept()
    {
        await using var owner = Owner.Start(this);
        await using var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        _fixture.Channel.AnswerPairing = _ =>
        {
            _log.Log.Dispose();
            return new PairingAnswer(ApprovalAnswer.ApprovedOnce, "laptop");
        };

        var paired = await link.PairAsync(Pair(), Token);

        Assert.Equal((BrowserOutcome.Refused, "the audit log could not be written, so nothing was paired"), (paired!.Outcome, paired.Reason));
        Assert.Empty(owner.Browsers.List());
    }

    [Fact]
    public async Task Removing_a_trust_asks_again_and_removing_the_pairing_removes_its_trusts()
    {
        AddLogin("web", "Shop sign-in", "dana@sso", "ss0", "https://login.sso.example");
        _fixture.Channel.AnswerFrame = _ => ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var framed = List("https://login.sso.example/frame") with { TopUrl = "https://www.shop.example/" };

        await link.ListAsync(framed, Token);
        var removed = owner.Browsers.RemoveFrameTrust(Assert.Single(owner.Browsers.FrameTrusts()));
        var asked = await link.ListAsync(framed, Token);

        Assert.True(removed.Removed, removed.Reason);
        Assert.Equal(2, _fixture.Channel.FramePrompts.Count);
        Assert.Single(asked!.Names);
        var line = _log.Lines().Last(line => line.GetProperty("method").GetString() == "removed");
        Assert.Equal("trust", line.GetProperty("args").GetProperty("field").GetString());

        Assert.True(owner.Browsers.Remove("laptop").Removed);
        Assert.Empty(owner.Browsers.FrameTrusts());
        Assert.DoesNotContain("login.sso.example", File.ReadAllText(PairingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_trust_another_program_writes_into_the_file_proves_nothing()
    {
        AddLogin("web", "Shop sign-in", "dana@sso", "ss0", "https://login.sso.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var file = JsonNode.Parse(File.ReadAllText(PairingsPath))!;
        var pairing = file["pairings"]![0]!;
        file["frames"] = new JsonArray(new JsonObject
        {
            ["pairing"] = "laptop",
            ["top"] = "www.shop.example",
            ["frame"] = "login.sso.example",
            ["created"] = "2026-11-25T00:00:00Z",
            ["key"] = pairing["key"]!.GetValue<string>(),
            ["seals"] = pairing["seals"]!.DeepClone(),
        });
        File.WriteAllText(PairingsPath, file.ToJsonString());

        var listed = await link.ListAsync(List("https://login.sso.example/frame") with { TopUrl = "https://www.shop.example/" }, Token);

        Assert.Empty(listed!.Names);
        Assert.Single(_fixture.Channel.FramePrompts);
        Assert.Empty(owner.Browsers.FrameTrusts());
    }

    [Fact]
    public async Task A_browser_s_attachment_is_told_every_feature_this_owner_decides()
    {
        await using var owner = Owner.Start(this);
        await using var link = await owner.ConnectAsync();

        var attached = await link.AttachAsync(new AttachRequest(VaultPath) { Browser = BrowserIdentity.ChromeWebStore.Caller }, Token);

        Assert.Equal([BrowserFeatures.Fill, BrowserFeatures.Continued, BrowserFeatures.Frames, BrowserFeatures.Version, BrowserFeatures.Generator, BrowserFeatures.Saves, BrowserFeatures.Email, BrowserFeatures.Codes, BrowserFeatures.HasCode, BrowserFeatures.NeverSites, BrowserFeatures.FillEmail], attached!.BrowserFeatures);
    }
}
