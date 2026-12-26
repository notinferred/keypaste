using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Vaults;

/// <summary>
/// Quick unlock on the unlock screen: Windows Hello, or Touch ID on a Mac, is asked at every password unlock before the
/// vault opens, and a vault a
/// lock left resumable is offered it as the screen's amber action while the master password stays.
/// </summary>
[Trait("Level", "Integration")]
public sealed class UnlockQuickUnlockTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly FakeQuickUnlockKeys _hello = new();
    private readonly AppVaultSession _session;
    private readonly FakeVaultFilePicker _picker = new();
    private int _landed;

    public UnlockQuickUnlockTests()
    {
        _fixture.RememberSelf();
        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home, quickUnlock: _hello);
        _session.TurnedOnEarlier(_fixture.Path_);
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task A_password_unlock_asks_Windows_Hello_before_the_shell_shows()
    {
        var askedAtLanding = -1;
        using var model = new UnlockViewModel(_session, _fixture.Home, _picker, () => askedAtLanding = _hello.Asked);
        var keeping = new List<bool>();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UnlockViewModel.IsKeepingQuickUnlock))
            {
                keeping.Add(model.IsKeepingQuickUnlock);
            }
        };

        Assert.False(model.OffersQuickUnlock);
        Type(model, TempVault.Password);
        await UnlockHeldAsync(model, _hello, "Password correct. Confirm to use Windows Hello next time.");

        Assert.Equal(1, askedAtLanding);
        Assert.Equal([true, false], keeping);
        Assert.True(_session.CanResume(_fixture.Path_));
    }

    [Fact]
    public async Task Turned_off_in_Settings_a_later_password_unlock_asks_nothing_and_resumes_nothing()
    {
        await UnlockWithPasswordAsync();
        using (var access = new VaultAccessViewModel(_session, _fixture.Home, picker: null))
        {
            await access.ChangeQuickUnlockCommand.ExecuteAsync(null);
            Assert.Equal("Off", access.QuickUnlockState);
        }

        _session.Lock(VaultLockReason.Manual);
        await UnlockWithPasswordAsync();

        Assert.Equal(1, _hello.Asked);
        Assert.False(_session.CanResume(_fixture.Path_));
    }

    [Fact]
    public async Task Off_is_remembered_for_that_vault_by_a_session_started_later()
    {
        await UnlockWithPasswordAsync();
        using (var access = new VaultAccessViewModel(_session, _fixture.Home, picker: null))
        {
            await access.ChangeQuickUnlockCommand.ExecuteAsync(null);
        }

        _session.Lock(VaultLockReason.Manual);
        var hello = new FakeQuickUnlockKeys();
        using var later = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home, quickUnlock: hello);
        using (var model = new UnlockViewModel(later, _fixture.Home, _picker, () => _landed++))
        {
            Type(model, TempVault.Password);
            await model.UnlockAsync();
        }

        Assert.Equal(0, hello.Asked);
        Assert.True(later.IsUnlocked);
    }

    [Fact]
    public async Task Only_turning_it_on_in_Settings_brings_back_the_offer_after_a_password_unlock()
    {
        await UnlockWithPasswordAsync();
        using (var access = new VaultAccessViewModel(_session, _fixture.Home, picker: null))
        {
            await access.ChangeQuickUnlockCommand.ExecuteAsync(null);
            await access.ChangeQuickUnlockCommand.ExecuteAsync(null);
            Assert.Equal("On", access.QuickUnlockState);
        }

        _session.Lock(VaultLockReason.Manual);
        await UnlockWithPasswordAsync();

        Assert.Equal(3, _hello.Asked);
        Assert.True(_session.CanResume(_fixture.Path_));
    }

    [Fact]
    public async Task Turned_on_again_but_cancelled_it_stays_off_for_the_next_password_unlock()
    {
        await UnlockWithPasswordAsync();
        using (var access = new VaultAccessViewModel(_session, _fixture.Home, picker: null))
        {
            await access.ChangeQuickUnlockCommand.ExecuteAsync(null);
            _hello.Response = KeyOutcome.Cancelled;
            await access.ChangeQuickUnlockCommand.ExecuteAsync(null);
            Assert.Equal("Off", access.QuickUnlockState);
        }

        _hello.Response = KeyOutcome.Released;
        _session.Lock(VaultLockReason.Manual);
        await UnlockWithPasswordAsync();

        Assert.Equal(2, _hello.Asked);
        Assert.False(_session.CanResume(_fixture.Path_));
    }

    /// <summary>Unlocks with the prompt held until the form says it is up, and checks what the form says meanwhile.</summary>
    private static async Task UnlockHeldAsync(UnlockViewModel model, FakeQuickUnlockKeys keys, string note)
    {
        using var prompt = new HeldPrompt(keys);
        var unlocking = model.UnlockAsync();
        await Eventually.HoldsAsync(() => model.IsKeepingQuickUnlock, TimeSpan.FromSeconds(10), "the form never said the prompt was up");

        Assert.Equal(note, model.KeepingNote);
        prompt.Answer();
        await unlocking;
    }

    private async Task UnlockWithPasswordAsync()
    {
        using var model = new UnlockViewModel(_session, _fixture.Home, _picker, () => _landed++);
        Type(model, TempVault.Password);
        await model.UnlockAsync();
        Assert.True(_session.IsUnlocked);
    }

    [Fact]
    public async Task On_a_Mac_the_screen_names_Touch_ID_while_it_keeps_and_where_it_resumes()
    {
        var touchId = new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home, quickUnlock: touchId);
        using (var model = new UnlockViewModel(session, _fixture.Home, _picker, () => _landed++))
        {
            Type(model, TempVault.Password);
            await UnlockHeldAsync(model, touchId, "Password correct. Confirm to use Touch ID next time.");
        }

        session.Lock(VaultLockReason.Manual);
        using var locked = new UnlockViewModel(session, _fixture.Home, _picker, () => _landed++, lockedBy: VaultLockReason.Manual);

        Assert.True(locked.OffersQuickUnlock);
        Assert.Equal("Touch ID", locked.QuickUnlockName);
        Assert.Equal("Unlock with Touch ID", locked.QuickUnlockLabel);
    }

    [Fact]
    public async Task A_vault_opened_with_its_key_file_alone_says_nothing_of_a_password_while_it_keeps()
    {
        var path = Path.Combine(_fixture.Home, "keyfile.kdbx");
        var keyfile = Path.Combine(_fixture.Home, "keyfile.keyx");
        Assert.Equal(KeyfileCreationOutcome.Created, VaultKeyfile.Create(keyfile, out _));
        using (var vault = ClaimedVault.CreateWith(path, string.Empty, keyfile, null))
        {
            vault.Save();
        }

        using var model = new UnlockViewModel(_session, _fixture.Home, _picker, () => _landed++);
        _session.TurnedOnEarlier(path);
        Assert.True(model.Offer(path));
        _picker.KeyfilePath = keyfile;
        await model.ChooseKeyfileCommand.ExecuteAsync(null);
        await UnlockHeldAsync(model, _hello, "Confirm to use Windows Hello next time.");

        Assert.Equal((1, 1), (_landed, _hello.Asked));
    }

    [Fact]
    public async Task On_a_Mac_with_no_fingerprint_to_read_the_button_offers_the_Mac_password_and_it_opens_the_vault()
    {
        var touchId = new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName) { AsksPassword = true };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home, quickUnlock: touchId);
        using (var model = new UnlockViewModel(session, _fixture.Home, _picker, () => _landed++))
        {
            Type(model, TempVault.Password);
            await UnlockHeldAsync(model, touchId, "Password correct. Confirm to use your Mac password next time.");
        }

        session.Lock(VaultLockReason.Manual);
        using var locked = new UnlockViewModel(session, _fixture.Home, _picker, () => _landed++, lockedBy: VaultLockReason.Manual);

        Assert.Equal("Touch ID", locked.QuickUnlockName);
        Assert.Equal("Unlock with your Mac password", locked.QuickUnlockLabel);
        Assert.True(locked.OffersQuickUnlock);
        await locked.ResumeAsync();
        Assert.True(session.IsUnlocked);
    }

    [Fact]
    public async Task After_an_idle_lock_the_screen_leads_with_Windows_Hello_beside_the_password_and_it_opens_the_vault()
    {
        await UnlockAndLockAsync(VaultLockReason.Idle);
        using var model = Screen(VaultLockReason.Idle);

        Assert.True(model.OffersQuickUnlock);
        Assert.Equal("Windows Hello", model.QuickUnlockName);
        Assert.Equal("Unlock with Windows Hello", model.QuickUnlockLabel);
        Assert.True(model.LeadsWithQuickUnlock);
        Assert.True(model.UnlockIsPrimary);
        Assert.True(model.CanTypePassword);
        Assert.True(model.ResumeCommand.CanExecute(null));

        await model.ResumeAsync();

        Assert.Equal(1, _landed);
        Assert.True(_session.IsUnlocked);
        Assert.Equal(0, model.MaskedLength);
        Assert.Equal(2, _hello.Asked);
    }

    [Fact]
    public async Task The_master_password_still_unlocks_while_Windows_Hello_is_offered()
    {
        await UnlockAndLockAsync(VaultLockReason.Manual);
        using var model = Screen(VaultLockReason.Manual);
        Assert.True(model.OffersQuickUnlock);

        Type(model, TempVault.Password);
        await model.UnlockAsync();

        Assert.Equal(1, _landed);
        Assert.Equal(2, _hello.Asked);
    }

    [Theory]
    [InlineData(nameof(VaultLockReason.Requested))]
    [InlineData(nameof(VaultLockReason.ReloadRefused))]
    public async Task After_a_lock_that_forces_the_full_unlock_the_screen_offers_only_the_password(string locked)
    {
        var reason = Enum.Parse<VaultLockReason>(locked);
        await UnlockAndLockAsync(reason);
        using var model = Screen(reason);

        Assert.False(model.OffersQuickUnlock);
        Assert.False(model.ResumeCommand.CanExecute(null));
        Assert.True(model.UnlockIsPrimary);
        Assert.False(model.LeadsWithQuickUnlock);
    }

    [Fact]
    public async Task A_cancelled_Windows_Hello_says_nothing_and_the_screen_still_leads_with_it()
    {
        await UnlockAndLockAsync(VaultLockReason.Manual);
        using var model = Screen(VaultLockReason.Manual);
        _hello.Response = KeyOutcome.Cancelled;

        await model.ResumeAsync();

        Assert.Equal(0, _landed);
        Assert.False(model.HasMessage);
        Assert.True(model.OffersQuickUnlock);
        Assert.True(model.LeadsWithQuickUnlock);
        Assert.False(_session.IsUnlocked);
    }

    [Fact]
    public async Task Asking_at_once_asks_only_before_the_person_begins_the_password()
    {
        await UnlockAndLockAsync(VaultLockReason.Manual);

        using (var chosePassword = Screen(VaultLockReason.Manual))
        {
            chosePassword.Type('x');
            chosePassword.ClearPassword();
            chosePassword.AskQuickUnlockAtOnce();
            Assert.Equal(1, _hello.Asked);
        }

        using var model = Screen(VaultLockReason.Manual);
        model.AskQuickUnlockAtOnce();

        Eventually.Holds(() => _session.IsUnlocked, TimeSpan.FromSeconds(10), "asking at once opened nothing");
        Assert.Equal(2, _hello.Asked);
    }

    [Fact]
    public async Task Windows_Hello_that_is_no_longer_set_up_says_to_use_the_password_and_keeps_the_offer()
    {
        await UnlockAndLockAsync(VaultLockReason.Manual);
        using var model = Screen(VaultLockReason.Manual);
        _hello.Available = false;

        await model.ResumeAsync();

        Assert.Equal(0, _landed);
        Assert.True(model.IsError);
        Assert.Equal("Windows Hello isn't available right now. Enter the master password to unlock.", model.Message);
        Assert.True(model.OffersQuickUnlock);
    }

    [Fact]
    public async Task A_key_changed_since_the_lock_is_said_and_the_screen_stops_offering_Windows_Hello()
    {
        await UnlockAndLockAsync(VaultLockReason.Manual);
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.ChangeAccess(new VaultAccessChange(true, AccessKeyfileChange.Keep), "a-new-password", "a-new-password");
        }

        using var model = Screen(VaultLockReason.Manual);
        await model.ResumeAsync();

        Assert.Equal(0, _landed);
        Assert.True(model.IsError);
        Assert.Equal(
            "This vault's password or key file was changed after it locked, so Windows Hello can't unlock it. Unlock it with the new ones.",
            model.Message);
        Assert.False(model.OffersQuickUnlock);
        Assert.False(model.LeadsWithQuickUnlock);
    }

    [Fact]
    public async Task A_copy_Windows_Hello_no_longer_opens_is_said_and_no_longer_offered()
    {
        await UnlockAndLockAsync(VaultLockReason.Manual);
        using var model = Screen(VaultLockReason.Manual);
        _hello.ReplaceKey();

        await model.ResumeAsync();

        Assert.Equal(
            "Windows Hello can't unlock this vault any more. Enter the master password; Windows Hello is offered again after that.",
            model.Message);
        Assert.False(model.OffersQuickUnlock);
    }

    [Fact]
    public async Task Without_Windows_Hello_the_screen_never_offers_it_and_a_password_unlock_asks_nothing()
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
        using var model = new UnlockViewModel(session, _fixture.Home, _picker, () => _landed++);

        Type(model, TempVault.Password);
        await model.UnlockAsync();
        session.Lock(VaultLockReason.Manual);

        using var next = new UnlockViewModel(session, _fixture.Home, _picker, () => _landed++, lockedBy: VaultLockReason.Manual);
        Assert.Equal(1, _landed);
        Assert.False(next.OffersQuickUnlock);
        Assert.Equal(string.Empty, next.QuickUnlockName);
        Assert.Equal(0, _hello.Asked);
    }

    private async Task UnlockAndLockAsync(VaultLockReason reason)
    {
        using (var model = new UnlockViewModel(_session, _fixture.Home, _picker, () => { }))
        {
            Type(model, TempVault.Password);
            await model.UnlockAsync();
        }

        Assert.True(_session.IsUnlocked);
        _session.Lock(reason);
    }

    private UnlockViewModel Screen(VaultLockReason reason) =>
        new(_session, _fixture.Home, _picker, () => _landed++, lockedBy: reason);

    private static void Type(UnlockViewModel model, string password)
    {
        model.ClearPassword();

        foreach (var c in password)
        {
            model.Type(c);
        }
    }
}
