using System.Net;
using Keypaste.Core.Activity;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Sharing fails closed after the upload: a link is returned only once its record is saved and its
/// audit line written, and any failure on the way withdraws it from the server.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShareServiceTests : IDisposable
{
    private const string _branch = "branch-0427-a5c1";

    private readonly ShareFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_generated_passphrase_is_six_words_that_seal_the_share_and_is_never_logged_kept_sent_or_put_in_the_link()
    {
        using var passphrase = ShareService.GeneratePassphrase();
        var words = new string(passphrase.Value);
        Assert.Equal(6, words.Split(PasswordGenerator.DefaultSeparator).Length);
        Assert.True(ShareService.IsValidPassphrase(passphrase.Value), "a generated passphrase must pass the rule a typed one does");
        using var other = ShareService.GeneratePassphrase();
        Assert.False(passphrase.ValueEquals(other), "two generated passphrases matched");

        using var vault = _fixture.Open();
        var request = ShareFixture.Request(ShareFixture.Chase) with { Passphrase = passphrase };
        var outcome = await _fixture.Service().CreateAsync(vault, request, CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Message);
        Assert.True(outcome.Info!.Passphrase);

        foreach (var (place, text) in new[] { ("link", outcome.Link!), ("audit log", _fixture.AuditText()), ("vault", _fixture.EverythingOnDisk()), ("requests", _fixture.Server.Transcript) })
        {
            Assert.False(text.Contains(words, StringComparison.Ordinal), $"the passphrase reached the {place}");
        }

        Assert.True(ShareAddress.TryRead(outcome.Link!, out var address));
        var opened = await new ShareOpener(new ShareClient(_fixture.Server, ShareEndpoint.Default)).OpenAsync(address, words.ToCharArray(), null, CancellationToken.None);
        Assert.Equal(ShareOpenEnd.Opened, opened.End);
    }

    private int ShareRecordsOnDisk()
    {
        using var vault = _fixture.Open();
        return new ShareStore(vault).List().Count;
    }

    /// <summary>A saved login whose username names its title, whose password names its username and a custom field, and whose URL is given.</summary>
    private static EntryName PlantJoint(Vault vault, string url)
    {
        var joint = new EntryName("Banking", "Joint");
        vault.AddEntry(new VaultEntry
        {
            GroupPath = joint.GroupPath,
            Title = joint.Title,
            Username = "{TITLE}-owner",
            Password = "pw-{USERNAME}-{S:BRANCH}",
            Url = url,
        });
        Assert.True(vault.SetFields(joint, [new FieldWrite("BRANCH", _branch)]));
        vault.Save();
        return joint;
    }

    /// <summary>A link on keypaste.com needs a sign-in, so without one nothing is read out of the vault and nothing is sent.</summary>
    [Fact]
    public async Task Signed_out_a_share_on_the_default_endpoint_is_refused_before_the_vault_is_read()
    {
        Assert.True(new AccountStore(_fixture.Home).Forget());
        var vault = _fixture.Open();
        vault.Dispose();

        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Equal(ShareFailure.AccountRequired, outcome.Failure);
        Assert.Equal(ShareClient.AccountRequiredMessage, outcome.Message);
        Assert.Empty(_fixture.Server.Requests);
        Assert.Empty(_fixture.AuditText());
    }

    [Fact]
    public async Task Signed_out_a_share_on_another_endpoint_needs_no_account()
    {
        Assert.True(new AccountStore(_fixture.Home).Forget());
        using var vault = _fixture.Open();

        var outcome = await _fixture.Service(new Uri("https://share.example.org")).CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
    }

    /// <summary>A token the service refuses uploaded nothing, so there is no record to save and no link to withdraw; this computer is then signed out.</summary>
    [Fact]
    public async Task A_token_the_service_refuses_records_nothing_withdraws_nothing_and_signs_out()
    {
        _fixture.Server.AccountRequired = true;
        _fixture.Server.Tokens.Clear();
        using var vault = _fixture.Open();

        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Equal(ShareFailure.AccountRequired, outcome.Failure);
        Assert.Null(outcome.Link);
        Assert.Equal(HttpMethod.Post, Assert.Single(_fixture.Server.Requests).Method);
        Assert.Empty(_fixture.Server.Shares);
        Assert.Equal(0, ShareRecordsOnDisk());
        Assert.Empty(_fixture.AuditText());
        Assert.Null(new AccountStore(_fixture.Home).Read());
    }

    [Fact]
    public async Task A_refused_token_leaves_a_newer_sign_in_in_place()
    {
        _fixture.Server.AccountRequired = true;
        _fixture.Server.Tokens.Clear();
        var newer = new SignedInAccount(TestAccount.Id, TestAccount.Email, "kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA", TestAccount.IssuedAt);
        _fixture.Server.OnRequest = _ => new AccountStore(_fixture.Home).Save(newer);
        using var vault = _fixture.Open();

        await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.Equal(newer, new AccountStore(_fixture.Home).Read());
    }

    [Fact]
    public async Task A_signed_in_share_carries_the_token_to_the_default_endpoint_and_nowhere_else_on_disk()
    {
        _fixture.Server.AccountRequired = true;
        using var vault = _fixture.Open();

        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(TestAccount.Id, _fixture.Server.Shares[outcome.Info!.Id].Account);
        Assert.DoesNotContain(TestAccount.Token, _fixture.EverythingOnDisk(), StringComparison.Ordinal);
        Assert.DoesNotContain(TestAccount.Token, _fixture.AuditText(), StringComparison.Ordinal);
        Assert.DoesNotContain(TestAccount.Token, outcome.Link!, StringComparison.Ordinal);
    }

    /// <summary>The rules a front end checks its flags against are the ones a request is refused by.</summary>
    [Fact]
    public void The_front_end_checks_are_the_requests_rules()
    {
        Assert.True(ShareService.IsValidTtl(ShareService.MinimumTtl));
        Assert.False(ShareService.IsValidTtl(ShareService.MinimumTtl + TimeSpan.FromMilliseconds(500)));
        Assert.False(ShareService.IsValidTtl(ShareService.MaximumTtl + TimeSpan.FromSeconds(1)));
        Assert.True(ShareService.IsValidViews(ShareService.MaximumViews));
        Assert.False(ShareService.IsValidViews(0));
        Assert.True(ShareService.IsValidRecipient(null));
        Assert.False(ShareService.IsValidRecipient(new string('x', ShareService.MaximumRecipientLength + 1)));
        Assert.True(ShareService.IsValidPassphrase(new string('a', ShareService.MinimumPassphraseLength)));
        Assert.False(ShareService.IsValidPassphrase(new string('a', ShareService.MinimumPassphraseLength - 1)));
        Assert.Equal(
            "a link lasts from 5 minutes to 7 days",
            ShareService.Validate(ShareFixture.Request() with { Ttl = ShareService.MinimumTtl + TimeSpan.FromMilliseconds(500) }));
    }

    [Fact]
    public void The_transport_follows_no_redirect_and_keeps_no_cookie()
    {
        using var transport = ShareClient.CreateTransport(new InternetAccess(() => false));

        var sockets = Assert.IsType<SocketsHttpHandler>(Assert.IsAssignableFrom<DelegatingHandler>(transport).InnerHandler);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.False(sockets.UseCookies);
        Assert.Equal(DecompressionMethods.None, sockets.AutomaticDecompression);
        Assert.Equal(TimeSpan.FromSeconds(10), sockets.ConnectTimeout);
    }

    [Fact]
    public async Task Create_UploadsStoresAudits_InThatOrder()
    {
        List<string> order = [];
        _fixture.Server.OnRequest = request => order.Add($"{request.Method} {request.Uri.AbsolutePath}");
        _fixture.OnAudit = () => order.Add($"audit with {ShareRecordsOnDisk()} record(s) saved");

        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(views: 3, to: "sam@acme.dev"), CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(["POST /v1/share", "audit with 1 record(s) saved"], order);

        Assert.True(ShareLink.TryParse(outcome.Link!, out var id, out var key));
        Assert.StartsWith("https://share.keypaste.com/#", outcome.Link, StringComparison.Ordinal);
        Assert.Equal(id, outcome.Info!.Id);
        Assert.Equal("3 views · 24h", outcome.Info.Rule);
        Assert.Equal(_fixture.Server.Now.AddHours(24), outcome.Info.Expires);
        Assert.DoesNotContain(key, outcome.ToString(), StringComparison.Ordinal);

        var envelope = _fixture.Server.Shares[id].Envelope;
        Assert.True(ShareCrypto.TryOpen(envelope, key, ReadOnlySpan<char>.Empty, out var payload, out var error), error);
        Assert.Equal("STRIPE_SECRET_KEY", payload.Title);
        Assert.Equal(ShareFixture.StripeValue, Assert.Single(payload.Fields).Value);

        var audit = _fixture.AuditText();
        Assert.Contains("\"method\":\"share-created\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"decision\":\"granted\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"tool\":\"share\"", audit, StringComparison.Ordinal);
        Assert.Contains($"share {id}: 3 views, expires 2026-09-25T14:40:00Z, to sam@acme.dev", audit, StringComparison.Ordinal);
        Assert.Contains("env/acme-api/STRIPE_SECRET_KEY", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(key, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(ShareFixture.StripeValue, audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_OneOfTwoItemsOfOneName_SharesThatOneByItsUuidAndRefusesTheBareName()
    {
        using var vault = _fixture.Open();
        var uuid = vault.Find(ShareFixture.Stripe)!.Uuid;
        vault.AddEntry(new VaultEntry { GroupPath = ShareFixture.Stripe.GroupPath, Title = ShareFixture.Stripe.Title, Password = "the-other-one" });
        vault.Save();

        var pinned = ShareFixture.Request() with { Entry = ShareFixture.Stripe with { Uuid = uuid } };
        var outcome = await _fixture.Service().CreateAsync(vault, pinned, CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.True(ShareLink.TryParse(outcome.Link!, out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_fixture.Server.Shares[id].Envelope, key, ReadOnlySpan<char>.Empty, out var payload, out var error), error);
        Assert.Equal(ShareFixture.StripeValue, Assert.Single(payload.Fields).Value);

        var bare = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(bare.Ok);
        Assert.Contains("more than one item", bare.Message, StringComparison.Ordinal);
    }

    /// <summary>The fixture's Stripe item and a second of its name, saved, each addressed by its UUID.</summary>
    private static (EntryName First, EntryName Second) PlantPair(Vault vault)
    {
        var first = ShareFixture.Stripe with { Uuid = vault.Find(ShareFixture.Stripe)!.Uuid };
        vault.AddEntry(new VaultEntry { GroupPath = ShareFixture.Stripe.GroupPath, Title = ShareFixture.Stripe.Title, Password = "the-other-one" });
        vault.Save();

        var second = vault.ReadEntries().Single(entry => EntryName.Of(entry) == ShareFixture.Stripe && entry.Uuid != first.Uuid);
        return (first, ShareFixture.Stripe with { Uuid = second.Uuid });
    }

    private async Task<ShareOutcome> Share(Vault vault, EntryName item)
    {
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request() with { Entry = item }, CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Message);
        return outcome;
    }

    private string VaultKey => VaultIdentity.Of(_fixture.Home, _fixture.VaultPath).Key;

    /// <summary>Both share lines name the vault shared from, so a share counts as a use of its item in that vault alone, on the card and the last-used dot.</summary>
    [Fact]
    public async Task ShareLines_NameTheirVault_SoAShareIsAUseInThatVaultAlone()
    {
        using var vault = _fixture.Open();
        var created = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);
        Assert.True(created.Ok, created.Message);
        Assert.True((await _fixture.Service().RevokeAsync(vault, created.Info!.Id, CancellationToken.None)).Ok);

        var lines = AuditLines();
        Assert.Equal(["share-created", "share-revoked"], lines.Select(line => line.Method));
        Assert.All(lines, line => Assert.Equal(VaultKey, line.Vault));

        var otherKey = VaultIdentity.Of(_fixture.Home, Path.Combine(Path.GetDirectoryName(_fixture.VaultPath)!, "other.kdbx")).Key;
        var here = EntryActivity.Build(lines, VaultKey, ApproverActivity.None, [], _fixture.Clock.GetUtcNow());
        var elsewhere = EntryActivity.Build(lines, otherKey, ApproverActivity.None, [], _fixture.Clock.GetUtcNow());

        Assert.NotNull(here.Use(ShareFixture.Stripe).LastUsed);
        Assert.Equal("keypaste share", Assert.Single(here.Access(ShareFixture.Stripe).Clients).Client);
        Assert.Null(elsewhere.Use(ShareFixture.Stripe).LastUsed);
        Assert.Empty(elsewhere.Access(ShareFixture.Stripe).Clients);
    }

    private IReadOnlyList<AuditEntry> AuditLines()
    {
        Assert.True(AuditReader.TryRead(_fixture.AuditPath, out var entries, out var unreadable, out var error), error);
        Assert.Equal(0, unreadable);
        return entries;
    }

    [Fact]
    public async Task TwoItemsOfOneName_EachShareAndRevokeLineNamesItsOwnItem()
    {
        EntryName first, second;
        ShareOutcome firstShare, secondShare;
        string firstToken, secondToken;

        using (var vault = _fixture.Open())
        {
            (first, second) = PlantPair(vault);
            firstShare = await Share(vault, first);
            secondShare = await Share(vault, second);

            var store = new ShareStore(vault);
            Assert.True(store.TryGetRevokeToken(firstShare.Info!.Id, out firstToken!));
            Assert.True(store.TryGetRevokeToken(secondShare.Info!.Id, out secondToken!));
        }

        Assert.NotEqual(first.Uuid, second.Uuid);
        Assert.Equal(first.Uuid, firstShare.Info!.Item);
        Assert.Equal(second.Uuid, secondShare.Info!.Item);

        using (var reopened = _fixture.Open())
        {
            var recorded = new ShareStore(reopened).List().ToDictionary(info => info.Id, info => info.Item);
            Assert.Equal(first.Uuid, recorded[firstShare.Info.Id]);
            Assert.Equal(second.Uuid, recorded[secondShare.Info.Id]);

            // The other way round from sharing, from the records alone, so nothing can fall back on the order or the name.
            Assert.True((await _fixture.Service().RevokeAsync(reopened, secondShare.Info.Id, CancellationToken.None)).Ok);
            Assert.True((await _fixture.Service().RevokeAsync(reopened, firstShare.Info.Id, CancellationToken.None)).Ok);
        }

        var lines = AuditLines();
        Assert.Equal(
            [("share-created", first.Uuid), ("share-created", second.Uuid), ("share-revoked", second.Uuid), ("share-revoked", first.Uuid)],
            lines.Select(line => (line.Method, (string?)line.Item)));
        Assert.All(lines, line => Assert.Equal("env/acme-api/STRIPE_SECRET_KEY", line.Entry));

        var written = _fixture.AuditText();
        Assert.True(ShareLink.TryParse(firstShare.Link!, out _, out var firstKey));
        Assert.True(ShareLink.TryParse(secondShare.Link!, out _, out var secondKey));
        foreach (var secret in new[] { firstKey, secondKey, firstToken, secondToken, ShareFixture.StripeValue, "the-other-one" })
        {
            Assert.DoesNotContain(secret, written, StringComparison.Ordinal);
        }

        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(_fixture.AuditPath).Verdict);
    }

    [Fact]
    public async Task ALogMixingOlderShareLinesWithNewOnes_VerifiesAndOnlyTheNewOnesNameAnItem()
    {
        AuditRecord Older(AuditMethod method) => new()
        {
            Tool = "share",
            Client = new AuditClient(AuditActor.Person, "keypaste share", "0.9.0", null),
            Args = new AuditArgs { Entry = "env/acme-api/STRIPE_SECRET_KEY", Field = "password" },
            Decision = AuditDecision.Granted,
            Method = method,
            Reason = "share 0ld: 1 view, expires 2026-09-25T14:40:00Z, to anyone with the link",
        };

        void WriteOlder(AuditMethod method)
        {
            Assert.True(AuditLog.TryOpen(_fixture.AuditPath, _fixture.Clock, out var log, out var error), error);
            using (log)
            {
                Assert.True(log!.TryAppend(Older(method), out error), error);
            }
        }

        using var vault = _fixture.Open();
        var (first, second) = PlantPair(vault);

        WriteOlder(AuditMethod.ShareCreated);
        var firstBytes = File.ReadAllLines(_fixture.AuditPath)[0];
        var created = await Share(vault, first);
        WriteOlder(AuditMethod.ShareRevoked);
        Assert.True((await _fixture.Service().RevokeAsync(vault, created.Info!.Id, CancellationToken.None)).Ok);

        var report = AuditChainVerifier.Verify(_fixture.AuditPath);
        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(4, report.Records);
        Assert.Empty(report.Findings);
        Assert.Equal(firstBytes, File.ReadAllLines(_fixture.AuditPath)[0]);

        var lines = AuditLines();
        Assert.Equal(new string?[] { string.Empty, first.Uuid, string.Empty, first.Uuid }, lines.Select(line => (string?)line.Item));

        // A line naming the path alone is neither item's, so it never reaches the other of the pair.
        var activity = EntryActivity.Build(lines, VaultKey, ApproverActivity.None, [], _fixture.Clock.GetUtcNow());
        Assert.Equal("keypaste share", Assert.Single(activity.Access(first, byItem: true).Clients).Client);
        Assert.Empty(activity.Access(second, byItem: true).Clients);
    }

    [Fact]
    public async Task Revoke_OfARecordNamingNoItem_WritesALineNamingNone()
    {
        const string id = "Qm9vYmFyQm9vYmFyQm9vYg";
        var created = new DateTimeOffset(2026, 9, 24, 14, 40, 0, TimeSpan.Zero);

        using var vault = _fixture.Open();
        new ShareStore(vault).Add(new ShareInfo(id, "env/acme-api/STRIPE_SECRET_KEY", "password", null, created, created.AddDays(1), 1, false, "https://keypaste.com"), "t");
        vault.Save();

        var outcome = await _fixture.Service().RevokeAsync(vault, id, CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(string.Empty, Assert.Single(AuditLines()).Item);
    }

    [Fact]
    public async Task Create_Login_SharesTheNonEmptyLoginFields()
    {
        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(ShareFixture.Chase, "login", passphrase: "a long enough passphrase"), CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.True(ShareLink.TryParse(outcome.Link!, out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_fixture.Server.Shares[id].Envelope, key, "a long enough passphrase", out var payload, out _));
        Assert.Equal(["username", "password", "url"], payload.Fields.Select(f => f.Name));
        Assert.Contains("passphrase", _fixture.AuditText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_ServerRefusal_StoresNothing()
    {
        _fixture.Server.Answer = request => request.Method == HttpMethod.Post
            ? FakeShareServer.Json(HttpStatusCode.ServiceUnavailable, "{\"error\":\"sharing is not available\"}")
            : null;

        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Null(outcome.Link);
        Assert.Equal(ShareFailure.Unavailable, outcome.Failure);
        Assert.Equal("api.keypaste.com is not accepting shares right now", outcome.Message);
        Assert.Empty(new ShareStore(vault).List());
        Assert.Equal(0, ShareRecordsOnDisk());
        Assert.Equal(string.Empty, _fixture.AuditText());
    }

    [Fact]
    public async Task Create_SaveFailure_WithdrawsTheLink()
    {
        _fixture.Server.OnRequest = request =>
        {
            if (request.Method != HttpMethod.Post)
            {
                return;
            }

            using var other = _fixture.Open();
            other.AddEntry(new VaultEntry { Title = "written elsewhere meanwhile" });
            other.Save();
        };

        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Null(outcome.Link);
        Assert.Contains("the link was withdrawn", outcome.Message, StringComparison.Ordinal);
        Assert.Equal([HttpMethod.Post, HttpMethod.Delete], _fixture.Server.Requests.Select(r => r.Method));
        Assert.Empty(_fixture.Server.Shares);
        Assert.Empty(new ShareStore(vault).List());
        Assert.Equal(0, ShareRecordsOnDisk());
        Assert.Equal(string.Empty, _fixture.AuditText());
    }

    [Fact]
    public async Task Create_VaultLockedDuringUpload_WithdrawsTheLink()
    {
        using var vault = _fixture.Open();
        _fixture.Server.OnRequest = request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                vault.Dispose();
            }
        };

        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Contains("the link was withdrawn", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(_fixture.Server.Shares);
        Assert.Equal(0, ShareRecordsOnDisk());
    }

    [Fact]
    public async Task Create_AuditFailure_WithdrawsAndForgets()
    {
        _fixture.AuditBroken = true;

        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Null(outcome.Link);
        Assert.Equal("the audit log could not be written, so the link was withdrawn", outcome.Message);
        Assert.Equal([HttpMethod.Post, HttpMethod.Delete], _fixture.Server.Requests.Select(r => r.Method));
        Assert.Empty(_fixture.Server.Shares);
        Assert.Equal(0, ShareRecordsOnDisk());
    }

    /// <summary>A link that can't be withdrawn is never said to be, and keeps its record, which is what can still end it.</summary>
    [Fact]
    public async Task Create_AuditFailure_SaysALinkItCouldNotWithdrawStillOpens()
    {
        _fixture.AuditBroken = true;
        _fixture.OnAudit = () => _fixture.Server.Unreachable = true;

        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Null(outcome.Link);
        Assert.Equal("the audit log could not be written and the link could not be withdrawn (api.keypaste.com could not be reached), so it still opens; revoke it from your shared links", outcome.Message);
        Assert.Single(_fixture.Server.Shares);
        Assert.Equal(1, ShareRecordsOnDisk());
    }

    /// <summary>A link neither recorded nor withdrawn is said to stay open.</summary>
    [Fact]
    public async Task Create_SaveFailure_SaysALinkItCouldNotWithdrawStaysOpen()
    {
        using var vault = _fixture.Open();
        var service = new ShareService(new ShareClient(_fixture.Server, ShareEndpoint.Default) { Clock = _fixture.Clock }, _fixture.Clock, _fixture.Home, AuditActor.Person, () => null)
        {
            Save = _ =>
            {
                _fixture.Server.Unreachable = true;
                return "the vault is locked";
            },
        };

        var outcome = await service.CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Null(outcome.Link);
        Assert.Equal("the vault could not be saved (the vault is locked) and the link could not be withdrawn (api.keypaste.com could not be reached), so it stays open until it expires; nobody was given it", outcome.Message);
        Assert.Single(_fixture.Server.Shares);
    }

    [Fact]
    public async Task Create_ReservedEntry_IsRefused()
    {
        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(new EntryName(ReservedGroups.Tokens, "abc")), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Equal("keypaste's own records cannot be shared", outcome.Message);
        Assert.Empty(_fixture.Server.Requests);

        outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(new EntryName(".KEYPASTE/shares", "x")), CancellationToken.None);
        Assert.False(outcome.Ok);
        Assert.Empty(_fixture.Server.Requests);
    }

    [Fact]
    public async Task Create_ChangedOnDisk_IsRefused()
    {
        using var vault = _fixture.Open();
        using (var other = _fixture.Open())
        {
            other.AddEntry(new VaultEntry { Title = "written elsewhere" });
            other.Save();
        }

        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Contains("changed on disk", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(_fixture.Server.Requests);
    }

    [Theory]
    [InlineData("otp", 1, 24, null, "not a field")]
    [InlineData("password", 0, 24, null, "1 to 10")]
    [InlineData("password", 11, 24, null, "1 to 10")]
    [InlineData("password", 1, 0, null, "5 minutes to 7 days")]
    [InlineData("password", 1, 24 * 8, null, "5 minutes to 7 days")]
    [InlineData("password", 1, 24, "nineteen characters", "at least 20")]
    [InlineData("password", 1, 24, "café ✓ long enough, surely", "Latin")]
    public async Task Create_RefusesLimitsOutsideTheRules_BeforeAsking(string field, int views, int hours, string? passphrase, string expected)
    {
        using var vault = _fixture.Open();
        var request = ShareFixture.Request(field: field, views: views, passphrase: passphrase) with { Ttl = TimeSpan.FromHours(hours) };

        var outcome = await _fixture.Service().CreateAsync(vault, request, CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Contains(expected, outcome.Message, StringComparison.Ordinal);
        Assert.Empty(_fixture.Server.Requests);
    }

    [Fact]
    public async Task Create_AnEmptyField_IsRefused()
    {
        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(field: "notes"), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Contains("has no notes", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(_fixture.Server.Requests);
    }

    /// <summary>Each field of a login is sealed with its own item's placeholders filled in, and the audit line carries none of them.</summary>
    [Fact]
    public async Task Create_FillsInEachFieldsPlaceholders()
    {
        using var vault = _fixture.Open();
        var joint = PlantJoint(vault, "https://bank.example/{S:BRANCH}");

        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(joint, "login"), CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.True(ShareLink.TryParse(outcome.Link!, out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_fixture.Server.Shares[id].Envelope, key, ReadOnlySpan<char>.Empty, out var payload, out var error), error);
        Assert.Equal(
            [("username", "Joint-owner"), ("password", "pw-Joint-owner-" + _branch), ("url", "https://bank.example/" + _branch)],
            payload.Fields.Select(field => (field.Name, field.Value)));
        Assert.DoesNotContain(_branch, _fixture.AuditText(), StringComparison.Ordinal);
    }

    /// <summary>One field that cannot be filled in refuses the whole share before anything is sent, naming the field and the placeholder and no value.</summary>
    [Fact]
    public async Task Create_AFieldThatCannotBeFilledIn_RefusesTheWholeShare()
    {
        using var vault = _fixture.Open();
        var joint = PlantJoint(vault, "https://bank.example/{REF:A@I:0123}");

        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(joint, "login"), CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Equal(ShareFailure.Refused, outcome.Failure);
        Assert.Equal(
            "the url of 'Banking/Joint' holds the KeePass placeholder {REF:…}, which keypaste does not fill in",
            outcome.Message);
        Assert.Null(outcome.Link);
        Assert.Empty(_fixture.Server.Requests);
        Assert.Equal(0, ShareRecordsOnDisk());
        Assert.Equal(string.Empty, _fixture.AuditText());
    }

    [Fact]
    public async Task Create_OnAnotherEndpoint_RecordsIt()
    {
        using var vault = _fixture.Open();
        var outcome = await _fixture.Service(new Uri("https://share.example.org")).CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.StartsWith("https://share.example.org/#", outcome.Link, StringComparison.Ordinal);
        Assert.Equal("https://share.example.org", outcome.Info!.Endpoint);
        Assert.Equal("https://share.example.org/v1/share", _fixture.Server.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task Revoke_ForgetsAndAudits_OnTheEndpointItWasMadeOn()
    {
        using var vault = _fixture.Open();
        var created = await _fixture.Service(new Uri("https://share.example.org")).CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        var outcome = await _fixture.Service().RevokeAsync(vault, created.Info!.Id[..8], CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal($"https://share.example.org/v1/share/{created.Info.Id}", _fixture.Server.Requests[^1].Uri.ToString());
        Assert.Empty(_fixture.Server.Shares);
        Assert.Equal(0, ShareRecordsOnDisk());
        Assert.Contains($"share {created.Info.Id} revoked", _fixture.AuditText(), StringComparison.Ordinal);
        Assert.Contains("\"method\":\"share-revoked\"", _fixture.AuditText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoke_404_StillForgets()
    {
        using var vault = _fixture.Open();
        var created = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);
        _fixture.Server.OpenAll(created.Info!.Id);

        var outcome = await _fixture.Service().RevokeAsync(vault, created.Info.Id, CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(0, ShareRecordsOnDisk());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Revoke_WhileSharingIsSwitchedOff_KeepsTheRevokeToken(HttpStatusCode answer)
    {
        using var vault = _fixture.Open();
        var created = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);
        _fixture.Server.Answer = _ => FakeShareServer.Json(answer, "{\"error\":\"sharing is not available\"}");

        var outcome = await _fixture.Service().RevokeAsync(vault, created.Info!.Id, CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Equal(ShareFailure.Unavailable, outcome.Failure);
        Assert.Equal(1, ShareRecordsOnDisk());
        Assert.DoesNotContain("share-revoked", _fixture.AuditText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoke_NetworkFailure_Keeps()
    {
        using var vault = _fixture.Open();
        var created = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);
        _fixture.Server.Unreachable = true;

        var outcome = await _fixture.Service().RevokeAsync(vault, created.Info!.Id, CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Equal(ShareFailure.Network, outcome.Failure);
        Assert.Equal(1, ShareRecordsOnDisk());
        Assert.DoesNotContain("share-revoked", _fixture.AuditText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoke_UnknownOrAmbiguousPrefix_AsksNothing()
    {
        using var vault = _fixture.Open();

        var outcome = await _fixture.Service().RevokeAsync(vault, "nothing", CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Contains("no share starts with", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(_fixture.Server.Requests);
    }

    [Fact]
    public async Task List_Statuses()
    {
        using var vault = _fixture.Open();
        var service = _fixture.Service();
        var opened = await service.CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);
        var live = await service.CreateAsync(vault, ShareFixture.Request(views: 3), CancellationToken.None);
        var shortLived = await service.CreateAsync(vault, ShareFixture.Request() with { Ttl = TimeSpan.FromHours(1) }, CancellationToken.None);
        _fixture.Server.OpenAll(opened.Info!.Id);
        _fixture.Clock.Advance(TimeSpan.FromHours(2));
        _fixture.Server.Now = _fixture.Server.Now.AddHours(2);

        var online = await service.ListAsync(vault, online: true, CancellationToken.None);
        var byId = online.ToDictionary(row => row.Info.Id);

        Assert.Equal("gone", byId[opened.Info.Id].Status);
        Assert.Equal("3 views left", byId[live.Info!.Id].Status);
        Assert.Equal(3, byId[live.Info.Id].ViewsLeft);
        Assert.Equal("expired", byId[shortLived.Info!.Id].Status);

        var offline = await service.ListAsync(vault, online: false, CancellationToken.None);
        Assert.Equal("unknown", offline.Single(row => row.Info.Id == live.Info.Id).Status);
        Assert.Equal("expired", offline.Single(row => row.Info.Id == shortLived.Info.Id).Status);

        _fixture.Server.Unreachable = true;
        var unreachable = await service.ListAsync(vault, online: true, CancellationToken.None);
        Assert.Equal("unknown", unreachable.Single(row => row.Info.Id == live.Info.Id).Status);
    }

    [Fact]
    public async Task ForgetExpired_WithALineThatCannotBeWritten_KeepsTheRemovals_WritesTheOthers_AndSaysSo()
    {
        using var vault = _fixture.Open();
        var service = _fixture.Service();
        var first = await service.CreateAsync(vault, ShareFixture.Request() with { Ttl = TimeSpan.FromHours(1) }, CancellationToken.None);
        var second = await service.CreateAsync(vault, ShareFixture.Request() with { Ttl = TimeSpan.FromHours(1) }, CancellationToken.None);
        var kept = await service.CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);
        _fixture.Clock.Advance(TimeSpan.FromHours(2));
        var opens = 0;
        _fixture.OnAudit = () => _fixture.AuditBroken = ++opens == 1;

        var outcome = service.ForgetExpired(vault);

        Assert.Equal(2, outcome.Forgotten);
        Assert.Equal("forgot 2 expired links, but the audit log could not be written for 1 of them", outcome.Failure);
        Assert.Equal(kept.Info!.Id, Assert.Single(new ShareStore(vault).List()).Id);
        Assert.Single(AuditLines(), line => line.Method == "share-revoked");
        Assert.True(ShareLink.TryParse(first.Link!, out _, out var firstKey));
        Assert.True(ShareLink.TryParse(second.Link!, out _, out var secondKey));
        Assert.DoesNotContain(firstKey, _fixture.AuditText(), StringComparison.Ordinal);
        Assert.DoesNotContain(secondKey, _fixture.AuditText(), StringComparison.Ordinal);
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(_fixture.AuditPath).Verdict);
    }
}
