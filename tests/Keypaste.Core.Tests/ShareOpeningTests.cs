using Keypaste.Core.Online;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A share made as the whole item or picked fields opens in keypaste, never in a browser: the link is read in either of its
/// two forms, one view is spent per open, a passphrase is checked once the envelope is in hand and a mistyped one tried
/// again from it without another view, and what it held becomes a new item or one field of an item, the old value kept in
/// history.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShareOpeningTests : IDisposable
{
    private readonly ShareFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private ShareOpener Opener => new(new ShareClient(_fixture.Server, ShareEndpoint.Default));

    /// <summary>Chase with a custom field, a TOTP seed and a KeePassXC field, the last two of which a share leaves behind.</summary>
    private void PlantCustomFields()
    {
        using var vault = _fixture.Open();
        Assert.True(vault.SetFields(ShareFixture.Chase, [new FieldWrite("Recovery codes", "1111 2222", Type: FieldType.Secret), new FieldWrite("Branch", "Main St", Type: FieldType.Text)]));
        vault.Save();
        vault.SetTotp(ShareFixture.Chase, "JBSWY3DPEHPK3PXP");
        vault.Save();
    }

    private async Task<string> ShareAsync(string field, string? passphrase = null, int views = 1)
    {
        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(ShareFixture.Chase, field, views, passphrase), CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Message);
        return outcome.Link!;
    }

    [Fact]
    public async Task The_whole_item_carries_every_field_with_its_type_but_no_one_time_code()
    {
        PlantCustomFields();
        var link = await ShareAsync(ShareService.WholeItem);
        Assert.True(ShareAddress.TryRead(link, out var address));

        var opened = await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.Opened, opened.End);
        Assert.Equal("Chase", opened.Payload!.Title);
        Assert.Equal(
            ["username", "password", "url", "Recovery codes", "Branch"],
            opened.Payload.Fields.Select(field => field.Name));
        Assert.Equal(
            [FieldType.Text, FieldType.Secret, FieldType.Url, FieldType.Secret, FieldType.Secret],
            opened.Payload.Fields.Select(field => field.Type));
        Assert.DoesNotContain(opened.Payload.Fields, field => field.Name == "otp");
        Assert.Equal(0, opened.ViewsLeft);
        Assert.Contains("item", _fixture.AuditText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Picked_fields_carry_only_those()
    {
        PlantCustomFields();
        var link = await ShareAsync(ShareService.Pick(["username", "Recovery codes"]));
        Assert.True(ShareAddress.TryRead(link, out var address));

        var opened = await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);

        Assert.Equal(["username", "Recovery codes"], opened.Payload!.Fields.Select(field => field.Name));
        using var vault = _fixture.Open();
        Assert.Equal("username, Recovery codes", Assert.Single(new ShareStore(vault).List()).Field);
    }

    [Fact]
    public void A_pick_of_a_field_keypaste_leaves_to_KeePassXC_is_refused()
    {
        Assert.NotNull(ShareService.Validate(ShareFixture.Request(ShareFixture.Chase, ShareService.Pick(["username", "otp"]))));
        Assert.NotNull(ShareService.Validate(ShareFixture.Request(ShareFixture.Chase, ShareService.Pick(["username", "username"]))));
        Assert.Null(ShareService.Validate(ShareFixture.Request(ShareFixture.Chase, ShareService.Pick(["username", "Recovery codes"]))));
    }

    [Fact]
    public async Task The_page_hands_keypaste_the_link_percent_encoded_and_it_opens_the_same()
    {
        var link = await ShareAsync("password");
        var handed = "keypaste://share?link=" + Uri.EscapeDataString(link);

        Assert.True(HandedLink.TryParse(handed, out var parsed));
        Assert.Equal(HandedLinkKind.Share, parsed.Kind);
        Assert.Equal(link, parsed.Secret);
        Assert.DoesNotContain(parsed.Secret, parsed.ToString(), StringComparison.Ordinal);
        Assert.True(ShareAddress.TryRead(handed, out var address));
        Assert.False(address.IsElsewhere);

        var opened = await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);
        Assert.Equal(ShareFixture.ChasePassword, Assert.Single(opened.Payload!.Fields).Value);
    }

    [Fact]
    public async Task A_wrong_passphrase_after_the_open_is_tried_again_from_the_envelope_held_without_a_second_view()
    {
        var link = await ShareAsync("password", passphrase: "correct horse battery staple now", views: 2);
        Assert.True(ShareAddress.TryRead(link, out var address));
        var id = address.Id;

        Assert.Equal(ShareOpenEnd.Opened, (await Opener.PeekAsync(address, CancellationToken.None)).End);
        var needs = await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);
        Assert.Equal(ShareOpenEnd.NeedsPassphrase, needs.End);
        Assert.Equal(ShareViewSpent.Yes, needs.Spent);
        Assert.Equal(1, needs.ViewsLeft);
        Assert.Equal(1, _fixture.Server.Opened[id]);

        var wrong = ShareOpener.Unseal(needs.Held!, "wrong horse battery staple now");
        Assert.Equal(ShareOpenEnd.WrongPassphrase, wrong.End);
        Assert.Equal(ShareOpener.WrongPassphraseMessage, wrong.Message);
        Assert.Null(wrong.Payload);

        var opened = ShareOpener.Unseal(wrong.Held!, "correct horse battery staple now");
        Assert.Equal(ShareOpenEnd.Opened, opened.End);
        Assert.Equal(ShareFixture.ChasePassword, Assert.Single(opened.Payload!.Fields).Value);
        Assert.Equal(1, opened.ViewsLeft);
        Assert.Equal(1, _fixture.Server.Opened[id]);
        Assert.DoesNotContain("correct horse", needs.ToString() + needs.Held!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(address.Key, needs.Held!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_passphrase_given_with_the_open_decrypts_it_in_one_view()
    {
        var link = await ShareAsync("password", passphrase: "correct horse battery staple now");
        Assert.True(ShareAddress.TryRead(link, out var address));

        var opened = await Opener.OpenAsync(address, "correct horse battery staple now".ToCharArray(), null, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.Opened, opened.End);
        Assert.Equal(0, opened.ViewsLeft);
        Assert.Null(opened.Held);
        Assert.Equal(1, _fixture.Server.Opened[address.Id]);
    }

    [Fact]
    public async Task A_link_this_app_makes_is_marked_so_its_free_check_carries_no_sender_and_no_passphrase_check()
    {
        var link = await ShareAsync("password", passphrase: "correct horse battery staple now");
        Assert.True(ShareAddress.TryRead(link, out var address));
        Assert.True(_fixture.Server.Shares[address.Id].ChecksAfterOpen);
        Assert.Contains("x-keypaste-share-check: after-open", _fixture.Server.Requests[0].Headers, StringComparison.OrdinalIgnoreCase);

        await Opener.PeekAsync(address, CancellationToken.None);
        await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);

        Assert.NotEmpty(_fixture.Server.StatusAnswers);
        foreach (var status in _fixture.Server.StatusAnswers)
        {
            foreach (var withheld in new[] { "shared_by", "kdf", "check_iv", "check" })
            {
                Assert.DoesNotContain($"\"{withheld}\"", status, StringComparison.Ordinal);
            }
        }

        var open = Assert.Single(_fixture.Server.Requests, seen => seen.Uri.AbsolutePath.EndsWith("/open", StringComparison.Ordinal));
        Assert.Contains("x-keypaste-share-check: after-open", open.Headers, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A link 1.0.0 made, from the cross-language vector, whose free check still carries its check: a wrong passphrase spends no view, and the right one opens it.</summary>
    [Fact]
    public async Task A_link_made_by_1_0_0_still_opens_and_is_checked_before_its_view_is_spent()
    {
        var path = Path.Combine(VendoredWordList.RepoRoot(), "tests", "vectors", "share-vector.json");
        using var vector = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var sample = vector.RootElement.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "passphrase");
        Assert.Equal(1, sample.GetProperty("payload_version").GetInt32());
        const string id = "AAAAAAAAAAAAAAAAAAAAAA";
        _fixture.Server.Shares[id] = new FakeShareServer.Share(sample.GetProperty("envelope").GetString()!, 1, _fixture.Server.Now.AddHours(1), FakeShareServer.Sha256("t"));
        Assert.True(ShareAddress.TryRead($"https://share.keypaste.com/#{id}.{sample.GetProperty("key").GetString()}", out var address));

        Assert.Equal(ShareOpenEnd.NeedsPassphrase, (await Opener.PeekAsync(address, CancellationToken.None)).End);
        Assert.Contains("\"check\"", Assert.Single(_fixture.Server.StatusAnswers), StringComparison.Ordinal);

        var needs = await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);
        Assert.Equal(ShareOpenEnd.NeedsPassphrase, needs.End);
        Assert.Equal(ShareViewSpent.No, needs.Spent);
        Assert.Null(needs.Held);
        var wrong = await Opener.OpenAsync(address, "not the passphrase".ToCharArray(), null, CancellationToken.None);
        Assert.Equal(ShareOpenEnd.WrongPassphrase, wrong.End);
        var truncated = new ShareAddress(address.Endpoint, address.Id, address.Key[..^2] + (address.Key[^2] == 'A' ? "BA" : "AA"));
        Assert.Equal(ShareOpenEnd.WrongPassphrase, (await Opener.OpenAsync(truncated, sample.GetProperty("passphrase").GetString().AsMemory(), null, CancellationToken.None)).End);
        Assert.False(_fixture.Server.Opened.ContainsKey(id));

        var opened = await Opener.OpenAsync(address, sample.GetProperty("passphrase").GetString().AsMemory(), null, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.Opened, opened.End);
        Assert.Equal(sample.GetProperty("payload").GetProperty("title").GetString(), opened.Payload!.Title);
        Assert.Equal(1, _fixture.Server.Opened[id]);
    }

    [Fact]
    public async Task A_link_opened_as_many_times_as_it_allows_is_gone()
    {
        var link = await ShareAsync("password");
        Assert.True(ShareAddress.TryRead(link, out var address));

        Assert.Equal(ShareOpenEnd.Opened, (await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None)).End);
        var again = await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.Gone, again.End);
        Assert.Equal(ShareClient.GoneMessage, again.Message);
    }

    [Fact]
    public async Task A_peek_says_how_often_and_until_when_it_opens_and_spends_nothing()
    {
        var link = await ShareAsync("password", views: 3);
        Assert.True(ShareAddress.TryRead(link, out var address));

        var peek = await Opener.PeekAsync(address, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.Opened, peek.End);
        Assert.Equal(3, peek.ViewsLeft);
        Assert.Equal(_fixture.Server.Shares[address.Id].ExpiresAt, peek.ExpiresAt);
        Assert.Equal(ShareViewSpent.No, peek.Spent);
        Assert.False(_fixture.Server.Opened.ContainsKey(address.Id));
    }

    [Fact]
    public async Task An_envelope_that_will_not_decrypt_once_opened_says_its_view_was_used()
    {
        var link = await ShareAsync("password");
        Assert.True(ShareAddress.TryRead(link, out var address));
        var held = _fixture.Server.Shares[address.Id];
        var envelope = System.Text.Json.Nodes.JsonNode.Parse(held.Envelope)!.AsObject();
        var ct = envelope["ct"]!.GetValue<string>();
        envelope["ct"] = (ct[0] == 'A' ? "B" : "A") + ct[1..];
        _fixture.Server.Shares[address.Id] = held with { Envelope = envelope.ToJsonString() };

        var opened = await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.Failed, opened.End);
        Assert.Equal(ShareViewSpent.Yes, opened.Spent);
        Assert.EndsWith("opening it used its last view, so the link won't open again", opened.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_connection_lost_while_opening_says_its_view_may_have_been_used()
    {
        var link = await ShareAsync("password");
        Assert.True(ShareAddress.TryRead(link, out var address));
        _fixture.Server.OnRequest = seen =>
        {
            if (seen.Method == HttpMethod.Post && seen.Uri.AbsolutePath.EndsWith("/open", StringComparison.Ordinal))
            {
                throw new HttpRequestException("connection reset");
            }
        };

        var opened = await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.Failed, opened.End);
        Assert.Equal(ShareViewSpent.Maybe, opened.Spent);
        Assert.Contains("one of its views may have been used", opened.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_service_unreachable_before_opening_says_no_view_was_used()
    {
        var link = await ShareAsync("password");
        Assert.True(ShareAddress.TryRead(link, out var address));
        _fixture.Server.Unreachable = true;

        var opened = await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.Failed, opened.End);
        Assert.Equal(ShareViewSpent.No, opened.Spent);
        Assert.EndsWith("; no view was used", opened.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://share.keypaste.com/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA", "https://api.keypaste.com/", false)]
    [InlineData("https://keypaste.com/s/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA", "https://api.keypaste.com/", false)]
    [InlineData("https://share.example.org/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA", "https://share.example.org/", true)]
    [InlineData("http://localhost:8787/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA", "http://localhost:8787/", true)]
    public void A_link_is_fetched_from_keypastes_service_or_the_host_it_names(string link, string endpoint, bool elsewhere)
    {
        Assert.True(ShareAddress.TryRead(link, out var address));
        Assert.Equal(new Uri(endpoint), address.Endpoint);
        Assert.Equal(elsewhere, address.IsElsewhere);
    }

    [Theory]
    [InlineData("http://share.example.org/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA")]
    [InlineData("https://user@share.keypaste.com/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA")]
    [InlineData("https://share.keypaste.com/#AAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("keypaste://share/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA")]
    [InlineData("keypaste://share?link=javascript%3Aalert(1)%23AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA")]
    [InlineData("keypaste://share?link=https%3A%2F%2Fshare.keypaste.com%2F%23AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA&more=1")]
    public void What_is_not_a_share_link_is_refused(string link) => Assert.False(ShareAddress.TryRead(link, out _));

    [Fact]
    public async Task Add_to_vault_makes_a_new_item_at_the_top_level_with_a_free_title()
    {
        PlantCustomFields();
        var link = await ShareAsync(ShareService.WholeItem);
        Assert.True(ShareAddress.TryRead(link, out var address));
        var payload = (await Opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None)).Payload!;

        using var vault = _fixture.Open();
        vault.AddEntry(new VaultEntry { Title = "Chase" });
        var title = ShareReceipt.FreeTitle(vault, payload.Title);
        var received = ShareReceipt.AddItem(vault, payload, title, sharedBy: null);

        Assert.Equal("Chase (2)", received.Name.Title);
        Assert.Empty(received.Skipped);
        var made = vault.Find(received.Name)!;
        Assert.Equal(("sam@acme.dev", ShareFixture.ChasePassword, "https://chase.com/"), (made.Username, made.Password, made.Url));
        Assert.Equal("1111 2222", vault.ReadField(received.Name, "Recovery codes"));
        Assert.True(vault.Fields(received.Name)!.Single(field => field.Name == "Recovery codes").IsProtected);
        // The sender's Text is looser than what keypaste guesses for Branch here, so it arrives as a Secret until confirmed.
        Assert.True(vault.Fields(received.Name)!.Single(field => field.Name == "Branch").IsProtected);
    }

    [Fact]
    public void Add_to_an_items_field_replaces_it_and_keeps_the_old_value_in_history()
    {
        using var vault = _fixture.Open();
        var field = new ShareField("password", "new-from-the-share", FieldType.Secret);

        Assert.True(ShareReceipt.Replaces(vault, ShareFixture.Chase, field));
        Assert.True(ShareReceipt.AddToField(vault, ShareFixture.Chase, field));
        Assert.Equal("new-from-the-share", vault.Find(ShareFixture.Chase)!.Password);

        Assert.True(vault.RestoreRevision(ShareFixture.Chase, 0));
        Assert.Equal(ShareFixture.ChasePassword, vault.Find(ShareFixture.Chase)!.Password);

        Assert.False(ShareReceipt.Replaces(vault, ShareFixture.Chase, new ShareField("API_KEY", "k", FieldType.Secret)));
        Assert.True(ShareReceipt.AddToField(vault, ShareFixture.Chase, new ShareField("API_KEY", "k", FieldType.Secret)));
        Assert.Equal("k", vault.ReadField(ShareFixture.Chase, "API_KEY"));
    }

    [Fact]
    public async Task A_payload_too_large_says_what_holds_a_link_and_how_large_it_is()
    {
        using var vault = _fixture.Open();
        vault.UpdateEntry(ShareFixture.Chase, vault.Find(ShareFixture.Chase)! with { Notes = new string('n', ShareCrypto.MaximumPlaintextBytes) });
        vault.Save();

        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(ShareFixture.Chase, ShareService.WholeItem), CancellationToken.None);

        Assert.Equal(ShareFailure.TooLarge, outcome.Failure);
        Assert.StartsWith("'Banking/Chase' is too large to share: a link holds 16 KB and this is 16.", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(_fixture.Server.Shares);
    }
}
