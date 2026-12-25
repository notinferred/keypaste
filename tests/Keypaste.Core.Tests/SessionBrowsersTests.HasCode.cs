using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Whether a page's logins have a one-time code, asked with no click of the person's: right for every place a code is kept, false only
/// when certain, with nothing recorded or counted as use, and answered a limited number of times per pairing (THREATS.md T-59).
/// </summary>
public sealed partial class SessionBrowsersTests
{
    private const string _shop = "https://shop.example/verify";

    [Theory]
    [InlineData("otp", _base32Secret, FieldType.Secret, true)]
    [InlineData("otp", "not a seed", FieldType.Secret, true)]
    [InlineData("TOTP Seed", _base32Secret, FieldType.Secret, true)]
    [InlineData("TOTP Settings", "30;6", FieldType.Secret, true)]
    [InlineData("TimeOtp-Secret", "12345678901234567890", FieldType.Secret, true)]
    [InlineData("TimeOtp-Secret-Hex", "31323334353637383930", FieldType.Secret, true)]
    [InlineData("TimeOtp-Secret-Base32", _base32Secret, FieldType.Secret, true)]
    [InlineData("TimeOtp-Secret-Base64", "MTIzNDU2Nzg5MDEyMzQ1Njc4OTA=", FieldType.Secret, true)]
    [InlineData("Site code", _base32Secret, FieldType.OneTimeCode, true)]
    [InlineData("Site code", "", FieldType.OneTimeCode, false)]
    [InlineData("Site code", _base32Secret, FieldType.Secret, false)]
    [InlineData("otp", "", FieldType.Secret, false)]
    public async Task Whether_a_page_has_a_code_is_right_for_every_place_one_is_kept_and_agrees_with_its_list(string field, string value, FieldType type, bool has)
    {
        var shop = AddLogin("web", "Shop", "dana", "pw", "https://shop.example");
        var name = _vault.EntryNameOf(shop.ToUpperInvariant())!;
        var write = new FieldWrite(field, value, true, type);

        if (type == FieldType.OneTimeCode)
        {
            _vault.SetFields(name, [write]);
        }
        else
        {
            _vault.SetFieldsUnchecked(name, [write]);
        }

        _vault.Save();
        AddLogin("web", "Shop plain", "sam", "pw", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var asked = await link.HasCodeAsync(HasCode(_shop), Token);
        var elsewhere = await link.HasCodeAsync(HasCode("https://other.example/"), Token);
        var listed = await link.ListAsync(List(_shop), Token);

        Assert.Equal(new BrowserHasCodeReply(BrowserOutcome.Done, string.Empty) { HasCode = has }, asked);
        Assert.Equal(has, listed!.Names.Any(login => login.HasCode));
        Assert.False(elsewhere!.HasCode);
    }

    [Fact]
    public async Task Asking_whether_a_page_has_a_code_writes_no_line_shows_no_card_and_is_no_use_of_the_pairing()
    {
        AddShopCode();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Text();
        var used = Assert.Single(owner.Browsers.List()).LastUsed;
        _fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.True((await link.HasCodeAsync(HasCode(_shop), Token))!.HasCode);
        Assert.False((await link.HasCodeAsync(HasCode("https://other.example/"), Token))!.HasCode);

        Assert.Equal(before, _log.Text());
        Assert.Equal(used, Assert.Single(owner.Browsers.List()).LastUsed);
        Assert.Empty(_fixture.Channel.FramePrompts);
        Assert.Single(_fixture.Channel.PairingPrompts);
        Assert.Null(_shownLogin);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task While_a_vault_is_locked_only_a_code_that_was_found_is_told(bool has)
    {
        AddShopCode(has);
        await using var owner = Owner.Start(this, locked: () => ["Old"]);
        await using var link = await PairedLinkAsync(owner);

        var asked = await link.HasCodeAsync(HasCode(_shop), Token);

        Assert.Equal(BrowserOutcome.Done, asked!.Outcome);
        Assert.Equal(has ? true : null, asked.HasCode);
    }

    [Fact]
    public async Task Every_unlocked_vault_is_looked_in_and_one_that_cannot_be_leaves_the_answer_open()
    {
        AddShopCode(has: false);
        using var other = new SecondVault(this, "acme");
        other.AddLogin("Shop", "dana@acme", "pw", "https://shop.example");
        await using var owner = Owner.Start(this, () => [new PairingVault(_vault, edit => Write(_lifetime, edit)), other.Pairing]);
        await using var link = await PairedLinkAsync(owner);

        Assert.Null((await link.HasCodeAsync(HasCode(_shop), Token))!.HasCode);

        other.Serve(owner);
        Assert.False((await link.HasCodeAsync(HasCode(_shop), Token))!.HasCode);

        ForeignEdit.InFile(other.Path_, _master, database => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == "Shop").Strings.Set("otp", new KeePassLib.Security.ProtectedString(true, _base32Secret)));
        Assert.Null((await link.HasCodeAsync(HasCode(_shop), Token).AsTask().WaitAsync(_wait, Token))!.HasCode);

        other.Reload();
        Assert.True((await link.HasCodeAsync(HasCode(_shop), Token))!.HasCode);
    }

    [Fact]
    public async Task A_vault_not_looked_in_that_locks_while_the_question_is_answered_leaves_the_answer_open()
    {
        AddShopCode(has: false);
        using var other = new SecondVault(this, "acme");
        var asking = false;
        var isLocked = false;
        await using var owner = Owner.Start(
            this,
            () => isLocked ? [new PairingVault(_vault, edit => Write(_lifetime, edit))] : [new PairingVault(_vault, edit => Write(_lifetime, edit)), other.Pairing],
            locked: () =>
            {
                IReadOnlyList<string> names = isLocked ? ["acme"] : [];
                isLocked |= asking;
                return names;
            });
        await using var link = await PairedLinkAsync(owner);
        asking = true;

        var asked = await link.HasCodeAsync(HasCode(_shop), Token);

        Assert.Equal(new BrowserHasCodeReply(BrowserOutcome.Done, string.Empty), asked);
    }

    /// <summary>As when its idle time ended and its lock has not run yet: it is still served, and in neither list.</summary>
    [Fact]
    public async Task A_served_vault_that_cannot_be_read_leaves_the_answer_open_though_it_is_listed_as_neither_open_nor_locked()
    {
        AddShopCode(has: false);
        using var other = new SecondVault(this, "acme");
        await using var owner = Owner.Start(this, () => [new PairingVault(_vault, edit => Write(_lifetime, edit))]);
        other.Serve(owner);
        await using var link = await PairedLinkAsync(owner);
        ForeignEdit.InFile(other.Path_, _master, database => database.RootGroup.Notes = "changed elsewhere");

        var asked = await link.HasCodeAsync(HasCode(_shop), Token).AsTask().WaitAsync(_wait, Token);

        Assert.Equal(new BrowserHasCodeReply(BrowserOutcome.Done, string.Empty), asked);
    }

    [Fact]
    public async Task A_vault_another_program_changed_is_not_waited_for_and_leaves_the_answer_open()
    {
        AddShopCode(has: false);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        ForeignEdit.InFile(VaultPath, _master, database => database.RootGroup.Notes = "changed elsewhere");

        var asked = await link.HasCodeAsync(HasCode(_shop), Token).AsTask().WaitAsync(_wait, Token);

        Assert.Equal(new BrowserHasCodeReply(BrowserOutcome.Done, string.Empty), asked);
        Assert.Empty(owner.Line.WaitingForReload);
    }

    [Fact]
    public async Task A_login_its_page_s_list_never_offers_does_not_say_that_the_page_has_a_code()
    {
        AddShopCode();
        EditElsewhere(database => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == "Shop").CustomData.Set("BrowserHideEntry", "true"));
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        Assert.False((await link.HasCodeAsync(HasCode(_shop), Token))!.HasCode);
        Assert.Empty((await link.ListAsync(List(_shop), Token))!.Names);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("file:///etc/hosts")]
    public async Task An_address_that_is_no_web_page_is_refused_and_answers_nothing(string url)
    {
        AddShopCode();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var asked = await link.HasCodeAsync(HasCode(url), Token);

        Assert.Equal(BrowserOutcome.Refused, asked!.Outcome);
        Assert.Null(asked.HasCode);
    }

    [Fact]
    public async Task Only_the_pairing_a_connection_proved_is_answered_and_not_once_it_is_removed_or_the_vault_locks()
    {
        AddShopCode();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await using var unproved = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);

        var byUnproved = await unproved.HasCodeAsync(HasCode(_shop), Token);
        var byAnother = await link.HasCodeAsync(HasCode(_shop) with { Pairing = "someone else's" }, Token);
        var byAnotherKey = await link.HasCodeAsync(HasCode(_shop) with { IdentificationKey = Convert.ToBase64String(new byte[32]) }, Token);

        Assert.Equal([BrowserOutcome.NotPaired, BrowserOutcome.NotPaired, BrowserOutcome.NotPaired], new[] { byUnproved, byAnother, byAnotherKey }.Select(reply => reply!.Outcome));
        Assert.All(new[] { byUnproved, byAnother, byAnotherKey }, reply => Assert.Null(reply!.HasCode));

        owner.Browsers.Remove("laptop");
        var removed = await link.HasCodeAsync(HasCode(_shop), Token);
        _lifetime.End();
        var locked = await link.HasCodeAsync(HasCode(_shop), Token);

        Assert.Equal(BrowserOutcome.NotPaired, removed!.Outcome);
        Assert.NotEqual(BrowserOutcome.Done, locked?.Outcome);
        Assert.Null(locked?.HasCode);
    }

    /// <summary>Past the limit the answer is the one a locked vault gives, whether or not the site has a code, and only time gives more.</summary>
    [Fact]
    public async Task A_pairing_that_asked_too_often_gets_cannot_say_until_the_window_passes_whatever_it_reconnects_checks_or_locks()
    {
        AddShopCode();
        IReadOnlyList<string> locked = [];
        await using var owner = Owner.Start(this, locked: () => locked);
        await using var link = await PairedLinkAsync(owner);

        for (var i = 0; i < OwnerPairings.HasCodePerPairing; i++)
        {
            Assert.NotNull((await link.HasCodeAsync(HasCode(i % 2 == 0 ? _shop : "https://other.example/"), Token))!.HasCode);
        }

        var over = await link.HasCodeAsync(HasCode(_shop), Token);
        var overWithNone = await link.HasCodeAsync(HasCode("https://other.example/"), Token);

        await using var reconnected = await CheckedLinkAsync(owner);
        var afterReconnecting = await reconnected.HasCodeAsync(HasCode(_shop), Token);
        Assert.Equal(BrowserOutcome.Done, (await link.CheckAsync(Check("laptop", _key), Token))?.Outcome);
        var afterChecking = await link.HasCodeAsync(HasCode(_shop), Token);

        // A lock ends an unlock's browsers and the next unlock starts new ones over the same pairings, as the app's does.
        _lifetime.End();
        using var unlockedAgain = new SessionLifetime("session-two");
        var browsers = new SessionBrowsers(VaultIdentity.Of(_directory, VaultPath), unlockedAgain, _fixture.Gate, lifetime => lifetime.IsLive ? _vault : null, Write, () => _log.Log, owner.Pairings, _fixture.Clock, null, null);
        Task<BrowserHasCodeReply> AskAsync(string url) => browsers.HasCodeAsync(HasCode(url), BrowserIdentity.ChromeWebStore, "again", Token).AsTask();
        var afterUnlocking = await AskAsync(_shop);

        _fixture.Clock.Advance(OwnerPairings.ProposalWindow - TimeSpan.FromSeconds(1));
        var justBefore = await AskAsync(_shop);
        _fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var after = await AskAsync(_shop);
        locked = ["Old"];
        var cannotSay = await AskAsync("https://other.example/");

        Assert.Null(cannotSay.HasCode);
        Assert.All(
            new[] { over, overWithNone, afterReconnecting, afterChecking, afterUnlocking, justBefore },
            reply => Assert.Equal(ApproverProtocol.Encode(cannotSay), ApproverProtocol.Encode(reply!)));
        Assert.True(after.HasCode);
    }

    private void AddShopCode(bool has = true)
    {
        var shop = AddLogin("web", "Shop", "dana", "pw", "https://shop.example");

        if (has)
        {
            _vault.SetFields(_vault.EntryNameOf(shop.ToUpperInvariant())!, [new FieldWrite("Site code", _base32Secret, true, FieldType.OneTimeCode)]);
            _vault.Save();
        }
    }

    private BrowserHasCodeRequest HasCode(string url) => new("laptop", _key, url) { Vault = VaultPath, Session = "session-one" };
}
