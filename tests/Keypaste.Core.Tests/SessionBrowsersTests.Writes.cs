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
        var drafted = await link.SaveLoginAsync(Write("https://shop.example/signup", BrowserWrite.Draft, "dana") with { Generated = generated!.Generated }, Token);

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
        string[] values = ["{REF:P@I:00000000000000000000000000000000}", "{ref:p@t:Bank}", "kp:///web/Bank#password", "kp://acme/prod/KEY", "x{REF:P@T:Bank}y", "{S:Recovery code}", "a{password}b", "{NOTES}", "{TOTP}", "{CMD:/made-up/}", @"\{REF:P@I:00000000000000000000000000000000\}", @"\{PASSWORD\}"];

        foreach (var write in (BrowserWrite[])[BrowserWrite.Save, BrowserWrite.Update, BrowserWrite.Choose, BrowserWrite.Draft])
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

        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
        Assert.Empty(_fixture.Channel.LoginChoicePrompts);
        var entry = Assert.Single(_vault.ReadEntries());
        Assert.Equal(("dana", "kept"), (entry.Username, entry.Password));
        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal((write switch { BrowserWrite.Update => "update", BrowserWrite.Draft => "draft", _ => "save" }, "denied", "invalid-request"), Field(line));
        Assert.DoesNotContain(value, line.GetProperty("reason").GetString(), StringComparison.Ordinal);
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

        Assert.Contains("type the value itself in keypaste", _log.Lines()[^1].GetProperty("reason").GetString(), StringComparison.Ordinal);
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

    private static (string?, string?, string?) Field(System.Text.Json.JsonElement line) =>
        (line.GetProperty("args").GetProperty("field").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString());

    private BrowserSaveRequest Write(string url, BrowserWrite write, string username = "", string password = "") =>
        new("laptop", _key, url, write) { Username = username, Password = password, Vault = VaultPath, Session = "session-one" };

    private BrowserGenerateRequest Choose(string url) => Generate(url) with { Settings = "password length=20 upper lower digits symbols" };

    private BrowserGenerateRequest Used(string url, string id) => Generate(url) with { Used = id };

    private BrowserGenerateRequest Generate(string url) => new("laptop", _key, url) { Vault = VaultPath, Session = "session-one" };

    private BrowserCodeRequest Code(string url, string item) => new("laptop", _key, url, item) { Vault = VaultPath, Session = "session-one" };
}
