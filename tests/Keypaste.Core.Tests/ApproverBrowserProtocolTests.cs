using System.Text;
using Keypaste.Core.Browser;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The browser's attachment and its requests on the owner's pipe: each round-trips, and a malformed one is refused.</summary>
[Trait("Level", "Unit")]
public sealed class ApproverBrowserProtocolTests
{
    private const string _key = "MQu2Pw2EUqX0XIK3ujeb1Gf9xf0LHcNSVW+uaR7kk1c=";

    [Fact]
    public void A_browser_s_attachment_round_trips_and_names_no_agent()
    {
        var request = new AttachRequest("/vaults/personal.kdbx") { Browser = BrowserIdentity.FirefoxAddOns.Caller };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out AttachRequest? decoded));
        Assert.Equal(request, decoded);
        Assert.Null(decoded.Client);
        Assert.Null(decoded.Exposure);
    }

    /// <summary>Each row is a browser's attachment, which decodes, with one defect.</summary>
    [Theory]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","browser":"browser@keypaste.com","client_name":"claude-code"}""")]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","browser":"browser@keypaste.com","client_label":"cursor"}""")]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","browser":"browser@keypaste.com","exposure":["**"]}""")]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","browser":""}""")]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","browser":"chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/"}""")]
    public void An_attachment_that_names_a_browser_and_an_agent_or_a_browser_out_of_bounds_is_refused(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","vault":"/v.kdbx","browser":"browser@keypaste.com"}"""), out AttachRequest? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out AttachRequest? _));
    }

    [Fact]
    public void An_attach_reply_carries_the_database_hash_it_was_given()
    {
        var hash = new string('0', 63) + "f";
        var told = AttachReply.To("s") with { DatabaseHash = hash };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(told), out AttachReply? decoded));
        Assert.Equal(hash, decoded.DatabaseHash);
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(AttachReply.To("s")), out AttachReply? untold));
        Assert.Null(untold.DatabaseHash);
    }

    /// <summary>Each row is an attachment carrying a hash, or a refusal carrying none, which decode, with one defect.</summary>
    [Theory]
    [InlineData("""{"kind":"attach","session":"s","reason":"","database_hash":"ABCDEF0000000000000000000000000000000000000000000000000000000000"}""")]
    [InlineData("""{"kind":"attach","session":"s","reason":"","database_hash":"abc"}""")]
    [InlineData("""{"kind":"attach","method":0,"reason":"locked","database_hash":"abcdef0000000000000000000000000000000000000000000000000000000000"}""")]
    public void A_database_hash_that_is_not_a_lowercase_sha_256_or_beside_a_refusal_is_refused(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(
            ApproverFrame.Versioned("""{"kind":"attach","session":"s","reason":"","database_hash":"abcdef0000000000000000000000000000000000000000000000000000000000"}"""),
            out AttachReply? _));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","method":0,"reason":"locked"}"""), out AttachReply? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out AttachReply? _));
    }

    [Fact]
    public void The_requests_round_trip_as_their_own_kinds()
    {
        var pair = new BrowserPairRequest(_key) { Vault = "/v.kdbx", Session = "s" };
        var check = new BrowserCheckRequest("keypaste on this computer", _key) { Vault = "/v.kdbx", Session = "s" };
        var list = new BrowserListRequest("keypaste on this computer", _key, "https://github.com/login") { SubmitUrl = "https://github.com/session", Vault = "/v.kdbx", Session = "s" };
        var withoutForm = list with { SubmitUrl = null };
        var release = new BrowserReleaseRequest("keypaste on this computer", _key, "https://github.com/login", "0123456789abcdef0123456789abcdef") { SubmitUrl = "https://github.com/session", Vault = "/v.kdbx", Session = "s" };
        var show = new BrowserShowRequest(BrowserShow.NewLogin) { VaultName = "Acme", Url = "https://github.com/login", Vault = "/v.kdbx", Session = "s" };
        var browserLock = new BrowserLockRequest { Vault = "/v.kdbx", Session = "s" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(pair), out BrowserPairRequest? decodedPair));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(check), out BrowserCheckRequest? decodedCheck));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(list), out BrowserListRequest? decodedList));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(withoutForm), out BrowserListRequest? decodedWithoutForm));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(release), out BrowserReleaseRequest? decodedRelease));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(show), out BrowserShowRequest? decodedShow));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(browserLock), out BrowserLockRequest? decodedLock));

        Assert.Equal(pair, decodedPair);
        Assert.Equal(check, decodedCheck);
        Assert.Equal(list, decodedList);
        Assert.Equal(withoutForm, decodedWithoutForm);
        Assert.Equal(release, decodedRelease);
        Assert.Equal(show, decodedShow);
        Assert.Equal(browserLock, decodedLock);

        Assert.Equal(ApproverMessageKind.BrowserPair, ApproverProtocol.KindOf(ApproverProtocol.Encode(pair)));
        Assert.Equal(ApproverMessageKind.BrowserCheck, ApproverProtocol.KindOf(ApproverProtocol.Encode(check)));
        Assert.Equal(ApproverMessageKind.BrowserList, ApproverProtocol.KindOf(ApproverProtocol.Encode(list)));
        Assert.Equal(ApproverMessageKind.BrowserRelease, ApproverProtocol.KindOf(ApproverProtocol.Encode(release)));
        Assert.Equal(ApproverMessageKind.BrowserShow, ApproverProtocol.KindOf(ApproverProtocol.Encode(show)));
        Assert.Equal(ApproverMessageKind.BrowserLock, ApproverProtocol.KindOf(ApproverProtocol.Encode(browserLock)));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(list), out BrowserReleaseRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(browserLock), out LockRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new LockRequest { Vault = "/v.kdbx", Session = "s" }), out BrowserLockRequest? _));
    }

    [Fact]
    public void A_login_to_show_and_a_save_nobody_answered_round_trip_and_a_login_is_named_only_when_it_is_what_to_show()
    {
        var show = new BrowserShowRequest(BrowserShow.Login) { Url = "https://github.com/login", Uuid = "0123456789abcdef0123456789abcdef", Vault = "/v.kdbx", Session = "s" };
        var save = new BrowserSaveRequest("laptop", _key, "https://github.com/login", BrowserWrite.Automatic) { Username = "ada", Password = "hunter2", Vault = "/v.kdbx", Session = "s" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(show), out BrowserShowRequest? decodedShow));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(save), out BrowserSaveRequest? decodedSave));
        Assert.Equal((show, save), (decodedShow, decodedSave));

        BrowserShowRequest[] refused =
        [
            show with { Uuid = null },
            show with { Uuid = new string('u', AttachClient.MaximumLength + 1) },
            show with { What = BrowserShow.Open },
            show with { What = BrowserShow.NewLogin },
            show with { What = BrowserShow.Unlock },
        ];
        Assert.All(refused, request => Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out BrowserShowRequest? _)));
    }

    [Theory]
    [InlineData(BrowserWrite.Save, true)]
    [InlineData(BrowserWrite.Automatic, true)]
    [InlineData(BrowserWrite.Choose, true)]
    [InlineData(BrowserWrite.Update, false)]
    [InlineData(BrowserWrite.Draft, false)]
    [InlineData(BrowserWrite.Discard, false)]
    [InlineData(BrowserWrite.Undo, false)]
    public void An_email_comes_only_with_an_answer_that_may_save_a_new_login_and_is_not_described(BrowserWrite write, bool carried)
    {
        var save = new BrowserSaveRequest("laptop", _key, "https://github.com/signup", write) { Username = "ada", Email = "ada@mail.example", Vault = "/v.kdbx", Session = "s" };

        Assert.Equal(carried, ApproverProtocol.TryDecode(ApproverProtocol.Encode(save), out BrowserSaveRequest? decoded));
        Assert.Equal(carried ? save : null, decoded);
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(save with { Email = new string('e', BrowserSaveRequest.LongestEmail + 1) }), out BrowserSaveRequest? _));
        Assert.DoesNotContain("mail.example", save.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_pairing_key_item_or_vault_name_out_of_bounds_is_refused()
    {
        var tooLong = new string('k', AttachClient.MaximumLength + 1);

        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new BrowserPairRequest(tooLong) { Vault = "/v", Session = "s" }), out BrowserPairRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new BrowserCheckRequest(tooLong, _key) { Vault = "/v", Session = "s" }), out BrowserCheckRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new BrowserCheckRequest(string.Empty, _key) { Vault = "/v", Session = "s" }), out BrowserCheckRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new BrowserReleaseRequest("laptop", _key, "https://github.com/", string.Empty) { Vault = "/v", Session = "s" }), out BrowserReleaseRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new BrowserShowRequest(BrowserShow.Unlock) { VaultName = tooLong, Vault = "/v", Session = "s" }), out BrowserShowRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new BrowserShowRequest((BrowserShow)9) { Vault = "/v", Session = "s" }), out BrowserShowRequest? _));
    }

    [Fact]
    public void A_list_round_trips_names_with_no_password_and_carries_them_only_when_done()
    {
        var list = new BrowserListReply(BrowserOutcome.Done, string.Empty)
        {
            Site = "github.com",
            Names = [new BrowserLoginName("0123456789abcdef0123456789abcdef", "GitHub", "ada") { Vault = "Personal", HasCode = true }, new BrowserLoginName("fedcba9876543210fedcba9876543210", "GitHub work", "ada") { Vault = "Personal" }],
            LockedVaults = ["Acme"],
            Warning = "This page's connection is not secure.",
        };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(list), out BrowserListReply? decoded));
        Assert.Equal((list.Outcome, list.Site, list.Warning), (decoded.Outcome, decoded.Site, decoded.Warning));
        Assert.Equal(list.Names, decoded.Names);
        Assert.Equal(list.LockedVaults, decoded.LockedVaults);
        Assert.DoesNotContain("password", Encoding.UTF8.GetString(ApproverProtocol.Encode(list)), StringComparison.Ordinal);

        var refusedWithNames = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ApproverProtocol.Encode(list)).Replace("\"outcome\":0", "\"outcome\":2", StringComparison.Ordinal));
        Assert.False(ApproverProtocol.TryDecode(refusedWithNames, out BrowserListReply? _));
    }

    [Fact]
    public void The_replies_round_trip_and_a_release_carries_one_login_only_when_done()
    {
        var reply = new BrowserReply(BrowserOutcome.NotPaired, "no pairing of this browser has that id") { Pairing = "keypaste on this computer" };
        var login = new BrowserLogin("ada", "hunter2", "GitHub", "0123456789abcdef0123456789abcdef");
        var fill = new BrowserFillReply(BrowserOutcome.Done, string.Empty) { Logins = [login] };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out BrowserReply? decodedReply));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(fill), out BrowserFillReply? decodedFill));

        Assert.Equal(reply, decodedReply);
        Assert.Equal(fill.Logins, decodedFill.Logins);
        Assert.Equal(BrowserOutcome.Done, decodedFill.Outcome);

        var refusedWithLogins = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ApproverProtocol.Encode(fill)).Replace("\"outcome\":0", "\"outcome\":2", StringComparison.Ordinal));
        var unknownOutcome = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ApproverProtocol.Encode(reply)).Replace("\"outcome\":3", "\"outcome\":9", StringComparison.Ordinal));
        var two = ApproverProtocol.Encode(fill with { Logins = [login, login] });

        Assert.False(ApproverProtocol.TryDecode(refusedWithLogins, out BrowserFillReply? _));
        Assert.False(ApproverProtocol.TryDecode(unknownOutcome, out BrowserReply? _));
        Assert.False(ApproverProtocol.TryDecode(two, out BrowserFillReply? _));
    }

    [Fact]
    public void A_browser_s_attach_reply_carries_the_features_its_owner_decides_and_an_older_owner_s_none()
    {
        var told = AttachReply.To("s") with { BrowserFeatures = BrowserFeatures.All };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(told), out AttachReply? decoded));
        Assert.Equal(BrowserFeatures.All, decoded.BrowserFeatures);
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","session":"s","reason":""}"""), out AttachReply? older));
        Assert.Null(older.BrowserFeatures);
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","method":0,"reason":"locked","browser_features":["fill"]}"""), out AttachReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","session":"s","reason":"","browser_features":[1]}"""), out AttachReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","session":"s","reason":"","browser_features":[""]}"""), out AttachReply? _));
    }

    [Fact]
    public void A_fill_round_trips_the_parts_the_page_shows_a_continuation_and_a_frame_s_tab_and_a_relay_before_them_asks_for_both()
    {
        var release = new BrowserReleaseRequest("laptop", _key, "https://idmsa.apple.com/signin", "0123456789abcdef0123456789abcdef")
        {
            TopUrl = "https://www.icloud.com/",
            Fill = BrowserFill.Password,
            Continued = true,
            Vault = "/v.kdbx",
            Session = "s",
        };
        var list = new BrowserListRequest("laptop", _key, "https://idmsa.apple.com/signin") { TopUrl = "https://www.icloud.com/", Vault = "/v.kdbx", Session = "s" };
        var unasked = list with { AsksTrust = false };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(release), out BrowserReleaseRequest? decodedRelease));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(list), out BrowserListRequest? decodedList));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(unasked), out BrowserListRequest? decodedUnasked));
        Assert.Equal(release, decodedRelease);
        Assert.Equal(list, decodedList);
        Assert.Equal(unasked, decodedUnasked);

        // A list that may ask writes no asks_trust, as a relay before the fill shortcut wrote none; one that is not a boolean is refused.
        Assert.DoesNotContain("asks_trust", System.Text.Encoding.UTF8.GetString(ApproverProtocol.Encode(list)), StringComparison.Ordinal);
        var olderList = """{"kind":"browser-list","vault":"/v.kdbx","session":"s","pairing":"laptop","identification_key":"k","url":"https://github.com/"}""";
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderList), out BrowserListRequest? asks));
        Assert.True(asks.AsksTrust);
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderList.Replace("}", ""","asks_trust":"false"}""", StringComparison.Ordinal)), out BrowserListRequest? _));

        // What a 1.0.0 relay writes: no fill, no continuation and no tab.
        var older = """{"kind":"browser-release","vault":"/v.kdbx","session":"s","pairing":"laptop","identification_key":"k","url":"https://github.com/","uuid":"0123456789abcdef0123456789abcdef"}""";
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(older), out BrowserReleaseRequest? both));
        Assert.Equal((BrowserFill.Both, false, (string?)null), (both.Fill, both.Continued, both.TopUrl));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(older.Replace("}", ""","fill":9}""", StringComparison.Ordinal)), out BrowserReleaseRequest? _));

        // The 11-28 build's one-time code as a part of a login's fill is no part this owner knows: a code leaves only through browser-code.
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(older.Replace("}", ""","fill":3}""", StringComparison.Ordinal)), out BrowserReleaseRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(older.Replace("}", ""","continued":"true"}""", StringComparison.Ordinal)), out BrowserReleaseRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(older.Replace("}", ""","top_url":3}""", StringComparison.Ordinal)), out BrowserReleaseRequest? _));
    }

    [Fact]
    public void Only_the_pick_of_one_login_may_say_that_the_page_asks_for_an_email()
    {
        var pick = new BrowserReleaseRequest("laptop", _key, "https://github.com/", "0123456789abcdef0123456789abcdef") { EmailOnly = true, Vault = "/v.kdbx", Session = "s" };

        foreach (var asked in new[] { pick, pick with { Fill = BrowserFill.Username } })
        {
            Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(asked), out BrowserReleaseRequest? decoded));
            Assert.Equal(asked, decoded);
        }

        // Any other fill is the frame it always was.
        Assert.DoesNotContain("email_only", System.Text.Encoding.UTF8.GetString(ApproverProtocol.Encode(pick with { EmailOnly = false })), StringComparison.Ordinal);
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(pick with { Fill = BrowserFill.Password }), out BrowserReleaseRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(pick with { Continued = true }), out BrowserReleaseRequest? _));

        var list = """{"kind":"browser-list","vault":"/v.kdbx","session":"s","pairing":"laptop","identification_key":"k","url":"https://github.com/"}""";
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(list), out BrowserListRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(list.Replace("}", ""","email_only":true}""", StringComparison.Ordinal)), out BrowserListRequest? _));
    }

    [Fact]
    public void A_fill_reply_round_trips_where_it_continues_and_an_older_owner_s_none()
    {
        var login = new BrowserLogin("ada", string.Empty, "GitHub", "0123456789abcdef0123456789abcdef");
        var fill = new BrowserFillReply(BrowserOutcome.Done, string.Empty) { Logins = [login], ContinueSite = "github.com", ContinueSeconds = 120 };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(fill), out BrowserFillReply? decoded));
        Assert.Equal(fill.Logins, decoded.Logins);
        Assert.Equal(("github.com", 120), (decoded.ContinueSite, decoded.ContinueSeconds));

        var older = """{"kind":"browser-release","outcome":0,"reason":"","logins":[{"login":"ada","password":"hunter2","name":"GitHub","uuid":"0123456789abcdef0123456789abcdef"}]}""";
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(older), out BrowserFillReply? both));
        Assert.Single(both.Logins);
        Assert.Equal((string.Empty, 0), (both.ContinueSite, both.ContinueSeconds));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(older.Replace("]}", "],\"continue_site\":\"github.com\"}", StringComparison.Ordinal)), out BrowserFillReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(older.Replace("]}", "],\"continue_site\":\"github.com\",\"continue_seconds\":0}", StringComparison.Ordinal)), out BrowserFillReply? _));
    }

    [Fact]
    public void A_code_fill_round_trips_a_continuation_and_a_frame_s_tab_and_where_it_continues_and_a_relay_or_owner_before_them_names_none()
    {
        var request = new BrowserCodeRequest("laptop", _key, "https://idmsa.apple.com/verify", "0123456789abcdef0123456789abcdef")
        {
            TopUrl = "https://www.icloud.com/",
            Continued = true,
            Vault = "/v.kdbx",
            Session = "s",
        };
        var reply = new BrowserCodeReply(BrowserOutcome.Done, string.Empty) { Code = "123456", ContinueSite = "apple.com", ContinueSeconds = 120 };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out BrowserCodeRequest? decodedRequest));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out BrowserCodeReply? decodedReply));
        Assert.Equal(request, decodedRequest);
        Assert.Equal(reply, decodedReply);

        var olderRequest = """{"kind":"browser-code","vault":"/v.kdbx","session":"s","pairing":"laptop","identification_key":"k","url":"https://github.com/","uuid":"0123456789abcdef0123456789abcdef"}""";
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderRequest), out BrowserCodeRequest? picked));
        Assert.Equal((false, (string?)null), (picked.Continued, picked.TopUrl));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderRequest.Replace("}", ""","continued":"true"}""", StringComparison.Ordinal)), out BrowserCodeRequest? _));

        var olderReply = """{"kind":"browser-code","outcome":0,"reason":"","code":"123456"}""";
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderReply), out BrowserCodeReply? plain));
        Assert.Equal((string.Empty, 0), (plain.ContinueSite, plain.ContinueSeconds));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderReply.Replace("}", ""","continue_seconds":120}""", StringComparison.Ordinal)), out BrowserCodeReply? _));
    }

    [Fact]
    public void The_never_save_list_and_an_addition_round_trip_and_a_check_without_the_list_is_the_frame_it_always_was()
    {
        var read = new BrowserNeverSitesRequest("laptop", _key) { Vault = "/v.kdbx", Session = "s" };
        var add = read with { Add = new NeverSiteChoice("https://app.example.com", DateTimeOffset.FromUnixTimeMilliseconds(1796302800123)) };
        var reply = new BrowserNeverSitesReply(BrowserOutcome.Done, string.Empty) { Fingerprint = "0123456789abcdef", Sites = ["example.com", "[::1]"] };
        var check = new BrowserReply(BrowserOutcome.Done, string.Empty) { Pairing = "laptop", NeverSites = "0123456789abcdef" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(read), out BrowserNeverSitesRequest? decodedRead));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(add), out BrowserNeverSitesRequest? decodedAdd));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out BrowserNeverSitesReply? decodedReply));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(check), out BrowserReply? decodedCheck));
        Assert.Equal((read, add, check), (decodedRead, decodedAdd, decodedCheck));
        Assert.Equal(reply.Fingerprint, decodedReply.Fingerprint);
        Assert.Equal(reply.Sites, decodedReply.Sites);
        Assert.Equal(ApproverMessageKind.BrowserNeverSites, ApproverProtocol.KindOf(ApproverProtocol.Encode(read)));

        Assert.DoesNotContain("never_sites", Encoding.UTF8.GetString(ApproverProtocol.Encode(check with { NeverSites = null })), StringComparison.Ordinal);
        Assert.DoesNotContain("example", $"{add} {add.Add} {reply}", StringComparison.Ordinal);
        Assert.DoesNotContain(_key, add.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"url\":\"https://example.com\"")]
    [InlineData("\"added\":1796302800123")]
    [InlineData("\"url\":\"https://example.com/account\",\"added\":1796302800123")]
    [InlineData("\"url\":\"https://example.com?q=1\",\"added\":1796302800123")]
    [InlineData("\"url\":\"example.com\",\"added\":1796302800123")]
    [InlineData("\"url\":null,\"added\":1796302800123")]
    [InlineData("\"url\":\"https://example.com\",\"added\":\"1796302800123\"")]
    [InlineData("\"url\":\"https://example.com\",\"added\":-1")]
    [InlineData("\"url\":\"https://example.com\",\"added\":253402300800000")]
    [InlineData("\"url\":\"https://example.com\",\"added\":1.5")]
    public void An_addition_that_is_not_a_page_s_scheme_and_host_with_a_time_is_no_request(string members)
    {
        var frame = """{"kind":"browser-never-sites","vault":"/v.kdbx","session":"s","pairing":"laptop","identification_key":"k",""" + members + "}";

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out BrowserNeverSitesRequest? _));
    }

    [Theory]
    [InlineData("""{"kind":"browser-never-sites","outcome":2,"reason":"full","fingerprint":"","sites":["example.com"]}""")]
    [InlineData("""{"kind":"browser-never-sites","outcome":2,"reason":"full","fingerprint":"0123456789abcdef","sites":[]}""")]
    [InlineData("""{"kind":"browser-never-sites","outcome":0,"reason":"","fingerprint":"","sites":[]}""")]
    [InlineData("""{"kind":"browser-never-sites","outcome":0,"reason":"","fingerprint":"0123456789ABCDEF","sites":[]}""")]
    [InlineData("""{"kind":"browser-never-sites","outcome":0,"reason":"","fingerprint":"0123456789abcdef","sites":[7]}""")]
    public void An_answer_carries_sites_and_their_fingerprint_only_when_done(string frame) =>
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out BrowserNeverSitesReply? _));

    [Fact]
    public void The_longest_list_kept_fits_one_frame()
    {
        var sites = Enumerable.Range(0, NeverSaveSites.MaximumCount).Select(n => $"{n:D4}".PadLeft(NeverSaveSites.MaximumCharacters / NeverSaveSites.MaximumCount, 'a')).ToList();
        var reply = new BrowserNeverSitesReply(BrowserOutcome.Done, string.Empty) { Fingerprint = "0123456789abcdef", Sites = sites };

        Assert.True(ApproverProtocol.Encode(reply).Length <= Keypaste.Infrastructure.MessageFramer.MaximumPayloadBytes);
    }

    [Fact]
    public void A_check_round_trips_the_extension_s_version_and_its_answer_an_ask_to_check_for_an_update_and_older_frames_name_neither()
    {
        var check = new BrowserCheckRequest("laptop", _key) { ExtensionVersion = "1.0.3", Vault = "/v.kdbx", Session = "s" };
        var reply = new BrowserReply(BrowserOutcome.Done, string.Empty) { Pairing = "laptop", CheckForUpdate = true };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(check), out BrowserCheckRequest? decodedCheck));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out BrowserReply? decodedReply));
        Assert.Equal(check, decodedCheck);
        Assert.Equal(reply, decodedReply);

        // An answer that asks nothing is the frame it always was.
        Assert.DoesNotContain("check_for_update", Encoding.UTF8.GetString(ApproverProtocol.Encode(reply with { CheckForUpdate = false })), StringComparison.Ordinal);

        var olderCheck = """{"kind":"browser-check","vault":"/v.kdbx","session":"s","pairing":"laptop","identification_key":"k"}""";
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderCheck), out BrowserCheckRequest? unversioned));
        Assert.Null(unversioned.ExtensionVersion);

        // A relay that knows versions says the extension sent none with an empty one, apart from a relay that forwards none.
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(check with { ExtensionVersion = string.Empty }), out BrowserCheckRequest? tooOld));
        Assert.Equal(string.Empty, tooOld.ExtensionVersion);
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderCheck.Replace("}", ""","extension_version":"1.0.3-beta"}""", StringComparison.Ordinal)), out BrowserCheckRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderCheck.Replace("}", ""","extension_version":103}""", StringComparison.Ordinal)), out BrowserCheckRequest? _));

        var olderReply = """{"kind":"browser","outcome":0,"reason":"","pairing":"laptop"}""";
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderReply), out BrowserReply? plain));
        Assert.False(plain.CheckForUpdate);
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(olderReply.Replace("}", ""","check_for_update":"true"}""", StringComparison.Ordinal)), out BrowserReply? _));
    }

    [Fact]
    public void A_description_leaves_keys_usernames_and_passwords_out()
    {
        var described = string.Join(
            "\n",
            new BrowserPairRequest(_key).ToString(),
            new BrowserCheckRequest("pairing", _key).ToString(),
            new BrowserListRequest("pairing", _key, "https://github.com/").ToString(),
            new BrowserReleaseRequest("pairing", _key, "https://github.com/", "uuid").ToString(),
            new BrowserFillReply(BrowserOutcome.Done, string.Empty) { Logins = [new BrowserLogin("ada", "hunter2", "GitHub", "uuid")] }.ToString(),
            new BrowserLogin("ada", "hunter2", "GitHub", "uuid").ToString());

        Assert.DoesNotContain(_key, described, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", described, StringComparison.Ordinal);
        Assert.DoesNotContain("ada", described, StringComparison.Ordinal);
    }

    [Fact]
    public void A_generate_a_save_and_a_code_round_trip_and_carry_a_secret_only_when_done()
    {
        var generate = new BrowserGenerateRequest("pairing", _key, "https://shop.example/") { PasswordRules = "required: digit;", MinLength = 8, MaxLength = 64, Pattern = "[a-z]+", Vault = "/v.kdbx", Session = "s" };
        var save = new BrowserSaveRequest("pairing", _key, "https://shop.example/", BrowserWrite.Choose) { SubmitUrl = "https://shop.example/post", Username = "ada", Password = "hunter2", Uuid = "u", Folder = "Work", Generated = "g", Vault = "/v.kdbx", Session = "s" };
        var code = new BrowserCodeRequest("pairing", _key, "https://shop.example/", "u") { Vault = "/v.kdbx", Session = "s" };
        var generated = new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Password = "hunter2", Generated = "g" };
        var written = new BrowserSaveReply(BrowserOutcome.Done, string.Empty) { Written = BrowserWritten.Updated, Uuid = "u" };
        var filled = new BrowserCodeReply(BrowserOutcome.Done, string.Empty) { Code = "123456" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(generate), out BrowserGenerateRequest? decodedGenerate));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(save), out BrowserSaveRequest? decodedSave));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(code), out BrowserCodeRequest? decodedCode));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(generated), out BrowserGenerateReply? decodedGenerated));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(written), out BrowserSaveReply? decodedWritten));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(filled), out BrowserCodeReply? decodedFilled));
        Assert.Equal((generate, save, code), (decodedGenerate, decodedSave, decodedCode));

        var chosen = generate with { Settings = "password length=20 lower" };
        var used = generate with { Used = "g" };
        var held = generated with { Bits = 120, Limits = "max=16 lower" };
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(chosen), out BrowserGenerateRequest? decodedChosen));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(used), out BrowserGenerateRequest? decodedUsed));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(held), out BrowserGenerateReply? decodedHeld));
        Assert.Equal((chosen, used, held), (decodedChosen, decodedUsed, decodedHeld));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(chosen with { Used = "g" }), out BrowserGenerateRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(generate with { Settings = new string('a', BrowserGeneratorSettings.LongestText + 1) }), out BrowserGenerateRequest? _));
        Assert.Equal((generated, written, filled), (decodedGenerated, decodedWritten, decodedFilled));
        Assert.Equal(ApproverMessageKind.BrowserGenerate, ApproverProtocol.KindOf(ApproverProtocol.Encode(generate)));
        Assert.Equal(ApproverMessageKind.BrowserSave, ApproverProtocol.KindOf(ApproverProtocol.Encode(save)));
        Assert.Equal(ApproverMessageKind.BrowserCode, ApproverProtocol.KindOf(ApproverProtocol.Encode(code)));

        var refusedWithPassword = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ApproverProtocol.Encode(generated)).Replace("\"outcome\":0", "\"outcome\":2", StringComparison.Ordinal));
        var refusedWithCode = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ApproverProtocol.Encode(filled)).Replace("\"outcome\":0", "\"outcome\":2", StringComparison.Ordinal));
        var unknownWrite = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(ApproverProtocol.Encode(save)).Replace("\"write\":2", "\"write\":9", StringComparison.Ordinal));
        var longRules = ApproverProtocol.Encode(generate with { PasswordRules = new string('a', ApproverWire.LongestPageRule + 1) });
        var shortLength = ApproverProtocol.Encode(generate with { MaxLength = 0 });

        Assert.False(ApproverProtocol.TryDecode(refusedWithPassword, out BrowserGenerateReply? _));
        Assert.False(ApproverProtocol.TryDecode(refusedWithCode, out BrowserCodeReply? _));
        Assert.False(ApproverProtocol.TryDecode(unknownWrite, out BrowserSaveRequest? _));
        Assert.False(ApproverProtocol.TryDecode(longRules, out BrowserGenerateRequest? _));
        Assert.False(ApproverProtocol.TryDecode(shortLength, out BrowserGenerateRequest? _));
    }

    [Fact]
    public void Whether_a_page_has_a_code_round_trips_as_yes_no_or_cannot_say_and_is_told_only_when_done()
    {
        var question = new BrowserHasCodeRequest("pairing", _key, "https://shop.example/") { Vault = "/v.kdbx", Session = "s" };
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(question), out BrowserHasCodeRequest? decoded));
        Assert.Equal(question, decoded);
        Assert.Equal(ApproverMessageKind.BrowserHasCode, ApproverProtocol.KindOf(ApproverProtocol.Encode(question)));
        Assert.DoesNotContain(_key, question.ToString(), StringComparison.Ordinal);

        foreach (var answer in new bool?[] { true, false, null })
        {
            var reply = new BrowserHasCodeReply(BrowserOutcome.Done, string.Empty) { HasCode = answer };
            Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out BrowserHasCodeReply? decodedReply));
            Assert.Equal(reply, decodedReply);
        }

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"browser-has-code","outcome":2,"reason":"no","has_code":false}"""), out BrowserHasCodeReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"browser-has-code","outcome":0,"reason":"","has_code":"false"}"""), out BrowserHasCodeReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(question), out BrowserListRequest? _));
    }

    /// <summary>JSON can write half of an emoji's two UTF-16 units, which is no text: read as something near it, a login would be saved with another password.</summary>
    [Theory]
    [InlineData("hunter2", "hun\\ud83dter2")]
    [InlineData("hunter2", "hun\\ude00ter2")]
    [InlineData("\"folder\"", "\"\\ud83d\":\"x\",\"folder\"")]
    public void Half_an_emoji_in_a_frame_makes_it_no_request(string text, string broken)
    {
        var frame = Encoding.UTF8.GetString(ApproverProtocol.Encode(new BrowserSaveRequest("pairing", _key, "https://github.com/", BrowserWrite.Save) { Username = "ada", Password = "hunter2", Vault = "/v", Session = "s" }));
        var halved = Encoding.UTF8.GetBytes(frame.Replace(text, broken, StringComparison.Ordinal));

        Assert.False(ApproverProtocol.TryDecode(halved, out BrowserSaveRequest? _));
        Assert.Equal(ApproverMessageKind.Unknown, ApproverProtocol.KindOf(halved));
        Assert.True(ApproverProtocol.TryDecode(Encoding.UTF8.GetBytes(frame.Replace("hunter2", "\\ud83d\\ude00", StringComparison.Ordinal)), out BrowserSaveRequest? whole));
        Assert.Equal("\U0001F600", whole.Password);
    }

    [Fact]
    public void A_save_holding_half_an_emoji_is_never_encoded_as_another_text()
    {
        var save = new BrowserSaveRequest("pairing", _key, "https://github.com/", BrowserWrite.Save) { Username = "ada", Password = "pw", Vault = "/v", Session = "s" };

        Assert.Throws<ArgumentException>(() => ApproverProtocol.Encode(save with { Username = "a\uD83Dda" }));
        Assert.Throws<ArgumentException>(() => ApproverProtocol.Encode(save with { Password = "pw\uDE00" }));
        Assert.Throws<ArgumentException>(() => ApproverProtocol.Encode(save with { Email = "ada\uD83D@mail.example" }));
        Assert.NotEmpty(ApproverProtocol.Encode(save with { Password = "\U0001F600" }));
    }

    [Fact]
    public void A_description_of_a_generate_a_save_or_a_code_leaves_keys_usernames_passwords_and_codes_out()
    {
        var described = string.Join(
            "\n",
            new BrowserGenerateRequest("pairing", _key, "https://github.com/").ToString(),
            new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Password = "hunter2" }.ToString(),
            new BrowserSaveRequest("pairing", _key, "https://github.com/", BrowserWrite.Save) { Username = "ada", Password = "hunter2" }.ToString(),
            new BrowserCodeRequest("pairing", _key, "https://github.com/", "uuid").ToString(),
            new BrowserCodeReply(BrowserOutcome.Done, string.Empty) { Code = "987654" }.ToString());

        Assert.DoesNotContain(_key, described, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", described, StringComparison.Ordinal);
        Assert.DoesNotContain("ada", described, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", described, StringComparison.Ordinal);
    }
}
