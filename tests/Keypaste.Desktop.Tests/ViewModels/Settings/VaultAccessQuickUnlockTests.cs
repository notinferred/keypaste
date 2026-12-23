using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>
/// Settings' Unlock methods carry Touch ID or Windows Hello as a row of its own: its state for this vault, and a Change… that turns it off
/// at once or on once the person confirms, which the next unlock after a lock then shows.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultAccessQuickUnlockTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly FakeQuickUnlockKeys _touchId = new(MachineQuickUnlock.TouchIdName);
    private readonly AppVaultSession _session;
    private readonly VaultAccessViewModel _access;

    public VaultAccessQuickUnlockTests()
    {
        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home, quickUnlock: _touchId);
        using var master = TempVault.Secret(TempVault.Password);

        // Unlocked where Touch ID couldn't ask, so each test starts with it off.
        _touchId.Available = false;
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        _touchId.Available = true;
        _access = new VaultAccessViewModel(_session, _fixture.Home, picker: null);
    }

    public void Dispose()
    {
        _access.Dispose();
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task Change_turns_it_on_once_confirmed_and_the_next_unlock_after_a_lock_needs_no_password()
    {
        Assert.True(_access.ShowsQuickUnlockRow);
        Assert.Equal(MachineQuickUnlock.TouchIdName, _access.QuickUnlockName);
        Assert.Equal("Off", _access.QuickUnlockState);

        await _access.ChangeQuickUnlockCommand.ExecuteAsync(null);

        Assert.Equal(1, _touchId.Asked);
        Assert.Equal("On", _access.QuickUnlockState);
        _session.Lock(VaultLockReason.Manual);
        Assert.Equal(UnlockOutcome.Opened, _session.TryResume(_fixture.Path_));
        Assert.Equal(TempVault.ExamplePassword, _session.Unlocked!.Find("example")?.Password);
    }

    [Fact]
    public async Task Change_turns_it_off_without_asking_and_the_next_unlock_after_a_lock_needs_the_password()
    {
        Assert.Equal(QuickUnlockOutcome.Done, _session.TurnOnQuickUnlock());
        Assert.Equal("On", _access.QuickUnlockState);

        await _access.ChangeQuickUnlockCommand.ExecuteAsync(null);

        Assert.Equal(1, _touchId.Asked);
        Assert.Equal("Off", _access.QuickUnlockState);
        _session.Lock(VaultLockReason.Manual);
        Assert.False(_session.CanResume(_fixture.Path_));
        Assert.Equal(UnlockOutcome.QuickUnlockRefused, _session.TryResume(_fixture.Path_));
        Assert.False(_session.IsUnlocked);
    }

    [Fact]
    public async Task A_person_who_cancels_leaves_it_off()
    {
        _touchId.Response = KeyOutcome.Cancelled;

        await _access.ChangeQuickUnlockCommand.ExecuteAsync(null);

        Assert.Equal(1, _touchId.Asked);
        Assert.Equal("Off", _access.QuickUnlockState);
        Assert.False(_session.KeepsQuickUnlock);
    }

    [Fact]
    public void A_computer_without_a_quick_unlock_shows_no_row()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var access = new VaultAccessViewModel(session, fixture.Home, picker: null);

        Assert.False(access.ShowsQuickUnlockRow);
    }
}
