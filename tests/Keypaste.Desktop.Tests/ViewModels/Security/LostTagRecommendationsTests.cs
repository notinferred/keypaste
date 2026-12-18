using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>
/// A project tag another app dropped while changing the entry is listed under
/// Settings and counted quietly, goes back only after the person has seen what it reaches, and a
/// dismissal is remembered; a tag removed in keypaste is not listed.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LostTagRecommendationsTests : IDisposable
{
    private const string _oldValue = "sk_live_APP_LOST_TAG_old";
    private const string _newValue = "sk_live_APP_LOST_TAG_new";

    // Strong and used once, so no password finding joins the dropped tag on the list.
    private const string _webLogin = "web-login-H3t8Kw6Q";

    private static readonly EntryName _billing = new("services", "Billing");
    private static readonly EntryName _web = new("services", "Web");
    private static readonly DateTime _dropped = new(2030, 1, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;

    public LostTagRecommendationsTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = _billing.GroupPath, Title = _billing.Title, Password = _oldValue });
            Assert.True(vault.SetFields(_billing, [new FieldWrite("STRIPE_SECRET_KEY", _oldValue)]));
            Assert.True(vault.AddTag(_billing, "env:billing:prod"));
            vault.AddEntry(new VaultEntry { GroupPath = _web.GroupPath, Title = _web.Title, Password = _webLogin });
            Assert.True(vault.AddTag(_web, "env:web"));
            Assert.True(vault.RemoveTags(_web, ["env:web"]));
            vault.Save();
        }

        ForeignEdit.Apply(_fixture.Path_, TempVault.Password, _billing.Title, _dropped, entry =>
        {
            entry.Tags = [];
            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, _newValue));
        });

        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        Unlock();
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task Unlocking_lists_the_tag_another_app_dropped_and_counts_it_quietly_on_settings()
    {
        using var shell = Shell();
        await shell.Recommendations.Checking;

        var lost = Assert.Single(shell.Recommendations.LostTags);
        Assert.Equal("env:billing:prod", lost.Tag);
        Assert.Equal("Needs review", lost.StateLabel);
        Assert.StartsWith("dropped from Billing in a change saved ", lost.Where, StringComparison.Ordinal);
        Assert.EndsWith(", so agents are no longer asked live for it", lost.Where, StringComparison.Ordinal);
        Assert.Equal("1", Settings(shell).Count);
        Assert.Null(shell.Notice);
    }

    [Fact]
    public async Task Restore_says_what_the_tag_reaches_first_and_then_puts_it_back_in_one_revision()
    {
        using var shell = Shell();
        await shell.Recommendations.Checking;
        var lost = Assert.Single(shell.Recommendations.LostTags);
        var bytes = File.ReadAllBytes(_fixture.Path_);
        var history = _session.Unlocked!.ReadHistory(_billing)!.Count;

        lost.RestoreCommand.Press();

        Assert.True(lost.IsConfirming);
        Assert.Equal(
            ["env:billing:prod puts services/Billing in billing/prod, a protected stage whose every release is asked live.", "Joining billing/prod: STRIPE_SECRET_KEY."],
            lost.Confirmation);
        Assert.Equal(bytes, File.ReadAllBytes(_fixture.Path_));

        lost.ConfirmRestoreCommand.Press();
        await shell.Recommendations.Checking;

        var vault = _session.Unlocked!;
        Assert.Equal(["env:billing:prod"], vault.Tags(_billing));
        Assert.Equal(history + 1, vault.ReadHistory(_billing)!.Count);
        Assert.StartsWith("Put env:billing:prod back on Billing.", shell.Recommendations.Message, StringComparison.Ordinal);
        Assert.Empty(shell.Recommendations.LostTags);
        Assert.Equal(string.Empty, Settings(shell).Count);
    }

    [Fact]
    public async Task A_dismissal_survives_a_lock_and_unlock_and_review_again_lists_it_again()
    {
        using (var shell = Shell())
        {
            await shell.Recommendations.Checking;

            Assert.Single(shell.Recommendations.LostTags).DismissCommand.Press();

            Assert.Equal(string.Empty, Settings(shell).Count);
            Assert.Equal("Dismissed", Assert.Single(shell.Recommendations.LostTags).StateLabel);
        }

        var stored = File.ReadAllText(KeypasteHome.RecommendationsPath(_fixture.Home));
        Assert.DoesNotContain("lost-project-tag", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("billing", stored, StringComparison.Ordinal);
        Assert.DoesNotContain(_oldValue, stored, StringComparison.Ordinal);
        Assert.DoesNotContain(_newValue, stored, StringComparison.Ordinal);
        Assert.DoesNotContain("Billing", stored, StringComparison.Ordinal);

        _session.Lock(VaultLockReason.Manual);
        Unlock();

        using var again = Shell();
        await again.Recommendations.Checking;
        var dismissed = Assert.Single(again.Recommendations.LostTags);
        Assert.True(dismissed.IsDismissed);

        dismissed.ReviewAgainCommand.Press();

        Assert.Equal("1", Settings(again).Count);
    }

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
