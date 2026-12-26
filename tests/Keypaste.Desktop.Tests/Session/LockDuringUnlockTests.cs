using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A lock that arrives while a vault is being unlocked (THREATS T-23): the computer goes to sleep or its screen locks after the person
/// pressed Unlock and before the vault is open, so there is nothing to lock yet, and the unlock must not leave it open after them.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LockDuringUnlockTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly FakeQuickUnlockKeys _touchId = new("Touch ID");
    private readonly SoftwareYubiKey _device = new(Convert.FromHexString("5a6b7c8d9e0f112233445566778899aabbccddee")) { RequiresTouch = true };

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(nameof(VaultLockReason.Slept))]
    [InlineData(nameof(VaultLockReason.ScreenLocked))]
    public void A_password_unlock_opens_nothing(string why)
    {
        var path = WithYubiKey();
        using var session = NewSession();
        LockOnceTouched(session, Enum.Parse<VaultLockReason>(why));
        var opened = 0;
        session.Opened += (_, _) => opened++;

        using var master = TempVault.Secret(TempVault.Password);
        var outcome = session.TryUnlock(path, master.Value, null, 2);

        Assert.Equal((false, 0), (session.IsUnlocked, opened));
        Assert.Equal(UnlockOutcome.LockedMeanwhile, outcome);

        // Its claim is given back, and the next unlock opens it.
        using var again = NewSession();
        Assert.Equal(UnlockOutcome.Opened, again.TryUnlock(path, master.Value, null, 2));
    }

    [Fact]
    public void A_quick_unlock_opens_nothing_and_can_be_asked_again()
    {
        using var session = NewSession();
        UnlockAndKeep(session, _fixture.Path_);
        session.Lock(VaultLockReason.Manual);
        _touchId.WhileAsking = () => session.Lock(VaultLockReason.Slept);

        var outcome = session.TryResume(_fixture.Path_);

        Assert.False(session.IsUnlocked);
        Assert.Equal(UnlockOutcome.LockedMeanwhile, outcome);
        _touchId.WhileAsking = null;
        Assert.Equal(UnlockOutcome.Opened, session.TryResume(_fixture.Path_));
    }

    [Fact]
    public void A_new_vault_is_made_and_stays_locked()
    {
        using var session = NewSession();
        LockOnceTouched(session, VaultLockReason.Slept);
        var path = Path.Combine(_fixture.Home, "made.kdbx");
        using var master = TempVault.Secret(TempVault.Password);

        Assert.Equal(VaultCreationOutcome.Created, session.TryCreate(path, master.Value, master.Value, null, 2));

        Assert.False(session.IsUnlocked);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value, null, 2));
    }

    /// <summary>The vault being opened is one of several: the open one locks, and neither it nor the one under way is open after.</summary>
    [Fact]
    public void With_several_vaults_the_one_under_way_stays_locked_with_the_others()
    {
        var other = Path.Combine(_fixture.Home, "other.kdbx");
        using (var made = ClaimedVault.Create(other, TempVault.Password))
        {
            made.Save();
        }

#pragma warning disable CA2000 // The open vaults own every session made here.
        using var vaults = new OpenVaults(NewSession(), NewSession, (_, session) => new AppAuthority(session, approverOverride: null, () => new NobodyAnswers()));
#pragma warning restore CA2000
        var first = vaults.InView.Session;
        var second = vaults.Add(other).Session;
        UnlockAndKeep(second, other);
        vaults.LockAlone(vaults.All[1]);
        UnlockAndKeep(first, _fixture.Path_);
        _touchId.WhileAsking = () => Assert.True(vaults.LockEachAsync(VaultLockReason.Slept).Wait(TimeSpan.FromSeconds(10)), "the lock waited for the unlock");

        var outcome = second.TryResume(other);

        Assert.Equal(UnlockOutcome.LockedMeanwhile, outcome);
        Assert.Empty(vaults.Unlocked);
    }

    /// <summary>The unlock form is left as it stood before the password, saying nothing was wrong with it, and no window is built on a locked vault.</summary>
    [Fact]
    public async Task The_form_asks_again_and_shows_no_vault()
    {
        var path = WithYubiKey();
        using var session = NewSession();
        LockOnceTouched(session, VaultLockReason.Slept);
        var shown = 0;
        using var form = new UnlockViewModel(session, _fixture.Home, new FakeVaultFilePicker(), () => shown++);
        Assert.True(form.Offer(path, null, 2));
        Type(form);

        await form.UnlockAsync();

        Assert.Equal((0, 0, string.Empty, false), (shown, form.MaskedLength, form.Message, form.IsPasswordRefused));
        Type(form);
        await form.UnlockAsync();
        Assert.Equal((1, true), (shown, session.IsUnlocked));

        static void Type(UnlockViewModel form)
        {
            foreach (var c in TempVault.Password)
            {
                form.Type(c);
            }
        }
    }

    /// <summary>The form asks on the window's thread and the unlock begins on another, so a lock between the two is one the unlock never saw begin.</summary>
    [Fact]
    public void A_lock_between_the_ask_and_the_unlock_counts()
    {
        using var session = NewSession();
        UnlockAndKeep(session, _fixture.Path_);
        session.Lock(VaultLockReason.Manual);
        var asked = session.LocksSoFar;
        session.Lock(VaultLockReason.Slept);
        var made = Path.Combine(_fixture.Home, "made.kdbx");
        using var master = TempVault.Secret(TempVault.Password);

        Assert.Equal(UnlockOutcome.LockedMeanwhile, session.TryUnlock(_fixture.Path_, master.Value, asked: asked));
        Assert.Equal(UnlockOutcome.LockedMeanwhile, session.TryResume(_fixture.Path_, asked: asked));
        Assert.Equal(VaultCreationOutcome.Created, session.TryCreate(made, master.Value, master.Value, asked: asked));
        Assert.False(session.IsUnlocked);
    }

    /// <summary>A lock that came and went before the unlock was asked is no reason to refuse it.</summary>
    [Fact]
    public void An_unlock_begun_after_the_lock_opens()
    {
        using var session = NewSession();
        session.Lock(VaultLockReason.Slept);

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_fixture.Path_, master.Value));
    }

    private AppVaultSession NewSession() =>
        new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home, hardwareKeys: _device, quickUnlock: _touchId);

    // After the key has answered, so the lock's own end to a touch still waited for can't be what stops the unlock.
    private static void LockOnceTouched(AppVaultSession session, VaultLockReason reason)
    {
        var locked = false;
        session.WaitingForTouch += (_, waiting) =>
        {
            if (!waiting && !locked)
            {
                locked = true;
                session.Lock(reason);
            }
        };
    }

    private static void UnlockAndKeep(AppVaultSession session, string path)
    {
        session.TurnedOnEarlier(path);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
        Assert.True(session.CanResume(session.VaultPath));
    }

    private sealed class NobodyAnswers : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) => ValueTask.FromResult(new CardAnswer(ApprovalAnswer.NoChannel));
    }

    private string WithYubiKey()
    {
        var path = Path.Combine(_fixture.Home, "yubikey.kdbx");
        using var key = new HardwareKey(_device, 2);
        using var created = ClaimedVault.CreateWith(path, TempVault.Password, null, key);
        created.Save();
        return path;
    }
}
