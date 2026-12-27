using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

// A browser's password generated, login saved, updated, drafted, discarded or undone, and one-time code filled (THREATS.md T-68,
// T-70, T-71, T-60): each only under a proven pairing, for the site the tab names, recorded with the page's origin before the
// vault is saved or anything leaves, and none made when its line cannot be written.
public sealed partial class SessionBrowsersTests
{
    private const string _base32Secret = "JBSWY3DPEHPK3PXP";

    [Fact]
    public async Task A_save_makes_a_login_for_the_tab_s_site_titled_with_its_domain_and_records_it_before_saving()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.SaveLoginAsync(Write("https://accounts.github.com/signup?next=/x", BrowserWrite.Save, "dana", "n3w-s3cret"), Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Saved), (reply?.Outcome, reply?.Written));
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        var saved = Assert.Single(reopened.ReadEntries(), entry => string.Equals(entry.Uuid, reply!.Uuid, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(("github.com", "dana", "n3w-s3cret", "https://accounts.github.com", string.Empty), (saved.Title, saved.Username, saved.Password, saved.Url, saved.GroupPath));
        Assert.Equal(0, _fixture.Channel.Asked);

        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal(("save", "granted", "answered"), Field(line));
        Assert.Equal(reply!.Uuid, line.GetProperty("args").GetProperty("item").GetString(), ignoreCase: true);
        Assert.EndsWith("on https://accounts.github.com:443", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain("next=", _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_save_goes_into_the_folder_chosen_and_a_folder_the_vault_lacks_saves_nothing()
    {
        AddLogin("Work", "Something", "x", "y", "https://unrelated.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var into = await link.SaveLoginAsync(Write("https://example.com/", BrowserWrite.Save, "dana", "pw-one") with { Folder = "Work" }, Token);
        var missing = await link.SaveLoginAsync(Write("https://example.org/", BrowserWrite.Save, "dana", "pw-two") with { Folder = "Nowhere" }, Token);
        var reserved = await link.SaveLoginAsync(Write("https://example.net/", BrowserWrite.Save, "dana", "pw-three") with { Folder = ReservedGroups.Generated }, Token);

        Assert.Equal(BrowserOutcome.Done, into?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, missing?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, reserved?.Outcome);
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.Equal("Work", Assert.Single(reopened.ReadEntries(), entry => entry.Title == "example.com").GroupPath);
        Assert.DoesNotContain(reopened.ReadEntries(includeReserved: true), entry => entry.Password is "pw-two" or "pw-three");
    }

    [Fact]
    public async Task A_login_saved_by_itself_says_so_in_the_log_and_never_stands_beside_one_of_that_username()
    {
        AddLogin("web", "Shop", "Dana", "kept", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "sam", "pw-one"), Token);
        var known = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", "pw-two"), Token);
        var unnamed = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "", "pw-three"), Token);
        var undone = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Undo) with { Uuid = saved!.Uuid }, Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Saved), (saved.Outcome, saved.Written));
        Assert.Equal(BrowserOutcome.Refused, known?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, unnamed?.Outcome);
        Assert.Equal(BrowserOutcome.Done, undone?.Outcome);
        Assert.Equal(
            [("save", "granted", "saved-unasked"), ("save", "denied", "out-of-scope"), ("save", "denied", "out-of-scope"), ("undo", "granted", "answered")],
            _log.Lines().Skip(before).Select(Field));
        Assert.Contains("the browser said the person sent it", _log.Lines()[before].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_vault.ReadEntries(), entry => entry.Password.StartsWith("pw-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_draft_login_becomes_the_login_when_it_is_saved_by_itself()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var made = (await link.GenerateAsync(Choose("https://shop.example/"), Token))!;
        var used = (await link.GenerateAsync(Used("https://shop.example/", made.Generated), Token))!;
        var draft = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Draft, "dana") with { Generated = used.Generated }, Token);

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", made.Password), Token);

        Assert.Equal((BrowserOutcome.Done, draft!.Uuid), (saved!.Outcome, saved.Uuid));
        Assert.Single(_vault.ReadEntries(), entry => entry.Url.Contains("shop.example", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("other vault")]
    [InlineData("other file changed")]
    [InlineData("spaced")]
    public async Task A_login_is_not_saved_by_itself_beside_one_the_list_leaves_out_or_that_could_not_be_compared(string why)
    {
        var expires = why == "expired" ? _fixture.Clock.GetUtcNow().AddDays(-1) : (DateTimeOffset?)null;
        AddLogin(string.Empty, "Shop", why == "other vault" ? "someone else" : "dana", "kept", "https://shop.example", expires);
        using var other = new SecondVault(this, "acme");
        other.AddLogin("Shop", why == "other vault" ? "DANA" : "nobody", "acme-kept", "https://shop.example");
        await using var owner = Owner.Start(this, () => [new PairingVault(_vault, edit => Write(_lifetime, edit)), other.Pairing]);
        other.Serve(owner);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        if (why == "other file changed")
        {
            ForeignEdit.InFile(other.Path_, _master, database => database.RootGroup.GetEntries(true).First().Strings.Set("Note", new KeePassLib.Security.ProtectedString(false, "changed")));
        }

        var reply = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, why switch { "other file changed" => "new", "spaced" => "dana ", _ => "dana" }, "pw-one"), Token);

        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
        Assert.Equal(("save", "denied", "out-of-scope"), Field(Assert.Single(_log.Lines().Skip(before))));
        Assert.DoesNotContain(_vault.ReadEntries(), entry => entry.Password == "pw-one");
    }

    [Theory]
    [InlineData("dana", "sam", "typed")]
    [InlineData("dana", "dana", "typed")]
    [InlineData("dana", "sam", null)]
    [InlineData("", "dana", "typed")]
    public async Task A_draft_is_never_written_over_unasked_even_by_the_browser_that_kept_it(string kept, string username, string? typed)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var (draft, password) = await DraftAsync(link, kept);
        var before = _log.Lines().Count;

        var unasked = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, username, typed ?? password), Token);

        Assert.Equal(BrowserOutcome.Refused, unasked?.Outcome);
        Assert.Equal(("save", "denied", "out-of-scope"), Field(Assert.Single(_log.Lines().Skip(before))));
        var held = Assert.Single(_vault.ReadEntries(), entry => entry.Url.Contains("shop.example", StringComparison.Ordinal));
        Assert.Equal((kept, password), (held.Username, held.Password));
        Assert.Empty(_vault.ReadHistory(EntryName.Of(held))!);

        var answered = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, username, typed ?? password), Token);
        Assert.Equal((BrowserOutcome.Done, kept.Length == 0 || kept == username), (answered!.Outcome, answered.Uuid == draft));
        Assert.Equal(answered.Uuid == draft ? 1 : 2, _vault.ReadEntries().Count(entry => entry.Url.Contains("shop.example", StringComparison.Ordinal)));
        Assert.Equal(answered.Uuid == draft ? (username, typed ?? password) : (kept, password), LoginOf(draft));
    }

    [Fact]
    public async Task Another_username_s_password_is_kept_beside_a_draft_and_cancel_and_undo_leave_that_draft()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var (dana, password) = await DraftAsync(link, "dana");
        var (sam, other) = await DraftAsync(link, "sam");

        Assert.NotEqual(dana, sam);
        Assert.Equal(("dana", password), LoginOf(dana));
        Assert.Equal(("sam", other), LoginOf(sam));

        var unnamed = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Discard), Token);
        Assert.Equal((BrowserOutcome.Refused, ("sam", other)), (unnamed!.Outcome, LoginOf(sam)));

        var cancelled = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Discard) with { Uuid = sam }, Token);
        Assert.Equal((BrowserOutcome.Done, sam), (cancelled!.Outcome, cancelled.Uuid));
        Assert.Equal(("dana", password), LoginOf(dana));

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "sam", "typed"), Token);
        var undone = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Undo) with { Uuid = saved!.Uuid }, Token);
        Assert.Equal(BrowserOutcome.Done, undone?.Outcome);
        Assert.Equal(("dana", password), LoginOf(dana));
        Assert.DoesNotContain(_vault.ReadEntries(), entry => entry.Username == "sam");
    }

    [Fact]
    public async Task The_draft_of_the_username_sent_is_taken_whichever_was_kept_first()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var (dana, password) = await DraftAsync(link, "dana");
        var (sam, other) = await DraftAsync(link, "sam");

        var unasked = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "sam", other), Token);

        Assert.Equal((BrowserOutcome.Done, sam), (unasked!.Outcome, unasked.Uuid));
        Assert.Equal(("dana", password), LoginOf(dana));
    }

    [Fact]
    public async Task A_draft_given_another_username_as_it_is_saved_is_left_as_it_is()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var (draft, password) = await DraftAsync(link, "dana");
        _duringWrite = () =>
        {
            var entry = _vault.ReadEntries().Single(entry => entry.Password == password);
            _vault.UpdateEntry(EntryName.Of(entry), entry with { Username = "sam" });
            _vault.Save();
        };

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "dana", "typed"), Token);

        Assert.Equal(BrowserOutcome.Refused, saved?.Outcome);
        Assert.Equal(("sam", password), LoginOf(draft));
    }

    [Fact]
    public async Task A_draft_saved_unasked_keeps_its_own_spelling_of_the_username()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var (draft, password) = await DraftAsync(link, "Dana");

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", password), Token);

        Assert.Equal((BrowserOutcome.Done, draft), (saved!.Outcome, saved.Uuid));
        Assert.Equal(("Dana", password), LoginOf(draft));
    }

    [Theory]
    [InlineData(BrowserWrite.Automatic)]
    [InlineData(BrowserWrite.Save)]
    public async Task A_save_does_not_wait_long_for_another_under_way(BrowserWrite write)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        using var held = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var before = _log.Lines().Count;
        var holder = Task.Run(() =>
        {
            lock (owner.Pairings.Saving)
            {
                held.Set();
                done.Wait(TimeSpan.FromSeconds(30));
            }
        }, Token);
        held.Wait(Token);

        try
        {
            var reply = await link.SaveLoginAsync(Write("https://shop.example/", write, "dana", "pw-one"), Token).AsTask().WaitAsync(TimeSpan.FromSeconds(20), Token);

            Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
            Assert.Equal(("save", "denied", "busy"), Field(Assert.Single(_log.Lines().Skip(before))));
        }
        finally
        {
            done.Set();
            await holder;
        }

        Assert.Equal(BrowserOutcome.Done, (await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "dana", "pw-one"), Token))?.Outcome);
    }

    [Fact]
    public async Task A_username_that_is_not_text_is_asked_about()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "sam\uFDD0", "pw-one"), Token);

        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
        Assert.Equal(("save", "denied", "out-of-scope"), Field(Assert.Single(_log.Lines().Skip(before))));
    }

    [Theory]
    [InlineData("cmd://ssh {S:MISSING}")]
    [InlineData("the router {in the hall}")]
    [InlineData("caf\u00E9")]
    [InlineData("https://b\u00FCcher.example/")]
    [InlineData("https://{S:HOST}/")]
    [InlineData("{REF:A@I:MAIN}")]
    public async Task A_login_whose_address_is_of_another_place_does_not_stop_one_saving_by_itself(string address)
    {
        var main = AddLogin(string.Empty, "Main account", "someone", "kept", "https://unrelated.example");
        AddLoginWithHost(address.Replace("MAIN", main, StringComparison.Ordinal), "unrelated.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        Assert.Equal(BrowserOutcome.Done, (await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", "pw-one"), Token))?.Outcome);
    }

    [Theory]
    [InlineData("https://{S:HOST}/", "https://shop.example/")]
    [InlineData("{S:HOST}", "https://shop.example/")]
    [InlineData("{REF:A@I:MAIN}", "https://shop.example/")]
    [InlineData("{REF:A@T:No such login}", "https://shop.example/")]
    [InlineData("https://{S:MISSING}/", "https://shop.example/")]
    [InlineData("the router at shop.example", "https://shop.example/")]
    [InlineData("https://B\u00DCCHER.example:8443/caf\u00E9", "https://xn--bcher-kva.example/")]
    [InlineData("b\u00FCcher.example", "https://www.xn--bcher-kva.example/")]
    [InlineData("https://dana@b\u00FCcher.example/", "https://xn--bcher-kva.example/")]
    public async Task A_login_whose_address_leads_to_the_site_or_nowhere_is_asked_about(string address, string page)
    {
        var main = AddLogin(string.Empty, "Main account", "someone", "kept", "https://shop.example");
        AddLoginWithHost(address.Replace("MAIN", main, StringComparison.Ordinal), "shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        Assert.Equal(BrowserOutcome.Refused, (await link.SaveLoginAsync(Write(page, BrowserWrite.Automatic, "dana", "pw-one"), Token))?.Outcome);
    }

    [Theory]
    [InlineData("dana")]
    [InlineData("")]
    public async Task The_draft_of_the_login_sent_becomes_it_unasked(string kept)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var (draft, password) = await DraftAsync(link, kept);

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", password), Token);

        Assert.Equal((BrowserOutcome.Done, draft), (saved!.Outcome, saved.Uuid));
        var held = Assert.Single(_vault.ReadEntries(), entry => entry.Url.Contains("shop.example", StringComparison.Ordinal));
        Assert.Equal(("dana", password), (held.Username, held.Password));
    }

    [Fact]
    public async Task A_draft_changed_as_it_is_saved_unasked_is_left_as_it_is()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var (_, password) = await DraftAsync(link, "dana");
        _duringWrite = () =>
        {
            var entry = _vault.ReadEntries().Single(entry => entry.Url.Contains("shop.example", StringComparison.Ordinal));
            _vault.UpdateEntry(EntryName.Of(entry), entry with { Password = "the person's own" });
            _vault.Save();
        };

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", password), Token);

        Assert.Equal(BrowserOutcome.Refused, saved?.Outcome);
        Assert.Equal("the person's own", Assert.Single(_vault.ReadEntries(), entry => entry.Url.Contains("shop.example", StringComparison.Ordinal)).Password);
    }

    [Fact]
    public async Task Two_saves_of_a_login_at_once_give_one()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await using var second = await CheckedLinkAsync(owner);
        var request = Write("https://shop.example/", BrowserWrite.Automatic, "dana", "pw-one");
        Task<BrowserSaveReply?>? other = null;
        _duringWrite = () =>
        {
            other = Task.Run(() => second.SaveLoginAsync(request, Token).AsTask(), Token);
            other.Wait(TimeSpan.FromSeconds(1), Token);
        };

        var first = await link.SaveLoginAsync(request, Token);

        Assert.Equal(BrowserOutcome.Done, first?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, (await other!)?.Outcome);
        Assert.Single(_vault.ReadEntries(), entry => entry.Username == "dana");
    }

    [Theory]
    [InlineData("https://login.shop.example", "https://shop.example/")]
    [InlineData("https://www.shop.example", "https://login.shop.example/")]
    [InlineData("http://shop.example", "https://shop.example/")]
    [InlineData("https://shop.example:8443", "https://shop.example/")]
    [InlineData("\"https://shop.example/account\"", "https://shop.example/")]
    [InlineData("https://*.shop.example/*", "https://shop.example/")]
    [InlineData("https://shop.example", "https://shop.example/", "da\u200Bna")]
    [InlineData("https://shop.example", "https://shop.example/", "{REF:U@I:00000000000000000000000000000000}")]
    [InlineData("https://shop.example", "https://shop.example/", "{REF:U@T:Main account}")]
    public async Task A_login_held_under_another_address_or_spelling_of_the_same_one_is_asked_about(string address, string page, string held = "Dana")
    {
        AddLogin(string.Empty, "Main account", "dana", "kept", "https://unrelated.example");
        AddLogin(string.Empty, "Shop", held, "kept", address);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var same = await link.SaveLoginAsync(Write(page, BrowserWrite.Automatic, "dana", "pw-one"), Token);
        var elsewhere = await link.SaveLoginAsync(Write("https://other.example/", BrowserWrite.Automatic, "dana", "pw-two"), Token);

        Assert.Equal(BrowserOutcome.Refused, same?.Outcome);
        Assert.Equal(BrowserOutcome.Done, elsewhere?.Outcome);
    }

    [Fact]
    public async Task A_save_refused_unasked_leaves_the_site_s_five_to_the_asking_but_counts_in_all()
    {
        AddLogin(string.Empty, "Shop", "dana", "kept", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        for (var i = 0; i < OwnerPairings.ProposalsPerPairing - 1; i++)
        {
            Assert.Contains("must be asked", (await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", "pw"), Token))!.Reason, StringComparison.Ordinal);
        }

        Assert.Equal(BrowserOutcome.Done, (await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "sam", "pw"), Token))?.Outcome);
        Assert.Contains("too many", (await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", "pw"), Token))!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Logins_saved_by_themselves_count_toward_what_a_browser_may_propose()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        for (var i = 0; i < OwnerPairings.ProposalsPerSite; i++)
        {
            Assert.Equal(BrowserOutcome.Done, (await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, $"user{i}", $"pw-{i}"), Token))?.Outcome);
        }

        Assert.Equal(BrowserOutcome.Refused, (await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "last", "pw-last"), Token))?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, (await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "last", "pw-last"), Token))?.Outcome);
    }

    [Fact]
    public async Task A_save_whose_line_cannot_be_written_is_not_made()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        _log.Log.Dispose();

        var reply = await link.SaveLoginAsync(Write("https://github.com/", BrowserWrite.Save, "dana", "n3w-s3cret"), Token);

        Assert.NotEqual(BrowserOutcome.Done, reply?.Outcome);
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.DoesNotContain(reopened.ReadEntries(), entry => entry.Password == "n3w-s3cret");
        Assert.DoesNotContain(_vault.ReadEntries(), entry => entry.Password == "n3w-s3cret");
    }

    [Fact]
    public async Task An_update_of_the_one_matching_login_replaces_its_password_keeps_the_old_in_history_and_undo_puts_it_back()
    {
        var github = AddLogin("web", "GitHub", "dana", "old-s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var updated = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Updated), (updated?.Outcome, updated?.Written));
        using (var reopened = ClaimedVault.Open(VaultPath, _master))
        {
            var name = reopened.EntryNameOf(github.ToUpperInvariant())!;
            Assert.Equal("new-s3cret", reopened.Find(name)!.Password);
            Assert.Equal("old-s3cret", reopened.ReadHistory(name)![0].Fields.Password);
        }

        var undone = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Undo) with { Uuid = github }, Token);
        var twice = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Undo) with { Uuid = github }, Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Undone), (undone?.Outcome, undone?.Written));
        Assert.Equal(BrowserOutcome.Refused, twice?.Outcome);
        using (var reopened = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Equal("old-s3cret", reopened.Find(reopened.EntryNameOf(github.ToUpperInvariant())!)!.Password);
        }

        var lines = _log.Lines().Skip(before).Select(Field).ToList();
        Assert.Equal([("update", "granted", "answered"), ("undo", "granted", "answered"), ("undo", "denied", "out-of-scope")], lines);
        Assert.DoesNotContain("s3cret", _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>
    /// After an update merged with another program's change, an undo puts back exactly what the update replaced where the login is still
    /// what the browser wrote, and otherwise changes nothing.
    /// </summary>
    [Theory]
    [InlineData("Password", -1, true)]
    [InlineData("Password", 1, false)]
    [InlineData("Notes", -1, false)]
    [InlineData("Notes", 1, false)]
    public async Task An_undo_after_a_merged_update_puts_back_what_it_replaced_or_changes_nothing(string field, int minutes, bool isUndone)
    {
        var github = AddLogin("web", "GitHub", "dana", "old-s3cret", "https://github.com");
        EntryName name = new("web", "GitHub");
        _isMerging = true;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        _duringWrite = () => ForeignEdit.Apply(VaultPath, _master, "GitHub", DateTime.UtcNow.AddMinutes(minutes), entry => entry.Strings.Set(field, new KeePassLib.Security.ProtectedString(true, "theirs")));
        await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);
        var merged = _vault.Find(name)!;
        var versions = _vault.ReadHistory(name)!.Count;

        var undone = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Undo) with { Uuid = github }, Token);

        Assert.Equal(isUndone ? BrowserOutcome.Done : BrowserOutcome.Refused, undone?.Outcome);
        Assert.Equal(isUndone ? ("old-s3cret", string.Empty) : (merged.Password, merged.Notes), (_vault.Find(name)!.Password, _vault.Find(name)!.Notes));
        Assert.Equal(isUndone ? versions + 1 : versions, _vault.ReadHistory(name)!.Count);
        Assert.Contains(_vault.ReadHistory(name)!.Select(version => version.Fields).Append(_vault.Find(name)!), held => (field == "Notes" ? held.Notes : held.Password) == "theirs");
    }

    /// <summary>
    /// Another program saved the login while the undo did: where its password stayed on top, the reply and the log say so, and where it
    /// changed something else, the undo put the password back beside that.
    /// </summary>
    [Theory]
    [InlineData("Password", false)]
    [InlineData("Notes", true)]
    public async Task An_undo_whose_save_merges_a_later_change_says_undone_only_where_the_password_came_back(string field, bool isUndone)
    {
        var github = AddLogin("web", "GitHub", "dana", "old-s3cret", "https://github.com");
        EntryName name = new("web", "GitHub");
        _isMerging = true;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);
        var before = _log.Lines().Count;
        _duringWrite = () => ForeignEdit.Apply(VaultPath, _master, "GitHub", DateTime.UtcNow.AddMinutes(1), entry => entry.Strings.Set(field, new KeePassLib.Security.ProtectedString(true, "theirs")));

        var undone = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Undo) with { Uuid = github }, Token);

        Assert.Equal(isUndone ? "old-s3cret" : "theirs", _vault.Find(name)!.Password);
        Assert.Equal(isUndone ? BrowserOutcome.Done : BrowserOutcome.Refused, undone?.Outcome);
        var last = _log.Lines().Skip(before).Last();
        Assert.Equal(isUndone ? ("undo", "granted", "answered") : ("undo", "denied", "vault-changed"), Field(last));

        if (!isUndone)
        {
            const string said = "another program changed the login while Undo saved, and its version stayed; its history in keypaste has the one Undo put back";
            Assert.Equal((said, $"{said}, on https://github.com:443"), (undone!.Reason, last.GetProperty("reason").GetString()));
            Assert.Contains(_vault.ReadHistory(name)!, version => version.Index == 0 && version.Fields.Password == "old-s3cret");
        }
    }

    /// <summary>After a merge with KeePassXC's save, history has the replaced version whole and without its custom data, and an undo puts back the whole one.</summary>
    [Fact]
    public async Task An_undo_puts_back_the_replaced_version_with_its_settings()
    {
        const string setting = "keypaste.browser-any-page";
        var github = AddLogin("web", "GitHub", "dana", "old-s3cret", "https://github.com");
        ForeignEdit.InFile(VaultPath, _master, database => Item(database).CustomData.Set(setting, "true"));
        Reload();
        _isMerging = true;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        _duringWrite = () => ForeignEdit.Apply(VaultPath, _master, "GitHub", DateTime.UtcNow.AddMinutes(-1), entry =>
        {
            KeePassXcModel.Wipe(entry.History.GetAt(entry.History.UCount - 1));
            entry.CustomData.Remove(setting);
            entry.Strings.Set("Password", new KeePassLib.Security.ProtectedString(true, "theirs"));
        });
        await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);

        var undone = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Undo) with { Uuid = github }, Token);

        Assert.Equal((BrowserOutcome.Done, "old-s3cret"), (undone?.Outcome, _vault.Find(new EntryName("web", "GitHub"))!.Password));
        Assert.Equal("true", ForeignEdit.Read(VaultPath, _master, database => Item(database).CustomData.Get(setting)));

        static KeePassLib.PwEntry Item(KeePassLib.PwDatabase database) => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("Title") == "GitHub");
    }

    /// <summary>A pairing removed while its update was being saved leaves nothing behind for an undo.</summary>
    [Fact]
    public async Task What_an_undo_needs_is_not_kept_once_its_pairing_went_during_the_update()
    {
        var github = AddLogin("web", "GitHub", "dana", "old-s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var removed = false;
        _duringWrite = () => removed = owner.Browsers.Remove("laptop").Removed;

        await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);

        Assert.True(removed);
        Assert.Equal("new-s3cret", _vault.Find(new EntryName("web", "GitHub"))!.Password);
        Assert.Null(owner.Pairings.TakeLastWrite("laptop", "https://github.com:443", github, _fixture.Clock.GetUtcNow()));
    }

    /// <summary>The merge kept the other program's version in the only place history has, so what the update replaced is gone and nothing is put back.</summary>
    [Fact]
    public async Task An_undo_whose_replaced_version_history_lost_changes_nothing()
    {
        ForeignEdit.InFile(VaultPath, _master, database => database.HistoryMaxItems = 1);
        Reload();
        var github = AddLogin("web", "GitHub", "dana", "old-s3cret", "https://github.com");
        _isMerging = true;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        _duringWrite = () => ForeignEdit.Apply(VaultPath, _master, "GitHub", DateTime.UtcNow.AddMinutes(-1), entry => entry.Strings.Set("Password", new KeePassLib.Security.ProtectedString(true, "theirs")));
        await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);

        var undone = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Undo) with { Uuid = github }, Token);

        Assert.Equal((BrowserOutcome.Refused, "nothing this browser saved on this site lately is left to undo"), (undone!.Outcome, undone.Reason));
        Assert.Equal("new-s3cret", _vault.Find(new EntryName("web", "GitHub"))!.Password);
    }

    /// <summary>What an undo would need is let go of as its vault locks, as its pairing goes and once its time is over, whoever asks.</summary>
    [Theory]
    [InlineData("lock")]
    [InlineData("pairing")]
    [InlineData("time")]
    public async Task What_an_undo_needs_is_kept_no_longer_than_the_undo(string end)
    {
        var github = AddLogin("web", "GitHub", "dana", "old-s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);
        var at = _fixture.Clock.GetUtcNow();

        switch (end)
        {
            case "lock":
                _lifetime.End();
                break;
            case "pairing":
                Assert.True(owner.Browsers.Remove("laptop").Removed);
                break;
            default:
                _fixture.Clock.Advance(OwnerPairings.RecentWindow);
                break;
        }

        Assert.Null(owner.Pairings.TakeLastWrite("laptop", "https://github.com:443", github, at));
    }

    [Fact]
    public async Task Undo_after_a_save_moves_the_new_login_to_trash()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var saved = await link.SaveLoginAsync(Write("https://github.com/", BrowserWrite.Save, "dana", "n3w-s3cret"), Token);

        var undone = await link.SaveLoginAsync(Write("https://github.com/", BrowserWrite.Undo) with { Uuid = saved!.Uuid }, Token);

        Assert.Equal(BrowserWritten.Undone, undone?.Written);
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.DoesNotContain(reopened.ReadEntries(), entry => entry.Password == "n3w-s3cret");
        Assert.Contains(reopened.ReadRecycled(), recycled => recycled.Title == "github.com");
    }

    [Fact]
    public async Task An_update_the_bar_makes_while_several_logins_match_or_of_a_login_the_page_does_not_match_writes_nothing()
    {
        var first = AddLogin("web", "GitHub", "dana", "one-s3cret", "https://github.com");
        AddLogin("web", "GitHub work", "dana@work", "two-s3cret", "https://github.com");
        var bank = AddLogin("web", "Bank", "dana", "bank-s3cret", "https://bank.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var several = await link.SaveLoginAsync(Write("https://github.com/", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = first }, Token);
        var elsewhere = await link.SaveLoginAsync(Write("https://github.com/", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = bank }, Token);

        Assert.Equal(BrowserOutcome.Refused, several?.Outcome);
        Assert.Contains("choose", several?.Reason, StringComparison.Ordinal);
        Assert.Equal(BrowserOutcome.Refused, elsewhere?.Outcome);
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.DoesNotContain(reopened.ReadEntries(), entry => entry.Password == "new-s3cret");
    }

    [Fact]
    public async Task Choose_asks_keypaste_s_window_with_each_matching_login_and_updates_the_one_picked()
    {
        AddLogin("web", "GitHub", "dana", "one-s3cret", "https://github.com");
        var work = AddLogin("Work", "GitHub work", "dana@work", "two-s3cret", "https://github.com");
        AddLogin("web", "Bank", "dana", "bank-s3cret", "https://bank.example");
        _fixture.Channel.AnswerLoginChoice = prompt => new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.Update, work);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Choose, "dana@work", "new-s3cret"), Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Updated), (reply?.Outcome, reply?.Written));
        Assert.Equal(work, reply!.Uuid, ignoreCase: true);
        var prompt = Assert.Single(_fixture.Channel.LoginChoicePrompts);
        Assert.Equal("github.com", prompt.Site);
        Assert.Equal(["GitHub", "GitHub work"], prompt.Logins.Select(login => login.Title));
        Assert.Equal(["dana", "dana@work"], prompt.Logins.Select(login => login.Username));
        Assert.Equal(["web", "Work"], prompt.Logins.Select(login => login.Folder));
        Assert.All(prompt.Logins, login => Assert.NotNull(login.LastChanged));
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.Equal("new-s3cret", reopened.Find(reopened.EntryNameOf(work.ToUpperInvariant())!)!.Password);
        Assert.Equal("one-s3cret", reopened.ReadEntries().Single(entry => entry.Title == "GitHub").Password);
        Assert.Equal(("update", "granted", "prompt"), Field(Assert.Single(_log.Lines().Skip(before))));
    }

    /// <summary>The line, written before the save decides, says nothing of history, for the login a page's site matches and for the one chosen in keypaste.</summary>
    [Theory]
    [InlineData(BrowserWrite.Update, false)]
    [InlineData(BrowserWrite.Update, true)]
    [InlineData(BrowserWrite.Choose, false)]
    [InlineData(BrowserWrite.Choose, true)]
    public async Task An_update_s_line_says_nothing_of_history(BrowserWrite write, bool isTooLarge)
    {
        var github = AddLogin("web", "GitHub", "dana", "one-s3cret", "https://github.com");

        if (isTooLarge)
        {
            TooLargeForHistory.Make(_vault, new EntryName("web", "GitHub"));
            _vault.Save();
        }

        _fixture.Channel.AnswerLoginChoice = _ => new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.Update, github);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.SaveLoginAsync(Write("https://github.com/settings", write, "dana", "new-s3cret") with { Uuid = write == BrowserWrite.Update ? github : string.Empty }, Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Updated), (reply?.Outcome, reply?.Written));
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.Equal(!isTooLarge, reopened.ReadHistory(new EntryName("web", "GitHub"))!.Any(version => version.Fields.Password == "one-s3cret"));
        var line = Assert.Single(_log.Lines().Skip(before)).GetProperty("reason").GetString()!;
        Assert.StartsWith("updated the login's password", line, StringComparison.Ordinal);
        Assert.DoesNotContain("history", line, StringComparison.Ordinal);
    }

    /// <summary>The line is written before the save, so it promises no history that a merge with another program's change may drop.</summary>
    [Fact]
    public async Task An_update_merged_with_another_program_s_change_promises_no_history_it_lost()
    {
        ForeignEdit.InFile(VaultPath, _master, database => database.HistoryMaxItems = 1);
        Reload();
        var github = AddLogin("web", "GitHub", "dana", "one-s3cret", "https://github.com");
        _isMerging = true;
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;
        _duringWrite = () => ForeignEdit.Apply(VaultPath, _master, "GitHub", DateTime.UtcNow.AddMinutes(1), entry => entry.Strings.Set("Notes", new KeePassLib.Security.ProtectedString(false, "theirs")));

        var reply = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Updated), (reply?.Outcome, reply?.Written));
        Assert.DoesNotContain(_vault.ReadHistory(new EntryName("web", "GitHub"))!, version => version.Fields.Password == "one-s3cret" && version.Fields.Notes.Length == 0);
        Assert.DoesNotContain("history", Assert.Single(_log.Lines().Skip(before)).GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    /// <summary>An undo refused for a later change points to history only while it holds what the browser replaced and what it wrote.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_undo_refused_for_a_later_change_points_to_history_only_where_it_has_each_version(bool isTooLarge)
    {
        var github = AddLogin("web", "GitHub", "dana", "one-s3cret", "https://github.com");
        EntryName name = new("web", "GitHub");

        if (isTooLarge)
        {
            TooLargeForHistory.Make(_vault, name);
            _vault.Save();
        }

        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);
        Assert.True(_vault.SetFields(name, [new FieldWrite("Region", "eu")]));
        _vault.Save();

        var refused = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Undo) with { Uuid = github }, Token);

        Assert.Equal(BrowserOutcome.Refused, refused?.Outcome);
        Assert.Equal(
            "the login changed since it was saved from the page, so Undo would lose that change" + (isTooLarge ? string.Empty : "; its history in keypaste still has each version"),
            refused?.Reason);
    }

    [Fact]
    public async Task Choose_answered_save_as_new_saves_a_login_and_cancel_writes_nothing()
    {
        AddLogin("web", "GitHub", "dana", "one-s3cret", "https://github.com");
        AddLogin("web", "GitHub work", "dana@work", "two-s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var cancelled = await link.SaveLoginAsync(Write("https://github.com/", BrowserWrite.Choose, "new", "cancelled-s3cret"), Token);
        _fixture.Channel.AnswerLoginChoice = _ => new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.SaveNew, null);
        var saved = await link.SaveLoginAsync(Write("https://github.com/", BrowserWrite.Choose, "new", "new-s3cret"), Token);

        Assert.Equal(BrowserOutcome.Refused, cancelled?.Outcome);
        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Saved), (saved?.Outcome, saved?.Written));
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.DoesNotContain(reopened.ReadEntries(), entry => entry.Password == "cancelled-s3cret");
        Assert.Equal("new", Assert.Single(reopened.ReadEntries(), entry => entry.Password == "new-s3cret").Username);
        Assert.Equal([("save", "denied", "prompt"), ("save", "granted", "prompt")], _log.Lines().Skip(before).Select(Field));
    }

    [Fact]
    public async Task Proposals_are_limited_in_rate_per_pairing_and_site()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        for (var i = 0; i < OwnerPairings.ProposalsPerSite; i++)
        {
            var allowed = await link.SaveLoginAsync(Write("https://flood.example/", BrowserWrite.Save, $"user{i}", "pw"), Token);
            Assert.Equal(BrowserOutcome.Done, allowed?.Outcome);
        }

        var held = await link.SaveLoginAsync(Write("https://flood.example/", BrowserWrite.Save, "more", "pw"), Token);
        var otherSite = await link.SaveLoginAsync(Write("https://other.example/", BrowserWrite.Save, "more", "pw"), Token);
        _fixture.Clock.Advance(OwnerPairings.ProposalWindow);
        var later = await link.SaveLoginAsync(Write("https://flood.example/", BrowserWrite.Save, "later", "pw"), Token);

        Assert.Equal(BrowserOutcome.Refused, held?.Outcome);
        Assert.Contains("too many", held?.Reason, StringComparison.Ordinal);
        Assert.Equal(BrowserOutcome.Done, otherSite?.Outcome);
        Assert.Equal(BrowserOutcome.Done, later?.Outcome);
    }

    [Fact]
    public async Task A_write_under_a_pairing_this_connection_did_not_prove_is_refused()
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        await using var unchecked_ = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);

        var reply = await unchecked_.SaveLoginAsync(Write("https://github.com/", BrowserWrite.Save, "dana", "n3w-s3cret"), Token);
        var generated = await unchecked_.GenerateAsync(Generate("https://github.com/"), Token);
        var code = await unchecked_.CodeAsync(new BrowserCodeRequest("laptop", _key, "https://github.com/", Guid.NewGuid().ToString("N")) { Vault = VaultPath, Session = "session-one" }, Token);

        Assert.Equal(BrowserOutcome.NotPaired, reply?.Outcome);
        Assert.Equal(BrowserOutcome.NotPaired, generated?.Outcome);
        Assert.Empty(generated!.Password);
        Assert.Equal(BrowserOutcome.NotPaired, code?.Outcome);
    }

    [Fact]
    public async Task A_generated_password_meets_the_page_s_rules_and_is_kept_in_the_generator_history_before_it_leaves()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.GenerateAsync(Generate("https://shop.example/signup") with { PasswordRules = "required: digit; allowed: lower; maxlength: 12;" }, Token);

        Assert.Equal(BrowserOutcome.Done, reply?.Outcome);
        Assert.Equal(12, reply!.Password.Length);
        Assert.All(reply.Password, c => Assert.True(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)));
        Assert.Contains(reply.Password, char.IsAsciiDigit);
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        var kept = Assert.Single(reopened.ReadGeneratorHistory());
        Assert.Equal(reply.Generated, kept.Id);
        using (var value = reopened.ReadGenerated(kept.Id)!)
        {
            Assert.Equal(reply.Password, new string(value.Value));
        }

        Assert.DoesNotContain(reopened.ReadEntries(), entry => entry.Password == reply.Password);
        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal(("generate", "granted", "answered"), Field(line));
        Assert.Contains("the page's rules", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(reply.Password, _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_password_made_from_the_person_s_choices_is_written_nowhere_until_it_is_used()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var first = await link.GenerateAsync(Choose("https://shop.example/signup"), Token);
        var second = await link.GenerateAsync(Choose("https://shop.example/signup") with { PasswordRules = "maxlength: 12; allowed: lower, digit;" }, Token);

        Assert.Equal((BrowserOutcome.Done, 20, null), (first!.Outcome, first.Password.Length, first.Limits is { Length: > 0 } ? first.Limits : null));
        Assert.Equal((12, "max=12 lower digits"), (second!.Password.Length, second.Limits));
        Assert.Equal(PasswordStrength.EstimateBits(first.Password), first.Bits);
        Assert.Empty(_vault.ReadGeneratorHistory());
        Assert.Equal(before, _log.Lines().Count);

        var used = await link.GenerateAsync(Used("https://shop.example/other-page", second.Generated), Token);

        Assert.Equal((BrowserOutcome.Done, string.Empty), (used!.Outcome, used.Password));
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        var kept = Assert.Single(reopened.ReadGeneratorHistory());
        Assert.Equal((used.Generated, "laptop"), (kept.Id, kept.Browser));
        using (var value = reopened.ReadGenerated(kept.Id)!)
        {
            Assert.Equal(second.Password, new string(value.Value));
        }

        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal(("generate", "granted", "answered"), Field(line));
        Assert.DoesNotContain(second.Password, _log.Text(), StringComparison.Ordinal);

        // The id the history gave names it for a draft login, as one kept at once does.
        var drafted = await link.SaveLoginAsync(Write("https://shop.example/signup", BrowserWrite.Draft, "dana") with { Generated = used.Generated }, Token);
        Assert.Equal(BrowserWritten.Drafted, drafted?.Written);
    }

    [Fact]
    public async Task A_held_password_is_used_once_and_only_from_its_own_site_and_in_time()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var held = (await link.GenerateAsync(Choose("https://shop.example/"), Token))!.Generated;
        var late = (await link.GenerateAsync(Choose("https://shop.example/"), Token))!.Generated;

        Assert.Equal(BrowserOutcome.Refused, (await link.GenerateAsync(Used("https://evil.example/", held), Token))?.Outcome);
        Assert.Equal(BrowserOutcome.Done, (await link.GenerateAsync(Used("https://shop.example/", held), Token))?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, (await link.GenerateAsync(Used("https://shop.example/", held), Token))?.Outcome);
        _fixture.Clock.Advance(OwnerPairings.RecentWindow);
        Assert.Equal(BrowserOutcome.Refused, (await link.GenerateAsync(Used("https://shop.example/", late), Token))?.Outcome);
        Assert.Single(_vault.ReadGeneratorHistory());
    }

    [Fact]
    public async Task A_held_password_the_vault_could_not_keep_is_still_there_to_use_again_and_a_lock_clears_it()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var held = (await link.GenerateAsync(Choose("https://shop.example/"), Token))!;
        var other = (await link.GenerateAsync(Choose("https://shop.example/"), Token))!;

        _writeRefusal = new AgentSave(AgentSaveOutcome.Failed, "the disk is full");
        var refused = await link.GenerateAsync(Used("https://shop.example/", held.Generated), Token);
        _writeRefusal = null;

        Assert.Equal((BrowserOutcome.Refused, string.Empty), (refused!.Outcome, refused.Generated));
        Assert.DoesNotContain(held.Password, refused.Reason, StringComparison.Ordinal);
        Assert.Equal(BrowserOutcome.Done, (await link.GenerateAsync(Used("https://shop.example/", held.Generated), Token))?.Outcome);
        Assert.Single(_vault.ReadGeneratorHistory());

        _lifetime.End();

        Assert.Null(owner.Pairings.TakeHeld("laptop", "https://shop.example:443", other.Generated, _fixture.Clock.GetUtcNow()));
    }

    [Fact]
    public async Task A_failure_nobody_foresaw_while_a_held_password_is_kept_clears_it()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var made = (await link.GenerateAsync(Choose("https://shop.example/"), Token))!;
        var held = owner.Pairings.TakeHeld("laptop", "https://shop.example:443", made.Generated, _fixture.Clock.GetUtcNow())!;
        owner.Pairings.Hold(held, _fixture.Clock);
        _writeFailure = new IOException("the disk went away");

        var reply = await link.GenerateAsync(Used("https://shop.example/", made.Generated), Token);

        Assert.NotEqual(BrowserOutcome.Done, reply?.Outcome);
        Assert.True(held.Value.IsZeroed);
        Assert.Empty(_vault.ReadGeneratorHistory());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_password_that_could_not_be_kept_is_not_held_again_once_its_vault_locked_or_its_pairing_went_meanwhile(bool locks)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var made = (await link.GenerateAsync(Choose("https://shop.example/"), Token))!;
        var held = owner.Pairings.TakeHeld("laptop", "https://shop.example:443", made.Generated, _fixture.Clock.GetUtcNow())!;
        owner.Pairings.Hold(held, _fixture.Clock);
        var removed = false;
        _duringWrite = () =>
        {
            if (locks)
            {
                _lifetime.End();
            }
            else
            {
                removed = owner.Browsers.Remove("laptop").Removed;
            }

            _writeRefusal = new AgentSave(AgentSaveOutcome.Failed, "the disk is full");
        };

        await link.GenerateAsync(Used("https://shop.example/", made.Generated), Token);

        Assert.NotEqual(locks, removed);
        Assert.True(held.Value.IsZeroed);
    }

    [Fact]
    public void Held_passwords_are_cleared_as_their_vault_locks_as_newer_ones_come_as_their_pairing_goes_and_by_themselves_in_time()
    {
        var clock = _fixture.Clock;
        var pairings = new OwnerPairings(BrowserPairings.In(Path.GetDirectoryName(VaultPath)!));
        List<HeldPassword> held = [.. Enumerable.Range(0, OwnerPairings.MostHeld + 1).Select(i => Hold(i % 2 == 0 ? "one" : "two"))];

        Assert.True(held[0].Value.IsZeroed);
        Assert.False(held[1].Value.IsZeroed);

        pairings.LetGoOf("one");
        Assert.All(held, one => Assert.Equal(one.Vault == "one", one.Value.IsZeroed));

        // Nothing else asks for one: the time alone clears them, each at its own.
        clock.Advance(OwnerPairings.RecentWindow / 2);
        var later = Hold("one");
        clock.Advance(OwnerPairings.RecentWindow / 2);
        Assert.All(held, one => Assert.True(one.Value.IsZeroed));
        Assert.False(later.Value.IsZeroed);
        clock.Advance(OwnerPairings.RecentWindow / 2);
        Assert.True(later.Value.IsZeroed);

        var gone = Hold("one");
        pairings.Forget("another");
        Assert.False(gone.Value.IsZeroed);
        pairings.Forget("laptop");
        Assert.True(gone.Value.IsZeroed);

        HeldPassword Hold(string vault)
        {
            // The pairings own it once held; CA2000 cannot see that handoff.
#pragma warning disable CA2000
            var one = new HeldPassword("id", "laptop", "https://shop.example", vault, "the page's rules", new SecretBuffer(), clock.GetUtcNow());
#pragma warning restore CA2000
            one.Value.Append("held-secret");
            pairings.Hold(one, clock);
            return one;
        }
    }

    [Fact]
    public async Task Held_passwords_are_limited_in_rate_and_refused_settings_hold_none()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        Assert.Equal(BrowserOutcome.Refused, (await link.GenerateAsync(Choose("https://shop.example/") with { Settings = "password length=20 <b>" }, Token))?.Outcome);

        for (var i = 1; i < OwnerPairings.HeldPerPairing; i++)
        {
            Assert.Equal(BrowserOutcome.Done, (await link.GenerateAsync(Choose("https://shop.example/"), Token))?.Outcome);
        }

        Assert.Equal(BrowserOutcome.Refused, (await link.GenerateAsync(Choose("https://shop.example/"), Token))?.Outcome);
        Assert.Empty(_vault.ReadGeneratorHistory());
    }

    [Theory]
    [InlineData("", "", null, null, 20, "keypaste's default")]
    [InlineData("", "[a-z0-9]{8,10}", null, null, 10, "the page's pattern")]
    [InlineData("", "", null, 16, 16, "keypaste's default")]
    public async Task A_page_without_rules_gets_its_pattern_s_or_keypaste_s_default_held_to_its_lengths(string rules, string pattern, int? minLength, int? maxLength, int length, string source)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.GenerateAsync(Generate("https://unknown-site.example/") with { PasswordRules = rules, Pattern = pattern, MinLength = minLength, MaxLength = maxLength }, Token);

        Assert.Equal(length, reply?.Password.Length);
        Assert.Contains(source, Assert.Single(_log.Lines().Skip(before)).GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rules_no_password_can_meet_generate_nothing_and_keep_nothing()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var reply = await link.GenerateAsync(Generate("https://shop.example/") with { MaxLength = 6 }, Token);

        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
        Assert.Empty(reply!.Password);
        Assert.Empty(_vault.ReadGeneratorHistory());
    }

    [Fact]
    public async Task Generating_is_limited_in_rate_per_pairing_so_a_flood_cannot_push_the_person_s_own_out_of_the_history()
    {
        string own;
        using (var value = new SecretBuffer())
        {
            value.Append("the-person-s-own-value");
            own = _vault.KeepGenerated(value, itemUuid: null);
            _vault.Save();
        }

        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        for (var i = 0; i < OwnerPairings.GenerationsPerPairing; i++)
        {
            Assert.Equal(BrowserOutcome.Done, (await link.GenerateAsync(Generate("https://shop.example/"), Token))?.Outcome);
        }

        var held = await link.GenerateAsync(Generate("https://shop.example/"), Token);

        for (var window = 0; window < 8; window++)
        {
            _fixture.Clock.Advance(OwnerPairings.ProposalWindow);

            for (var i = 0; i < OwnerPairings.GenerationsPerPairing; i++)
            {
                await link.GenerateAsync(Generate("https://shop.example/"), Token);
            }
        }

        Assert.Equal(BrowserOutcome.Refused, held?.Outcome);
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        var history = reopened.ReadGeneratorHistory();
        Assert.Contains(history, value => value.Id == own);
        Assert.Equal(Vault.BrowserGeneratorHistoryCap, history.Count(value => value.Browser is not null));
        Assert.All(history.Where(value => value.Id != own), value => Assert.Equal("laptop", value.Browser));
    }

    [Fact]
    public async Task Undo_is_refused_once_the_login_changed_after_the_browser_s_write_and_changes_nothing()
    {
        var github = AddLogin("web", "GitHub", "dana", "old-s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Update, "dana", "new-s3cret") with { Uuid = github }, Token);
        var name = _vault.EntryNameOf(github.ToUpperInvariant())!;
        _vault.UpdateEntry(name, _vault.Find(name)! with { Notes = "edited by the person after the update" });
        _vault.Save();

        var undone = await link.SaveLoginAsync(Write("https://github.com/settings", BrowserWrite.Undo) with { Uuid = github }, Token);

        Assert.Equal(BrowserOutcome.Refused, undone?.Outcome);
        Assert.Contains("changed since", undone?.Reason, StringComparison.Ordinal);
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        var after = reopened.Find(reopened.EntryNameOf(github.ToUpperInvariant())!)!;
        Assert.Equal(("new-s3cret", "edited by the person after the update"), (after.Password, after.Notes));
    }

    [Fact]
    public async Task A_generated_password_filled_on_a_sign_up_page_is_kept_as_a_draft_and_cancel_removes_it()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var generated = await link.GenerateAsync(Generate("https://shop.example/signup"), Token);
        var before = _log.Lines().Count;

        var drafted = await link.SaveLoginAsync(Write("https://shop.example/signup", BrowserWrite.Draft, "dana") with { Generated = generated!.Generated }, Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Drafted), (drafted?.Outcome, drafted?.Written));
        using (var reopened = ClaimedVault.Open(VaultPath, _master))
        {
            var draft = Assert.Single(reopened.ReadEntries(), entry => string.Equals(entry.Uuid, drafted!.Uuid, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(("shop.example", "dana", generated.Password, "https://shop.example"), (draft.Title, draft.Username, draft.Password, draft.Url));
        }

        var discarded = await link.SaveLoginAsync(Write("https://shop.example/signup", BrowserWrite.Discard) with { Uuid = drafted!.Uuid }, Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Discarded), (discarded?.Outcome, discarded?.Written));
        using (var reopened = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.DoesNotContain(reopened.ReadEntries(), entry => entry.Password == generated.Password);
            Assert.DoesNotContain(reopened.ReadRecycled(), recycled => recycled.Title == "shop.example");
            Assert.Single(reopened.ReadGeneratorHistory());
        }

        Assert.Equal([("draft", "granted", "answered"), ("discard", "granted", "answered")], _log.Lines().Skip(before).Select(Field));
        Assert.DoesNotContain(generated.Password, _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saving_on_the_site_of_a_draft_makes_the_draft_the_login_rather_than_a_second_one()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var generated = await link.GenerateAsync(Generate("https://shop.example/signup"), Token);
        var drafted = await link.SaveLoginAsync(Write("https://shop.example/signup", BrowserWrite.Draft, string.Empty) with { Generated = generated!.Generated }, Token);

        var saved = await link.SaveLoginAsync(Write("https://shop.example/welcome", BrowserWrite.Save, "dana@shop", generated.Password), Token);

        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Saved), (saved?.Outcome, saved?.Written));
        Assert.Equal(drafted!.Uuid, saved!.Uuid, ignoreCase: true);
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        var login = Assert.Single(reopened.ReadEntries(), entry => entry.Url == "https://shop.example");
        Assert.Equal("dana@shop", login.Username);
        Assert.False(reopened.ReadSavedBrowserItems(out var items) != SavedRead.Current || items!.Single(item => item.Name.Uuid == login.Uuid).IsDraft);
    }

    [Fact]
    public async Task A_draft_only_names_a_password_generated_for_this_pairing_on_this_site()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var generated = await link.GenerateAsync(Generate("https://shop.example/signup"), Token);

        var otherSite = await link.SaveLoginAsync(Write("https://evil.example/", BrowserWrite.Draft, "dana") with { Generated = generated!.Generated }, Token);
        var made = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Draft, "dana") with { Generated = "0123456789abcdef0123456789abcdef" }, Token);
        _fixture.Clock.Advance(OwnerPairings.RecentWindow);
        var stale = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Draft, "dana") with { Generated = generated.Generated }, Token);

        Assert.Equal(BrowserOutcome.Refused, otherSite?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, made?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, stale?.Outcome);
        Assert.DoesNotContain(_vault.ReadEntries(), entry => entry.Password == generated.Password);
    }

    [Fact]
    public async Task A_code_fill_releases_only_the_picked_login_s_current_code_recorded_with_the_page_s_origin()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        _vault.SetTotp(_vault.EntryNameOf(github.ToUpperInvariant())!, _base32Secret);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.CodeAsync(Code("https://github.com/sessions/two-factor", github), Token);

        Assert.Equal(BrowserOutcome.Done, reply?.Outcome);
        using (var spec = _vault.ReadTotp(_vault.EntryNameOf(github.ToUpperInvariant())!, out _)!)
        {
            Assert.Equal(spec.Code(_fixture.Clock).Value, reply!.Code);
        }

        var wire = System.Text.Encoding.UTF8.GetString(ApproverProtocol.Encode(reply));
        Assert.DoesNotContain("s3cret", wire, StringComparison.Ordinal);
        Assert.DoesNotContain(_base32Secret, wire, StringComparison.Ordinal);
        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal(("code", "granted", "picked"), Field(line));
        Assert.EndsWith("on https://github.com:443", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(reply.Code, _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_for_a_login_the_page_does_not_match_or_without_one_releases_nothing()
    {
        var bank = AddLogin("web", "Bank", "dana", "bank-s3cret", "https://bank.example");
        _vault.SetTotp(_vault.EntryNameOf(bank.ToUpperInvariant())!, _base32Secret);
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var elsewhere = await link.CodeAsync(Code("https://github.com/", bank), Token);
        var none = await link.CodeAsync(Code("https://github.com/", github), Token);

        Assert.Equal((BrowserOutcome.Refused, string.Empty), (elsewhere?.Outcome, elsewhere?.Code));
        Assert.Equal((BrowserOutcome.Refused, string.Empty), (none?.Outcome, none?.Code));
    }

    [Fact]
    public async Task A_code_whose_line_cannot_be_written_is_refused()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        _vault.SetTotp(_vault.EntryNameOf(github.ToUpperInvariant())!, _base32Secret);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        _log.Log.Dispose();

        var reply = await link.CodeAsync(Code("https://github.com/", github), Token);

        Assert.NotEqual(BrowserOutcome.Done, reply?.Outcome);
        Assert.Empty(reply!.Code);
    }

    [Fact]
    public async Task A_login_switched_to_any_page_on_its_domain_is_listed_on_a_sibling_host_and_is_not_by_default()
    {
        var widened = AddLogin("web", "Shop", "dana", "s3cret", "https://login.shop.example");
        AddLogin("web", "Narrow", "dana", "s3cret", "https://admin.narrow.example");
        _vault.SetAnyPageOnDomain(_vault.EntryNameOf(widened.ToUpperInvariant())!, on: true);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var sibling = await link.ListAsync(List("https://www.shop.example/"), Token);
        var narrow = await link.ListAsync(List("https://www.narrow.example/"), Token);
        var otherScheme = await link.ListAsync(List("http://www.shop.example/"), Token);

        Assert.Equal(widened, Assert.Single(sibling!.Names).Uuid, ignoreCase: true);
        Assert.Equal("www.shop.example", sibling.Site);
        Assert.Empty(narrow!.Names);
        Assert.Empty(otherScheme!.Names);
    }

    [Fact]
    public async Task A_login_is_listed_on_the_sites_the_shared_sign_in_library_groups_with_its_own()
    {
        // quirks/shared-credentials.json groups envato.com with themeforest.net, and carries a2hosting.com to hosting.com one way.
        var envato = AddLogin("web", "Envato", "dana", "s3cret", "https://account.envato.com");
        var moved = AddLogin("web", "A2", "dana", "s3cret", "https://a2hosting.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var grouped = await link.ListAsync(List("https://themeforest.net/sign_in"), Token);
        var carried = await link.ListAsync(List("https://hosting.com/login"), Token);
        var backwards = await link.ListAsync(List("https://a2hosting.com/login"), Token);

        Assert.Equal(envato, Assert.Single(grouped!.Names).Uuid, ignoreCase: true);
        Assert.Equal(moved, Assert.Single(carried!.Names).Uuid, ignoreCase: true);
        Assert.Equal(moved, Assert.Single(backwards!.Names).Uuid, ignoreCase: true);
    }

    [Theory]
    [InlineData("{REF:P@I:BANK}")]
    [InlineData("kp:///web/Bank#password")]
    [InlineData("kp:///web/Bank?id=BANK#password")]
    public async Task A_password_that_is_a_reference_is_refused_from_a_browser(string sent)
    {
        var bank = AddLogin("web", "Bank", "dana", "bank-s3cret", "https://bank.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var saved = await link.SaveLoginAsync(Write("https://shop.example/signup", BrowserWrite.Save, "dana", sent.Replace("BANK", bank.ToUpperInvariant(), StringComparison.Ordinal)), Token);
        var listed = await link.ListAsync(List("https://shop.example/login"), Token);
        List<string> given = [];

        foreach (var name in listed!.Names)
        {
            var picked = await link.ReleaseAsync(Release("https://shop.example/login", name.Uuid), Token);
            given.AddRange(picked!.Logins.Select(login => login.Password));
        }

        Assert.DoesNotContain("bank-s3cret", given);
        Assert.Equal(BrowserOutcome.Refused, saved?.Outcome);
        Assert.Empty(listed.Names);
    }

    public static TheoryData<BrowserWrite, bool, string> ValuesRefusedFromABrowser()
    {
        TheoryData<BrowserWrite, bool, string> rows = [];
        string[] values = ["{REF:P@I:00000000000000000000000000000000}", "{ref:p@t:Bank}", "kp:///web/Bank#password", "kp://acme/prod/KEY", "x{REF:P@T:Bank}y", "{S:Recovery code}", "a{password}b", "{NOTES}", "{TOTP}", "{CMD:/made-up/}", @"\{REF:P@I:00000000000000000000000000000000\}", @"\{PASSWORD\}", "{GROUP}", "a%API_KEY%b"];

        foreach (var write in (BrowserWrite[])[BrowserWrite.Save, BrowserWrite.Automatic, BrowserWrite.Update, BrowserWrite.Choose, BrowserWrite.Draft])
        {
            foreach (var value in values)
            {
                rows.Add(write, true, value);

                if (write != BrowserWrite.Draft)
                {
                    rows.Add(write, false, value);
                }
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(ValuesRefusedFromABrowser))]
    public async Task A_username_or_password_that_is_a_reference_or_holds_a_placeholder_is_refused_in_every_write(BrowserWrite write, bool asUsername, string value)
    {
        var shop = AddLogin("web", "Shop", "dana", "kept", "https://shop.example");
        _fixture.Channel.AnswerLoginChoice = _ => new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.SaveNew, null);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var generated = write == BrowserWrite.Draft ? (await link.GenerateAsync(Generate("https://shop.example/"), Token))!.Generated : string.Empty;
        var before = _log.Lines().Count;

        var reply = await link.SaveLoginAsync(
            Write("https://shop.example/", write, asUsername ? value : "dana", write == BrowserWrite.Draft ? string.Empty : asUsername ? "pw" : value) with { Uuid = write == BrowserWrite.Update ? shop : string.Empty, Generated = generated },
            Token);

        Assert.Equal((BrowserOutcome.Refused, BrowserSaveReply.NotPlainText), (reply?.Outcome, reply?.Reason));
        Assert.Empty(_fixture.Channel.LoginChoicePrompts);
        var entry = Assert.Single(_vault.ReadEntries());
        Assert.Equal(("dana", "kept"), (entry.Username, entry.Password));
        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal((write switch { BrowserWrite.Update => "update", BrowserWrite.Draft => "draft", _ => "save" }, "denied", "invalid-request"), Field(line));
        Assert.DoesNotContain(value, line.GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    /// <summary>A character the vault can't keep is refused as that, whatever else the text holds, since it isn't a link or a command.</summary>
    [Theory]
    [InlineData(BrowserWrite.Save, "da\u0001na", "pw")]
    [InlineData(BrowserWrite.Automatic, "dana", "p\uFFFEw")]
    [InlineData(BrowserWrite.Update, "dana", "{PASS\u0001WORD}")]
    [InlineData(BrowserWrite.Choose, "dana", "p\u0001w")]
    [InlineData(BrowserWrite.Draft, "da\u0001na", "")]
    public async Task A_username_or_password_the_vault_can_t_store_is_refused_in_words_of_its_own(BrowserWrite write, string username, string password)
    {
        var shop = AddLogin("web", "Shop", "dana", "kept", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var generated = write == BrowserWrite.Draft ? (await link.GenerateAsync(Generate("https://shop.example/"), Token))!.Generated : string.Empty;

        var reply = await link.SaveLoginAsync(Write("https://shop.example/", write, username, password) with { Uuid = write == BrowserWrite.Update ? shop : string.Empty, Generated = generated }, Token);

        Assert.Equal((BrowserOutcome.Refused, BrowserSaveReply.NotStorable), (reply?.Outcome, reply?.Reason));
        Assert.Equal("kept", Assert.Single(_vault.ReadEntries()).Password);
        Assert.Equal("the username or password holds a character keypaste can't store, on https://shop.example:443", _log.Lines()[^1].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Half_an_emoji_sent_over_the_link_saves_nothing_and_never_another_text()
    {
        var shop = AddLogin("web", "Shop", "dana", "kept", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var updated = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Update, "dana", "p\uD83Dw") with { Uuid = shop }, Token);
        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "sam\uDE00", "pw"), Token);
        var mailed = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "sam", "pw") with { Email = "sam\uD83D@mail.example" }, Token);

        Assert.Equal((BrowserOutcome.Refused, BrowserSaveReply.NotStorable), (updated?.Outcome, updated?.Reason));
        Assert.Equal((BrowserOutcome.Refused, BrowserSaveReply.NotStorable), (saved?.Outcome, saved?.Reason));
        Assert.Equal(BrowserOutcome.Refused, mailed?.Outcome);
        var entry = Assert.Single(_vault.ReadEntries());
        Assert.Equal(("dana", "kept"), (entry.Username, entry.Password));
        Assert.Equal(BrowserOutcome.Done, (await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "sam", "\U0001F600"), Token))?.Outcome);
    }

    /// <summary>The page's rules here make about half of what the generator gives hold <c>%word%</c>, which keypaste refuses to save.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("password length=40 lower symbols")]
    public async Task A_password_made_for_a_page_is_never_one_keypaste_refuses_to_save(string? settings)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        for (var made = 0; made < OwnerPairings.GenerationsPerPairing; made++)
        {
            var reply = await link.GenerateAsync(Generate("https://shop.example/") with { Settings = settings, PasswordRules = "minlength: 40; maxlength: 40; required: lower; required: [%];" }, Token);

            Assert.Equal((BrowserOutcome.Done, 40), (reply?.Outcome, reply?.Password.Length));
            Assert.False(KeePassPlaceholders.StandsForAnotherValue(reply!.Password));
        }
    }

    public static TheoryData<BrowserWrite, string, string?> PagesWithNoWebAddress()
    {
        TheoryData<BrowserWrite, string, string?> rows = [];

        foreach (var write in Enum.GetValues<BrowserWrite>())
        {
            foreach (var address in (string[])["cmd://made-up", "CMD://made-up/x", "javascript:made-up", "file:///made-up", "https://{PASSWORD}.shop.example/", "https://shop.example@cmd://made-up"])
            {
                rows.Add(write, address, null);
                rows.Add(write, "https://shop.example/", address);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(PagesWithNoWebAddress))]
    public async Task No_write_takes_a_page_or_form_address_that_is_not_http_or_https(BrowserWrite write, string page, string? form)
    {
        var shop = AddLogin("web", "Shop", "dana", "kept", "https://shop.example");
        _fixture.Channel.AnswerLoginChoice = _ => new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.SaveNew, null);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var generated = write == BrowserWrite.Draft ? (await link.GenerateAsync(Generate("https://shop.example/"), Token))!.Generated : string.Empty;

        var reply = await link.SaveLoginAsync(
            Write(page, write, "sam", write == BrowserWrite.Draft ? string.Empty : "pw") with { SubmitUrl = form, Uuid = write == BrowserWrite.Update ? shop : string.Empty, Generated = generated },
            Token);

        Assert.NotEqual(BrowserOutcome.Done, reply?.Outcome);
        Assert.Equal("https://shop.example", Assert.Single(_vault.ReadEntries()).Url);
        Assert.Equal(NewLoginPage.None, NewLoginPage.Of(form ?? page));
    }

    [Theory]
    [InlineData(BrowserWrite.Save)]
    [InlineData(BrowserWrite.Choose)]
    public async Task A_new_login_keeps_only_the_origin_of_the_tabs_address(BrowserWrite write)
    {
        AddLogin("web", "Shop", "dana", "kept", "https://shop.example");
        _fixture.Channel.AnswerLoginChoice = _ => new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.SaveNew, null);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var reply = await link.SaveLoginAsync(Write("https://shop.example/cmd://made-up?next=cmd://made-up#{CMD:/made-up/}", write, "sam", "pw") with { SubmitUrl = "https://form.example/cmd://made-up" }, Token);

        Assert.Equal(BrowserOutcome.Done, reply?.Outcome);
        Assert.Equal("https://shop.example", Assert.Single(_vault.ReadEntries(), entry => entry.Username == "sam").Url);
    }

    [Fact]
    public async Task A_generated_password_that_holds_a_placeholder_is_refused_in_a_draft()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        using var value = new SecretBuffer();
        value.Append("a{NOTES}b");
        var id = _vault.KeepGeneratedForBrowser(value, "laptop");
        _vault.Save();
        owner.Pairings.Generated("laptop", "https://shop.example:443", id, VaultIdentity.Of(_directory, VaultPath).Key, _fixture.Clock.GetUtcNow());

        var reply = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Draft, "dana") with { Generated = id }, Token);

        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
        Assert.Empty(_vault.ReadEntries());
        Assert.Equal(("draft", "denied", "invalid-request"), Field(_log.Lines()[^1]));
    }

    [Theory]
    [InlineData("p{x}w")]
    [InlineData("{\"k\":1}${HOME}")]
    [InlineData("{REF:")]
    [InlineData("see kp:///web/Bank#password")]
    public async Task A_password_with_braces_or_a_link_in_its_text_saves_and_fills_as_it_was_typed(string typed)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "dana", typed), Token);
        var picked = await link.ReleaseAsync(Release("https://shop.example/", saved!.Uuid), Token);

        Assert.Equal(BrowserOutcome.Done, saved.Outcome);
        Assert.Equal(typed, Assert.Single(picked!.Logins).Password);
    }

    [Fact]
    public async Task A_password_wrapped_in_escaped_braces_around_plain_text_saves()
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "dana", @"\{x\}"), Token);

        Assert.Equal(BrowserOutcome.Done, saved?.Outcome);
        Assert.Equal(@"\{x\}", Assert.Single(_vault.ReadEntries()).Password);
    }

    [Fact]
    public async Task A_reference_the_person_made_still_fills_with_its_source_s_value()
    {
        var main = AddLogin("web", "Main", "dana", "main-s3cret", "https://main.example");
        var shop = AddLogin("web", "Shop", $"{{REF:U@I:{main.ToUpperInvariant()}}}", $"{{REF:P@I:{main.ToUpperInvariant()}}}", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var picked = await link.ReleaseAsync(Release("https://shop.example/", shop), Token);

        var login = Assert.Single(picked!.Logins);
        Assert.Equal(("dana", "main-s3cret"), (login.Login, login.Password));
    }

    [Theory]
    [InlineData("dana", "kp:///web/Bank#password")]
    [InlineData("dana", "kp:///web/Bank")]
    [InlineData("kp:///web/Bank#password", "shop-s3cret")]
    [InlineData("{PASSWORD}", "kp:///web/Bank#password")]
    [InlineData("dana", "{S:Link}")]
    [InlineData("dana", "{REF:P@I:MIDDLE}")]
    [InlineData("dana", "kp:///web/Bank?id=00000000000000000000000000000000#password")]
    [InlineData("dana", "{REF:P@I:TRASHED}")]
    [InlineData("dana", "kp:///web/Trashed?id=TRASHED#password")]
    public async Task A_fill_follows_no_reference_without_the_id_of_one_live_item(string username, string password)
    {
        AddLogin("web", "Bank", "dana", "bank-s3cret", "https://bank.example");
        var middle = AddLogin("web", "Middle", "dana", "kp:///web/Bank#password", "https://middle.example");
        var trashed = AddLogin("web", "Trashed", "dana", "bank-s3cret", "https://trashed.example");
        string Named(string value) => value.Replace("MIDDLE", middle.ToUpperInvariant(), StringComparison.Ordinal).Replace("TRASHED", trashed.ToUpperInvariant(), StringComparison.Ordinal);
        var shop = AddLogin("web", "Shop", Named(username), Named(password), "https://shop.example");
        _vault.SetFields(_vault.EntryNameOf(shop.ToUpperInvariant())!, [new FieldWrite("Link", "kp:///web/Bank#password")]);
        _vault.RemoveEntry(new EntryName("web", "Trashed"), out _);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var picked = await link.ReleaseAsync(Release("https://shop.example/", shop), Token);

        Assert.Equal(BrowserOutcome.Refused, picked!.Outcome);
        Assert.Empty(picked.Logins);
        Assert.DoesNotContain("Bank", picked.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("Middle", picked.Reason, StringComparison.Ordinal);
        Assert.Equal(("fill", "denied", "unfillable"), Field(_log.Lines()[^1]));
    }

    [Fact]
    public async Task A_fill_a_reference_by_folder_and_title_stops_says_to_type_the_value_itself()
    {
        AddLogin("web", "Bank", "dana", "bank-s3cret", "https://bank.example");
        var shop = AddLogin("web", "Shop", "dana", "kp:///web/Bank#password", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        await link.ReleaseAsync(Release("https://shop.example/", shop), Token);

        Assert.Contains("type its value in keypaste", _log.Lines()[^1].GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fill_follows_a_reference_by_its_item_s_id_whatever_folder_and_title_it_gives()
    {
        var bank = AddLogin("web", "Bank", "dana", "bank-s3cret", "https://bank.example");
        var shop = AddLogin("web", "Shop", "dana", $"kp:///old/Name?id={bank.ToUpperInvariant()}#password", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var picked = await link.ReleaseAsync(Release("https://shop.example/", shop), Token);

        Assert.Equal("bank-s3cret", Assert.Single(picked!.Logins).Password);
    }

    [Theory]
    [InlineData("kp:///web/Bank#totp")]
    [InlineData("kp:///web/Bank?id=BANK#totp")]
    [InlineData("{REF:P@I:BANK}")]
    public async Task A_one_time_code_fill_follows_no_reference(string otp)
    {
        var bank = AddLogin("web", "Bank", "dana", _base32Secret, "https://bank.example");
        _vault.SetTotp(new EntryName("web", "Bank"), _base32Secret);
        _vault.Save();
        var shop = AddLogin("web", "Shop", "dana", "shop-s3cret", "https://shop.example");
        EditElsewhere(database => database.RootGroup.GetEntries(true).Single(found => found.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == "Shop")
            .Strings.Set("otp", new KeePassLib.Security.ProtectedString(true, otp.Replace("BANK", bank.ToUpperInvariant(), StringComparison.Ordinal))));
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var code = await link.CodeAsync(Code("https://shop.example/", shop), Token);

        Assert.Equal((BrowserOutcome.Refused, string.Empty), (code!.Outcome, code.Code));
    }

    [Theory]
    [InlineData(BrowserWrite.Save)]
    [InlineData(BrowserWrite.Automatic)]
    [InlineData(BrowserWrite.Choose)]
    public async Task A_new_login_keeps_the_email_sent_with_it_in_a_plain_email_field_and_the_log_does_not(BrowserWrite write)
    {
        if (write == BrowserWrite.Choose)
        {
            AddLogin("web", "Shop", "someone", "kept", "https://shop.example");
        }

        _fixture.Channel.AnswerLoginChoice = _ => new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.SaveNew, null);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", write, "dana", "pw-one") with { Email = "dana@mail.example" }, Token);

        Assert.Equal((BrowserOutcome.Done, ("dana", "pw-one")), (saved!.Outcome, LoginOf(saved.Uuid)));
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        var name = reopened.EntryNameOf(saved.Uuid.ToUpperInvariant())!;
        var field = Assert.Single(reopened.Fields(name)!);
        Assert.Equal((KindFieldNames.Email, false, FieldType.Email), (field.Name, field.IsProtected, field.Type));
        Assert.Equal("dana@mail.example", reopened.ReadField(name, KindFieldNames.Email));
        Assert.DoesNotContain("mail.example", _log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("own@mail.example")]
    public async Task A_draft_that_becomes_the_login_gets_the_email_only_where_it_has_none_and_undo_takes_both_back(string? held)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var (draft, password) = await DraftAsync(link, string.Empty);
        var name = _vault.EntryNameOf(draft.ToUpperInvariant())!;

        if (held is not null)
        {
            _vault.SetFields(name, [new FieldWrite("email", held)]);
            _vault.Save();
        }

        var revisions = _vault.ReadHistory(name)!.Count;

        var saved = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "dana", password) with { Email = "dana@mail.example" }, Token);

        Assert.Equal((BrowserOutcome.Done, draft), (saved!.Outcome, saved.Uuid));
        Assert.Equal(("dana", password), LoginOf(draft));
        Assert.Equal(revisions + 1, _vault.ReadHistory(name)!.Count);
        var field = Assert.Single(_vault.Fields(name)!);
        Assert.Equal((held is null ? KindFieldNames.Email : "email", held ?? "dana@mail.example"), (field.Name, _vault.ReadField(name, field.Name)));

        var undone = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Undo) with { Uuid = draft }, Token);

        Assert.Equal(BrowserOutcome.Done, undone?.Outcome);
        Assert.Equal((string.Empty, password), LoginOf(draft));
        Assert.Equal(held is null ? [] : new[] { "email" }, _vault.Fields(name)!.Select(kept => kept.Name));
    }

    [Fact]
    public async Task An_update_the_person_chose_keeps_no_email()
    {
        var shop = AddLogin("web", "Shop", "dana", "old", "https://shop.example");
        _fixture.Channel.AnswerLoginChoice = _ => new LoginChoiceAnswer(ApprovalAnswer.ApprovedOnce, LoginChoiceAction.Update, shop);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var updated = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Choose, "dana", "new") with { Email = "dana@mail.example" }, Token);

        Assert.Equal((BrowserOutcome.Done, ("dana", "new")), (updated!.Outcome, LoginOf(shop)));
        Assert.Empty(_vault.Fields(_vault.EntryNameOf(shop.ToUpperInvariant())!)!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("dana")]
    [InlineData("dana@mail")]
    [InlineData("dana@.example")]
    [InlineData("dana@mail.")]
    [InlineData("@mail.example")]
    [InlineData("dana@mail@mail.example")]
    [InlineData("dana @mail.example")]
    [InlineData("dana@mail.example\n")]
    [InlineData("{NOTES}@mail.example")]
    [InlineData("dana@mail.example{")]
    [InlineData("kp:///dana@mail.example/Bank#password")]
    [InlineData("dana%API_KEY%@mail.example")]
    [InlineData("dana\uFFFE@mail.example")]
    public async Task What_is_not_an_email_address_saves_nothing(string email)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Save, "dana", "pw-one") with { Email = email }, Token);

        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
        Assert.Empty(_vault.ReadEntries());
        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal(("save", "denied", "invalid-request"), Field(line));
        Assert.Equal("the email sent with the login isn't an email address, on https://shop.example:443", line.GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData("dana@mail.example", null, BrowserOutcome.Refused)]
    [InlineData("Dana@Mail.example", null, BrowserOutcome.Refused)]
    [InlineData("sam", "dana@mail.example", BrowserOutcome.Refused)]
    [InlineData("other@mail.example", null, BrowserOutcome.Done)]
    public async Task A_login_is_not_saved_by_itself_beside_one_whose_email_field_holds_its_username_or_email(string username, string? email, BrowserOutcome outcome)
    {
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var first = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", "pw-one") with { Email = "dana@mail.example" }, Token);

        var second = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, username, "pw-two") with { Email = email }, Token);

        Assert.Equal((BrowserOutcome.Done, outcome), (first!.Outcome, second!.Outcome));
        Assert.Equal(outcome == BrowserOutcome.Done ? 2 : 1, _vault.ReadEntries().Count);
    }

    [Fact]
    public async Task A_login_is_not_saved_by_itself_beside_one_whose_email_is_held_as_a_reference()
    {
        var shop = AddLogin("web", "Shop", "sam", "kept", "https://shop.example");
        _vault.SetFields(_vault.EntryNameOf(shop.ToUpperInvariant())!, [new FieldWrite("email", "{REF:U@I:00000000000000000000000000000000}")]);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var reply = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana@mail.example", "pw-one"), Token);

        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
    }

    [Theory]
    [InlineData("Dana@Mail.example", BrowserOutcome.Refused)]
    [InlineData("other@mail.example", BrowserOutcome.Done)]
    public async Task A_login_is_not_saved_by_itself_beside_one_whose_username_is_its_email(string held, BrowserOutcome outcome)
    {
        AddLogin("web", "Shop", held, "kept", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var reply = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Automatic, "dana", "pw-one") with { Email = "dana@mail.example" }, Token);

        Assert.Equal(outcome, reply?.Outcome);
        Assert.Equal(outcome == BrowserOutcome.Done ? 2 : 1, _vault.ReadEntries().Count);
    }

    [Theory]
    [InlineData(FieldType.OneTimeCode, _base32Secret, true)]
    [InlineData(FieldType.OneTimeCode, "", false)]
    [InlineData(FieldType.Secret, _base32Secret, false)]
    public async Task A_list_marks_a_login_whose_code_is_in_a_field_typed_so_as_its_code_fill_finds_it(FieldType type, string value, bool marked)
    {
        var shop = AddLogin("web", "Shop", "dana", "pw", "https://shop.example");
        _vault.SetFields(_vault.EntryNameOf(shop.ToUpperInvariant())!, [new FieldWrite("Site code", value, true, type)]);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://shop.example/login"), Token);
        var code = await link.CodeAsync(Code("https://shop.example/login", shop), Token);

        Assert.Equal(marked, Assert.Single(listed!.Names).HasCode);
        Assert.Equal(marked ? BrowserOutcome.Done : BrowserOutcome.Refused, code!.Outcome);
    }

    [Theory]
    [InlineData("otp", _base32Secret, true)]
    [InlineData("otp", "not a seed", true)]
    [InlineData("otp", "", false)]
    [InlineData("TOTP Seed", _base32Secret, true)]
    [InlineData("TimeOtp-Secret-Base32", _base32Secret, true)]
    [InlineData("TimeOtp-Secret-Hex", "31323334353637383930", true)]
    [InlineData("Recovery code", "1234", false)]
    public async Task A_list_marks_a_login_that_may_have_a_one_time_code_and_says_nothing_of_the_code(string field, string value, bool marked)
    {
        var shop = AddLogin("web", "Shop", "dana", "pw", "https://shop.example");
        var name = _vault.EntryNameOf(shop.ToUpperInvariant())!;
        _vault.SetFieldsUnchecked(name, [new FieldWrite(field, value, true)]);
        _vault.Save();
        AddLogin("web", "Shop plain", "sam", "pw", "https://shop.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var listed = await link.ListAsync(List("https://shop.example/login"), Token);

        Assert.Equal([("Shop", marked), ("Shop plain", false)], listed!.Names.Select(login => (login.Title, login.HasCode)).Order());
        using var code = _vault.ReadTotp(name, out _);
        Assert.True(marked || code is null);
        Assert.Equal("listed 2 login(s) by name, no password, on https://shop.example:443; marked those that may have a one-time code", Assert.Single(_log.Lines().Skip(before)).GetProperty("reason").GetString());
    }

    private static (string?, string?, string?) Field(System.Text.Json.JsonElement line) =>
        (line.GetProperty("args").GetProperty("field").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString());

    private BrowserSaveRequest Write(string url, BrowserWrite write, string username = "", string password = "") =>
        new("laptop", _key, url, write) { Username = username, Password = password, Vault = VaultPath, Session = "session-one" };

    /// <summary>Keeps a draft login on shop.example with a password keypaste generated for it.</summary>
    private async Task<(string Uuid, string Password)> DraftAsync(BrowserLink link, string username)
    {
        var made = (await link.GenerateAsync(Generate("https://shop.example/"), Token))!;
        var draft = await link.SaveLoginAsync(Write("https://shop.example/", BrowserWrite.Draft, username) with { Generated = made.Generated }, Token);
        Assert.Equal(BrowserOutcome.Done, draft?.Outcome);
        return (draft!.Uuid, made.Password);
    }

    /// <summary>The username and password of the item with this id.</summary>
    private (string Username, string Password) LoginOf(string uuid)
    {
        var entry = _vault.ReadEntries().Single(entry => string.Equals(entry.Uuid, uuid, StringComparison.OrdinalIgnoreCase));
        return (entry.Username, entry.Password);
    }

    /// <summary>Adds dana's login at an address that may read its HOST field.</summary>
    private void AddLoginWithHost(string address, string host)
    {
        AddLogin(string.Empty, "Shop", "dana", "kept", address);
        Assert.True(_vault.SetFields(new EntryName(string.Empty, "Shop"), [new FieldWrite("HOST", host)]));
        _vault.Save();
    }

    private BrowserGenerateRequest Choose(string url) => Generate(url) with { Settings = "password length=20 upper lower digits symbols" };

    private BrowserGenerateRequest Used(string url, string id) => Generate(url) with { Used = id };

    private BrowserGenerateRequest Generate(string url) => new("laptop", _key, url) { Vault = VaultPath, Session = "session-one" };

    private BrowserCodeRequest Code(string url, string item) => new("laptop", _key, url, item) { Vault = VaultPath, Session = "session-one" };
}
