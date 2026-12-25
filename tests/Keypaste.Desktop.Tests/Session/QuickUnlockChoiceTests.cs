using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Touch ID and Windows Hello are off for every vault until the person turns them on: a password then opens the vault and asks nothing
/// more. On is saved for that vault on this computer alone, and anything the settings can't say plainly is off.
/// </summary>
[Trait("Level", "Integration")]
public sealed class QuickUnlockChoiceTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly FakeQuickUnlockKeys _touchId = new(MachineQuickUnlock.TouchIdName);
    private readonly AppVaultSession _session;

    public QuickUnlockChoiceTests() => _session = NewSession(_fixture.Home, _touchId);

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    private string Settings => KeypasteHome.SettingsPath(_fixture.Home);

    [Fact]
    public void A_password_opens_the_vault_and_nothing_is_asked_or_kept_until_it_is_turned_on()
    {
        Unlock(_session);

        AssertOffAfterALock();
    }

    [Theory]
    [InlineData("on = 1")]
    [InlineData("on = \"\"")]
    [InlineData("on = \"another-vaults-key\"")]
    [InlineData("off = \"KEY\"")]
    [InlineData("on = \"KEY\"\noff = \"KEY\"")]
    [InlineData("on = \"KEY\"\nthis is not a settings file")]
    public void An_answer_that_is_not_plainly_on_is_off(string answer)
    {
        WriteAnswer(answer);

        Unlock(_session);

        AssertOffAfterALock();
    }

    [Fact]
    public void A_copy_kept_earlier_opens_nothing_once_the_settings_cannot_be_read()
    {
        Unlock(_session);
        Assert.Equal(QuickUnlockOutcome.Done, _session.TurnOnQuickUnlock());
        File.WriteAllText(Settings, "this is not a settings file");

        _session.Lock(VaultLockReason.Manual);

        Assert.False(_session.CanResume(_fixture.Path_));
        Assert.Equal(UnlockOutcome.QuickUnlockRefused, _session.TryResume(_fixture.Path_));
        Assert.Equal((false, 1), (_session.IsUnlocked, _touchId.Asked));
    }

    [Fact]
    public void Turned_on_it_is_asked_after_the_password_by_keypaste_opened_again()
    {
        Unlock(_session);
        Assert.Equal(QuickUnlockOutcome.Done, _session.TurnOnQuickUnlock());
        _session.Dispose();

        var keys = new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName);
        using var later = NewSession(_fixture.Home, keys);
        Unlock(later);

        Assert.Equal(1, keys.Asked);
        later.Lock(VaultLockReason.Manual);
        Assert.Equal(UnlockOutcome.Opened, later.TryResume(_fixture.Path_));
    }

    [Fact]
    public void The_same_vault_on_another_computer_is_not_on_there()
    {
        Unlock(_session);
        Assert.Equal(QuickUnlockOutcome.Done, _session.TurnOnQuickUnlock());
        _session.Dispose();

        using var elsewhere = new TempHome();
        var keys = new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName);
        using var other = NewSession(elsewhere.Path, keys);
        Unlock(other);

        Assert.Equal(0, keys.Asked);
        other.Lock(VaultLockReason.Manual);
        Assert.False(other.CanResume(_fixture.Path_));
    }

    /// <summary>On is what the person chose, not whether a copy is kept now: the switch says so, and turns it off.</summary>
    [Fact]
    public async Task On_with_no_copy_kept_reads_on_asks_after_the_next_password_and_can_be_turned_off()
    {
        WriteAnswer("on = \"KEY\"");
        _touchId.Response = KeyOutcome.Cancelled;
        Unlock(_session);
        Assert.Equal(1, _touchId.Asked);
        using var access = new VaultAccessViewModel(_session, _fixture.Home, picker: null);

        Assert.True(access.QuickUnlockOn);
        _session.Lock(VaultLockReason.Manual);
        Assert.False(_session.CanResume(_fixture.Path_));
        Unlock(_session);
        Assert.Equal(2, _touchId.Asked);

        await access.ChangeQuickUnlockCommand.ExecuteAsync(null);

        Assert.False(access.QuickUnlockOn);
        _session.Lock(VaultLockReason.Manual);
        Unlock(_session);
        Assert.Equal(2, _touchId.Asked);
    }

    [Fact]
    public async Task On_that_cannot_be_saved_keeps_nothing_and_says_so()
    {
        Unlock(_session);
        File.WriteAllText(Settings, "this is not a settings file");
        var said = new SaidNotices();
        using var access = new VaultAccessViewModel(_session, _fixture.Home, picker: null) { Toast = said.Tell };

        await access.ChangeQuickUnlockCommand.ExecuteAsync(null);

        Assert.False(access.QuickUnlockOn);
        Assert.Equal((1, 0), (_touchId.Asked, _touchId.Kept));
        Assert.Equal(["Touch ID wasn't turned on"], said.All.Select(notice => notice.Text));
    }

    [Fact]
    public async Task Off_that_cannot_be_saved_still_drops_the_copy_and_says_it_asks_again()
    {
        Unlock(_session);
        Assert.Equal(QuickUnlockOutcome.Done, _session.TurnOnQuickUnlock());
        var said = new SaidNotices();
        using var access = new VaultAccessViewModel(_session, _fixture.Home, picker: null) { Toast = said.Tell };
        Assert.True(access.QuickUnlockOn);

        // Readable, and full: a save adds the section it lacks, one more than the file may hold.
        WriteAnswer("on = \"KEY\"\n" + string.Concat(Enumerable.Range(1, 31).Select(number => $"[[other_{number}]]\nkept = {number}\n")));

        await access.ChangeQuickUnlockCommand.ExecuteAsync(null);

        Assert.True(access.QuickUnlockOn);
        Assert.StartsWith("keypaste couldn't save that Touch ID is off", said.Last, StringComparison.Ordinal);
        _session.Lock(VaultLockReason.Manual);
        Assert.False(_session.CanResume(_fixture.Path_));
    }

    [Fact]
    public void A_vault_made_where_a_deleted_one_stood_has_no_answer()
    {
        WriteAnswer("on = \"KEY\"");
        File.Delete(_fixture.Path_);

        Assert.Equal(VaultCreationOutcome.Created, _session.TryCreate(_fixture.Path_, TempVault.Password, TempVault.Password));
        _session.Lock(VaultLockReason.Manual);

        Unlock(_session);
        AssertOffAfterALock();
    }

    /// <summary>The app's own copy of the settings is read once at its start, so it can still say on after the person turned it off.</summary>
    [Fact]
    public void Settings_written_again_after_their_file_is_deleted_turn_it_on_for_nothing()
    {
        WriteAnswer("on = \"KEY\"");
        var preferences = new DesktopPreferences(_fixture.Home);
        File.Delete(Settings);

        Assert.Null(preferences.Update(settings => settings with { LockOnSleep = false }));

        Unlock(_session);
        AssertOffAfterALock();
    }

    private void AssertOffAfterALock()
    {
        Assert.True(_session.IsUnlocked);
        Assert.Equal((0, 0), (_touchId.Asked, _touchId.Kept));
        _session.Lock(VaultLockReason.Manual);
        Assert.False(_session.CanResume(_fixture.Path_));
        Assert.Equal(UnlockOutcome.QuickUnlockRefused, _session.TryResume(_fixture.Path_));
    }

    private void WriteAnswer(string answer) =>
        File.WriteAllText(Settings, $"[[quick_unlock]]\n{answer.Replace("KEY", VaultIdentity.Of(_fixture.Home, _fixture.Path_).Key, StringComparison.Ordinal)}\n");

    private static AppVaultSession NewSession(string home, FakeQuickUnlockKeys keys) =>
        new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home, quickUnlock: keys);

    private void Unlock(AppVaultSession session)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_fixture.Path_, master.Value));
    }
}
