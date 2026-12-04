using Keypaste.Core.Account;
using Keypaste.Core.Sharing;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Who sent a share and who opened it, as keypaste's server attests both: every share carries its item's title; the link
/// holder learns the sender's address; a signed-in recipient's open carries the keypaste sign-in and nobody else's does; a
/// sign-in the server refuses opens nothing rather than opening without it; an item added from a share is tagged and says
/// who shared it; the sender reads each open from the receipt; and a server that says none of this breaks nothing.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShareIdentityTests : IDisposable
{
    private readonly ShareFixture _fixture = new();
    private readonly string _recipientHome = Directory.CreateTempSubdirectory("keypaste-share-recipient-").FullName;

    public void Dispose()
    {
        _fixture.Dispose();
        Directory.Delete(_recipientHome, recursive: true);
    }

    private AccountStore Recipient => new(_recipientHome);

    private ShareOpener Opener(bool signedIn)
    {
        if (signedIn)
        {
            Recipient.Save(new SignedInAccount("a1b2c3d4-0000-4000-8000-000000000001", "bob@example.com", _bobToken, TestAccount.IssuedAt));
            _fixture.Server.Accounts["a1b2c3d4-0000-4000-8000-000000000001"] = new FakeShareServer.Account("bob@example.com", TestAccount.IssuedAt);
            _fixture.Server.Tokens[_bobToken] = "a1b2c3d4-0000-4000-8000-000000000001";
        }

        return new ShareOpener(new ShareClient(_fixture.Server, ShareEndpoint.Default), Recipient);
    }

    private const string _bobToken = "kpa_ICEiIyQlJicoKSorLC0uLzAxMjM0NTY3ODk6Ozw9Pj8";

    private async Task<(string Link, ShareInfo Info)> ShareAsync(string field = "password", int views = 1)
    {
        using var vault = _fixture.Open();
        var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(ShareFixture.Chase, field, views), CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Message);
        return (outcome.Link!, outcome.Info!);
    }

    private static ShareAddress Address(string link)
    {
        Assert.True(ShareAddress.TryRead(link, out var address));
        return address;
    }

    private IEnumerable<FakeShareServer.Seen> Opens => _fixture.Server.Requests.Where(seen => seen.Method == HttpMethod.Post && seen.Uri.AbsolutePath.EndsWith("/open", StringComparison.Ordinal));

    [Theory]
    [InlineData("password")]
    [InlineData("username")]
    [InlineData("login")]
    [InlineData(ShareService.WholeItem)]
    public async Task Every_share_carries_its_items_title(string field)
    {
        var (link, _) = await ShareAsync(field);

        var opened = await Opener(signedIn: false).OpenAsync(Address(link), ReadOnlyMemory<char>.Empty, null, CancellationToken.None);

        Assert.Equal("Chase", opened.Payload!.Title);
    }

    [Fact]
    public async Task The_link_holder_learns_the_senders_address_only_once_a_view_is_spent()
    {
        var (link, _) = await ShareAsync();
        var opener = Opener(signedIn: false);

        var peek = await opener.PeekAsync(Address(link), CancellationToken.None);
        var opened = await opener.OpenAsync(Address(link), ReadOnlyMemory<char>.Empty, peek.OpensAs, CancellationToken.None);

        Assert.Null(peek.SharedBy);
        Assert.Equal(TestAccount.Email, opened.SharedBy);
    }

    [Fact]
    public async Task A_signed_in_recipients_open_carries_their_sign_in_and_the_receipt_names_them()
    {
        var (link, info) = await ShareAsync();
        var opener = Opener(signedIn: true);

        var peek = await opener.PeekAsync(Address(link), CancellationToken.None);
        var opened = await opener.OpenAsync(Address(link), ReadOnlyMemory<char>.Empty, peek.OpensAs, CancellationToken.None);

        Assert.Equal("bob@example.com", peek.OpensAs!.Email);
        Assert.Equal(ShareOpenEnd.Opened, opened.End);
        Assert.Contains($"Authorization: Bearer {_bobToken}", Assert.Single(Opens).Headers, StringComparison.Ordinal);
        Assert.DoesNotContain(_bobToken, opened.ToString(), StringComparison.Ordinal);

        using var vault = _fixture.Open();
        var receipt = await _fixture.Service().ReceiptAsync(vault, info, CancellationToken.None);
        Assert.Equal([new ShareOpenReceipt(_fixture.Server.Now, "bob@example.com")], receipt);
    }

    [Fact]
    public async Task A_recipient_who_is_not_signed_in_opens_without_a_token_and_the_receipt_says_so()
    {
        var (link, info) = await ShareAsync(views: 3);
        var opener = Opener(signedIn: false);

        var peek = await opener.PeekAsync(Address(link), CancellationToken.None);
        await opener.OpenAsync(Address(link), ReadOnlyMemory<char>.Empty, peek.OpensAs, CancellationToken.None);

        Assert.Null(peek.OpensAs);
        Assert.DoesNotContain("Authorization", Assert.Single(Opens).Headers, StringComparison.Ordinal);

        using var vault = _fixture.Open();
        Assert.Equal([new ShareOpenReceipt(_fixture.Server.Now, null)], await _fixture.Service().ReceiptAsync(vault, info, CancellationToken.None));
    }

    [Fact]
    public async Task An_open_sends_no_token_where_the_person_was_not_told_it_would()
    {
        var (link, _) = await ShareAsync();
        var opener = Opener(signedIn: true);

        await opener.OpenAsync(Address(link), ReadOnlyMemory<char>.Empty, opensAs: null, CancellationToken.None);

        Assert.DoesNotContain("Authorization", Assert.Single(Opens).Headers, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_link_made_elsewhere_never_receives_the_sign_in()
    {
        using var sender = _fixture.Open();
        var made = await _fixture.Service(new Uri("https://share.example.org")).CreateAsync(sender, ShareFixture.Request(ShareFixture.Chase), CancellationToken.None);
        Assert.True(made.Ok, made.Message);
        var opener = Opener(signedIn: true);
        var address = Address(made.Link!);

        var peek = await opener.PeekAsync(address, CancellationToken.None);
        await opener.OpenAsync(address, ReadOnlyMemory<char>.Empty, Recipient.Read(), CancellationToken.None);

        Assert.Null(peek.OpensAs);
        Assert.DoesNotContain(_bobToken, _fixture.Server.Transcript, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sign_in_the_server_refuses_opens_nothing_and_never_opens_without_it()
    {
        var (link, _) = await ShareAsync();
        var opener = Opener(signedIn: true);
        var peek = await opener.PeekAsync(Address(link), CancellationToken.None);
        _fixture.Server.Tokens.Remove(_bobToken);

        var opened = await opener.OpenAsync(Address(link), ReadOnlyMemory<char>.Empty, peek.OpensAs, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.SignInExpired, opened.End);
        Assert.Null(opened.Payload);
        Assert.Equal(ShareViewSpent.No, opened.Spent);
        Assert.EndsWith("no view was used", opened.Message, StringComparison.Ordinal);
        Assert.All(Opens, seen => Assert.Contains($"Bearer {_bobToken}", seen.Headers, StringComparison.Ordinal));
        Assert.Single(Opens);
        Assert.Empty(_fixture.Server.Opened);
        Assert.Null(Recipient.Read());
    }

    [Fact]
    public async Task A_server_from_before_identities_says_no_sender_and_keeps_no_receipt()
    {
        var (link, info) = await ShareAsync();
        _fixture.Server.BeforeIdentities = true;
        var opener = Opener(signedIn: true);

        var peek = await opener.PeekAsync(Address(link), CancellationToken.None);
        var opened = await opener.OpenAsync(Address(link), ReadOnlyMemory<char>.Empty, peek.OpensAs, CancellationToken.None);

        Assert.Null(peek.SharedBy);
        Assert.Equal(ShareOpenEnd.Opened, opened.End);
        Assert.Null(opened.SharedBy);
        using var vault = _fixture.Open();
        Assert.Null(await _fixture.Service().ReceiptAsync(vault, info, CancellationToken.None));
    }

    [Theory]
    [InlineData("\"shared_by\":42")]
    [InlineData("\"shared_by\":\"not an address\"")]
    [InlineData("\"shared_by\":\"alice@example.com\\u202E\"")]
    public async Task A_sender_that_does_not_read_as_an_address_is_not_shown(string member)
    {
        var (link, _) = await ShareAsync();
        var address = Address(link);
        var envelope = _fixture.Server.Shares[address.Id].Envelope;
        _fixture.Server.Answer = request => request.Method == HttpMethod.Post
            ? FakeShareServer.Json(System.Net.HttpStatusCode.OK, $"{{\"envelope\":{envelope},\"views_left\":0,{member}}}")
            : null;

        var opened = await Opener(signedIn: false).OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);

        Assert.Equal(ShareOpenEnd.Opened, opened.End);
        Assert.Null(opened.SharedBy);
    }

    [Fact]
    public async Task A_receipt_lists_every_open_oldest_first_and_an_address_it_cannot_read_refuses_it()
    {
        var (_, info) = await ShareAsync();
        var client = new ShareClient(_fixture.Server, ShareEndpoint.Default);
        _fixture.Server.Answer = _ => FakeShareServer.Json(System.Net.HttpStatusCode.OK, "{\"opened\":[{\"at\":\"2026-11-29T10:00:00Z\",\"by\":null},{\"at\":\"2026-11-28T09:00:00Z\",\"by\":\"bob@example.com\"}]}");

        var (opens, failure) = await client.ReceiptAsync(info.Id, "token", CancellationToken.None);

        Assert.Equal(ShareFailure.None, failure);
        Assert.Equal(
            [new ShareOpenReceipt(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero), "bob@example.com"), new ShareOpenReceipt(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero), null)],
            opens);

        _fixture.Server.Answer = _ => FakeShareServer.Json(System.Net.HttpStatusCode.OK, "{\"opened\":[{\"at\":\"2026-11-29T10:00:00Z\",\"by\":\"someone\"}]}");
        Assert.Equal(ShareFailure.Protocol, (await client.ReceiptAsync(info.Id, "token", CancellationToken.None)).Failure);

        _fixture.Server.Answer = _ => FakeShareServer.Json(System.Net.HttpStatusCode.NotFound, "{\"error\":\"not found\"}");
        Assert.Null((await client.ReceiptAsync(info.Id, "token", CancellationToken.None)).Opens);
    }

    [Fact]
    public async Task A_receipt_is_asked_for_with_the_revoke_token_and_outlives_the_last_view()
    {
        var (link, info) = await ShareAsync();
        await Opener(signedIn: false).OpenAsync(Address(link), ReadOnlyMemory<char>.Empty, null, CancellationToken.None);
        Assert.Empty(_fixture.Server.Shares);

        using var vault = _fixture.Open();
        Assert.Single((await _fixture.Service().ReceiptAsync(vault, info, CancellationToken.None))!);
        Assert.True(new ShareStore(vault).TryGetRevokeToken(info.Id, out var token));
        var asked = _fixture.Server.Requests.Last();
        Assert.EndsWith("/receipt", asked.Uri.AbsolutePath, StringComparison.Ordinal);
        Assert.Contains($"Bearer {token}", asked.Headers, StringComparison.Ordinal);
        Assert.DoesNotContain(TestAccount.Token, asked.Headers, StringComparison.Ordinal);
    }

    [Fact]
    public void An_item_added_from_a_share_is_tagged_and_its_notes_say_who_shared_it_and_when()
    {
        var payload = new SharePayload("Chase", [new ShareField("password", "p", Protected: true), new ShareField("notes", "PIN is on the card.  ")], new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        using var vault = _fixture.Open();

        var received = ShareReceipt.AddItem(vault, payload, ShareReceipt.FreeTitle(vault, payload.Title), "alice@example.com");

        Assert.Equal("Chase", received.Name.Title);
        Assert.Equal([ShareReceipt.SharedTag], vault.Tags(received.Name));
        Assert.Equal("PIN is on the card.\n\nShared by alice@example.com on 29 Nov 2026", vault.Find(received.Name)!.Notes);
    }

    [Fact]
    public void An_item_from_an_unknown_sender_says_only_when_it_was_shared()
    {
        var payload = new SharePayload("Wi-Fi", [new ShareField("password", "p", Protected: true)], new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        using var vault = _fixture.Open();

        var received = ShareReceipt.AddItem(vault, payload, "Wi-Fi", sharedBy: null);

        Assert.Equal([ShareReceipt.SharedTag], vault.Tags(received.Name));
        Assert.Equal("Shared on 29 Nov 2026", vault.Find(received.Name)!.Notes);
    }
}
