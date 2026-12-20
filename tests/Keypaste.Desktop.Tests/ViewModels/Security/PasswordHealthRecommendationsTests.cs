using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Recommendations;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>
/// Weak, reused and expired passwords are listed under Settings by item and never by
/// value, counted quietly, checked against the session's clock, and a dismissal is remembered.
/// </summary>
[Trait("Level", "Integration")]
public sealed class PasswordHealthRecommendationsTests : IDisposable
{
    private const string _weak = "hunter2";
    private const string _shared = "k8Fq!2vZ#pL9xR4m@Tw7";
    private const string _strong = "Vq7#tR2p!Lx9@mZ4wK8$bN3e";
    private const string _alsoStrong = "Jd4%nW8s^Hc2*Ty6&Qb9";
    private const string _replacement = "Rt5&kM9w!Zp2#Lc7^Hy4";
    private const string _otherReplacement = "Gb8@xQ3v%Nf6!Wk1*Ps9";

    private static readonly EntryName _mail = new("services", "Mail");
    private static readonly EntryName _forum = new("services", "Forum");
    private static readonly EntryName _shop = new("services", "Shop");
    private static readonly EntryName _cloud = new("services", "Cloud");
    private static readonly EntryName _bank = new("services", "Bank");

    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;

    public PasswordHealthRecommendationsTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            Add(vault, _mail, _weak);
            Add(vault, _forum, _shared);
            Add(vault, _shop, _shared);
            Add(vault, _cloud, _strong);
            vault.SetExpiryUnchecked(_cloud, AppClock.Start.AddDays(-1));

            // Past by the computer's clock and not by the session's, so a check that read the wrong clock lists it.
            Add(vault, _bank, _alsoStrong);
            vault.SetExpiryUnchecked(_bank, AppClock.Start.AddDays(30));

            Add(vault, new EntryName("services", "Deleted"), _shared);
            vault.RemoveEntry(new EntryName("services", "Deleted"), out _);
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        Unlock();
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task Unlocking_lists_each_weak_reused_and_expired_item_and_counts_them_quietly_on_settings()
    {
        using var shell = Shell();
        await shell.Recommendations.Checking;
        var rows = shell.Recommendations.Passwords;

        Assert.Equal(
            [("Cloud", "Expired item"), ("Forum", "Reused password"), ("Mail", "Weak password"), ("Shop", "Reused password")],
            rows.Select(row => (row.Entry, row.Problem)));
        Assert.All(rows, row => Assert.Equal("Needs review", row.StateLabel));
        Assert.StartsWith("on Cloud, whose expiry date ", rows[0].Where, StringComparison.Ordinal);
        Assert.EndsWith(" has passed", rows[0].Where, StringComparison.Ordinal);
        Assert.Equal("on Forum, also on Shop", rows[1].Where);
        Assert.Equal("Also on Shop", rows[1].Detail);
        Assert.StartsWith("Expired ", rows[0].Detail, StringComparison.Ordinal);
        Assert.Equal("services/Cloud", rows[0].EntryPath);
        Assert.Equal("on Mail, short or predictable enough to be guessed", rows[2].Where);
        Assert.Equal("on Shop, also on Forum", rows[3].Where);
        Assert.Equal("Weak password on Mail, short or predictable enough to be guessed, needs review", rows[2].Description);

        // Forum and Shop share one password, which Security counts and lists as one finding (210).
        Assert.Equal("3", Settings(shell).Count);
        Assert.Equal(
            [("Reused", "Password used by 2 logins"), ("Weak", "Mail"), ("Expired", "Cloud")],
            shell.Recommendations.FindingRows.Select(finding => (finding.Kind, finding.Title)));
        Assert.Null(shell.Notice);
        Assert.Empty(shell.Toasts.Shown);
    }

    [Fact]
    public async Task No_row_and_no_stored_dismissal_holds_a_password_or_a_title()
    {
        using (var shell = Shell())
        {
            await shell.Recommendations.Checking;

            var surfaced = shell.Recommendations.Passwords
                .SelectMany(row => new[] { row.Entry, row.Problem, row.Where, row.Description, row.StateLabel, row.Finding.ToString(), row.Finding.Key })
                .ToList();

            Assert.All(surfaced, text => Assert.DoesNotContain(new[] { _weak, _shared, _strong, _alsoStrong }, value => text.Contains(value, StringComparison.Ordinal)));

            foreach (var row in shell.Recommendations.Passwords.ToList())
            {
                ((IAsyncRelayCommand)row.DismissCommand).Press();
            }

            Assert.Equal(string.Empty, Settings(shell).Count);
        }

        var stored = File.ReadAllText(KeypasteHome.RecommendationsPath(_fixture.Home));
        foreach (var text in new[] { _weak, _shared, _strong, _alsoStrong, "Mail", "Forum", "Shop", "Cloud", "password", "weak", "reused" })
        {
            Assert.DoesNotContain(text, stored, StringComparison.Ordinal);
        }
    }

    /// <summary>A weak password's dismissal leaves its item out of Security's checks in the vault, where KeePassXC reads it too, rather than on this machine.</summary>
    [Fact]
    public async Task A_dismissed_weak_password_leaves_its_item_out_of_the_checks_in_the_vault_and_review_again_puts_it_back()
    {
        using (var shell = Shell())
        {
            await shell.Recommendations.Checking;

            var weak = shell.Recommendations.Passwords.Single(row => row.Finding.Entry == _mail);
            Assert.Equal("Leave out of checks", weak.DismissLabel);
            Assert.Contains("all of Security's checks", weak.DismissTip, StringComparison.Ordinal);
            Assert.Equal("Dismiss", shell.Recommendations.Passwords.First(row => row.Finding.Problem == PasswordProblem.Reused).DismissLabel);

            ((IAsyncRelayCommand)weak.DismissCommand).Press();

            Assert.Equal("2", Settings(shell).Count);
            Assert.DoesNotContain(shell.Recommendations.Passwords, row => row.Finding.Entry == _mail);
            Assert.Equal("Mail", Assert.Single(shell.Recommendations.LeftOutItems).Entry);
            Assert.True(_session.Unlocked!.ReadExclusions(_mail)!.LeftOutOfChecks);

            // Its row counts one item as one.
            Assert.Equal("1 item", shell.Recommendations.FindingRows.Single(row => row.Key == "left-out").Title);
        }

        Assert.False(File.Exists(KeypasteHome.RecommendationsPath(_fixture.Home)));
        _session.Lock(VaultLockReason.Manual);
        Unlock();

        using var again = Shell();
        await again.Recommendations.Checking;
        var leftOut = Assert.Single(again.Recommendations.LeftOutItems);
        Assert.Equal(_mail, leftOut.Item.Entry with { Uuid = null });
        Assert.Equal("2", Settings(again).Count);

        leftOut.PutBackCommand.Press();

        Assert.Equal("3", Settings(again).Count);
        Assert.Empty(again.Recommendations.LeftOutItems);
        Assert.False(_session.Unlocked!.ReadExclusions(_mail)!.LeftOutOfChecks);
    }

    /// <summary>
    /// A weak password an earlier keypaste dismissed on this machine moves onto its item once and stays dismissed; another computer's own
    /// dismissal of the same item finds it already left out and adds nothing. Other kinds of dismissal stay on this machine.
    /// </summary>
    [Fact]
    public async Task A_weak_password_an_earlier_keypaste_dismissed_moves_onto_its_item_once_and_stays_dismissed()
    {
        var vault = _session.Identity!.Key;
        var mail = _session.Unlocked!.EntryUuid(_mail)!;
        var forum = _session.Unlocked!.EntryUuid(_forum)!;
        var path = KeypasteHome.RecommendationsPath(_fixture.Home);
        File.WriteAllText(path, $$"""
            {"dismissed":[
              {"vault":"{{vault}}","entry":"{{mail}}","kind":"password","key":"weak"},
              {"vault":"{{vault}}","entry":"{{forum}}","kind":"password","key":"reused"}]}
            """);

        using (var shell = Shell())
        {
            await shell.Recommendations.Checking;

            Assert.Equal("Mail", Assert.Single(shell.Recommendations.LeftOutItems).Entry);
            Assert.Equal(
                "Weak passwords you dismissed before now leave their items out of all of Security's checks, their reused and expired findings too: Mail. Put any of them back under Left out of checks.",
                shell.Recommendations.Message);
            Assert.True(shell.Recommendations.Passwords.Single(row => row.Finding.Entry == _forum).IsDismissed);
            Assert.True(_session.Unlocked!.ReadExclusions(_mail)!.LeftOutOfChecks);
            Assert.Single(_session.Unlocked!.ReadHistory(_mail)!);
        }

        Assert.True(RecommendationDismissals.TryLoad(path, out var kept));
        var key = RecommendationDismissals.KeyOf(_session.Unlocked);
        CheckedItem mailItem = new(_mail, mail, LeftOut: true);
        Assert.Empty(kept.WeakPasswordDismissals([mailItem], vault, key));
        Assert.True(kept.IsDismissed(new Dismissal(vault, forum, RecommendationDismissals.Password, "reused"), key));

        // The same dismissal as another computer's file holds it, met once the item is already left out.
        File.WriteAllText(path, $$"""{"dismissed":[{"vault":"{{vault}}","entry":"{{mail}}","kind":"password","key":"weak"}]}""");

        using (var again = Shell())
        {
            await again.Recommendations.Checking;

            Assert.Single(again.Recommendations.LeftOutItems);
            Assert.Equal(string.Empty, again.Recommendations.Message);
            Assert.Single(_session.Unlocked!.ReadHistory(_mail)!);
        }

        Assert.True(RecommendationDismissals.TryLoad(path, out var after));
        Assert.Empty(after.WeakPasswordDismissals([mailItem], vault, key));
    }

    [Fact]
    public async Task A_dismissed_expiry_is_listed_again_once_a_new_expiry_passes()
    {
        using var shell = Shell();
        await shell.Recommendations.Checking;
        shell.Recommendations.Passwords.Single(row => row.Finding.Problem == PasswordProblem.Expired).DismissCommand.Press();
        Assert.Equal("2", Settings(shell).Count);

        var vault = _session.Unlocked!;
        vault.SetExpiryUnchecked(_cloud, AppClock.Start.AddHours(-1));
        vault.Save();
        shell.Recommendations.Check();
        await shell.Recommendations.Checking;

        var expired = shell.Recommendations.Passwords.Single(row => row.Finding.Problem == PasswordProblem.Expired);
        Assert.True(expired.NeedsReview);
        Assert.Equal("3", Settings(shell).Count);
    }

    [Fact]
    public async Task An_expiry_that_passes_while_unlocked_is_listed_with_no_save()
    {
        _session.Unlocked!.SetExpiryUnchecked(_bank, AppClock.Start.AddMinutes(2));
        using var shell = Shell();
        await shell.Recommendations.Checking;
        Assert.DoesNotContain(shell.Recommendations.Passwords, row => row.Finding.Entry == _bank);

        _clock.Advance(TimeSpan.FromMinutes(3));
        await shell.Recommendations.Checking;

        var expired = Assert.Single(shell.Recommendations.Passwords, row => row.Finding.Entry == _bank);
        Assert.Equal(PasswordProblem.Expired, expired.Finding.Problem);
        Assert.Equal("4", Settings(shell).Count);
    }

    [Fact]
    public void Disposing_stops_the_recheck_an_expiry_still_to_come_armed()
    {
        var before = _clock.PendingTimers;
        var check = new RecommendationsViewModel(_session, _fixture.Home);
        Assert.Equal(before + 1, _clock.PendingTimers);

        check.Dispose();

        Assert.Equal(before, _clock.PendingTimers);
    }

    [Fact]
    public async Task Replacing_a_weak_or_reused_password_takes_its_rows_off_the_list()
    {
        using var shell = Shell();
        await shell.Recommendations.Checking;
        var vault = _session.Unlocked!;

        vault.UpdateEntry(vault.Find(_mail)! with { Password = _replacement });
        vault.UpdateEntry(vault.Find(_shop)! with { Password = _otherReplacement });
        vault.Save();
        shell.Recommendations.Check();
        await shell.Recommendations.Checking;

        Assert.Equal([("Cloud", "Expired item")], shell.Recommendations.Passwords.Select(row => (row.Entry, row.Problem)));
        Assert.Equal("1", Settings(shell).Count);
    }

    [Fact]
    public async Task Open_item_shows_the_item_selected_in_its_group_found_by_its_uuid_after_a_rename()
    {
        using var shell = Shell();
        await shell.Recommendations.Checking;
        shell.Current = Destinations.Of(DestinationKind.Settings);
        var weak = shell.Recommendations.Passwords.Single(row => row.Finding.Entry == _mail);

        Assert.Equal(OrganizeOutcome.Renamed, _session.Unlocked!.RenameEntry(_mail, "Mailbox", out var renamed));

        weak.OpenCommand.Press();

        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Equal(DestinationKind.Entries, shell.Current.Kind);
        Assert.Equal(renamed, entries.Selected?.Name);
        Assert.Equal("weak", weak.Finding.Key);
    }

    [Fact]
    public async Task Open_item_says_so_when_the_item_has_left_the_vault()
    {
        using var shell = Shell();
        await shell.Recommendations.Checking;
        shell.Current = Destinations.Of(DestinationKind.Settings);
        var weak = shell.Recommendations.Passwords.Single(row => row.Finding.Entry == _mail);

        _session.Unlocked!.RemoveEntry(_mail, out _);
        weak.OpenCommand.Press();

        Assert.Equal(DestinationKind.Settings, shell.Current.Kind);
        Assert.Equal("Mail is no longer in this vault. Check the list, then try again.", shell.Recommendations.Message);
    }

    private static void Add(Vault vault, EntryName name, string password) =>
        vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Password = password });

    private static NavItem Settings(ShellViewModel shell) =>
        shell.SecurityPlace;

    private ShellViewModel Shell() =>
        new(_session, _fixture.Home, authority: null, clock: _clock, post: null);

    private void Unlock()
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }
}
