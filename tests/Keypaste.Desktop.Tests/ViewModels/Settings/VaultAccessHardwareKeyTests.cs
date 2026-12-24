using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>
/// Adding and removing a YubiKey in Settings: the vault is re-encrypted under the new factors, the
/// app stays open on it, the confirmation says plainly what a lost key costs, and every result is
/// read from the file.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultAccessHardwareKeyTests : IDisposable
{
    private const string _master = "correct-horse-battery-staple";

    private static readonly byte[] _secret = Convert.FromHexString("00112233445566778899aabbccddeeff01234567");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-access-yubikey-tests-").FullName;
    private readonly string _home;
    private readonly string _vaultPath;
    private readonly SoftwareYubiKey _device = new(_secret);
    private readonly FakeVaultFilePicker _picker = new();
    private readonly SaidNotices _said = new();

    public VaultAccessHardwareKeyTests()
    {
        _home = Directory.CreateDirectory(Path.Combine(_directory, "home")).FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = "github", Password = "gh" });
        vault.Save();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task A_yubikey_added_in_settings_is_required_from_then_on_and_the_app_stays_open()
    {
        using var session = Unlocked(slot: null);
        using var settings = Settings(session);
        var access = settings.Access;

        Enter(access, _master);
        access.AttachHardwareKey = true;
        access.NewSlotOne = true;
        access.ReviewCommand.Press();

        Assert.True(access.IsConfirming);
        Assert.Contains("YubiKey in slot 1", access.Summary, StringComparison.Ordinal);
        Assert.Contains("If this YubiKey is lost or broken, the vault cannot be opened", access.HardwareKeyWarning, StringComparison.Ordinal);
        Assert.Contains("second YubiKey programmed with the same secret in the same slot", access.HardwareKeyWarning, StringComparison.Ordinal);

        await access.ChangeAsync();

        Assert.StartsWith("Changed.", _said.Last, StringComparison.Ordinal);
        Assert.True(session.IsUnlocked);
        Assert.Equal(1, session.HardwareKeySlot);
        Assert.Single(_device.Challenges);
        Assert.Equal(1, RecentVaults.Load(KeypasteHome.RecentPath(_home)).Single().HardwareKeySlot);

        // The reopened vault still saves, asking the key again.
        session.Unlocked!.AddEntry(new VaultEntry { Title = "after", Password = "saved" });
        session.Unlocked.Save();
        Assert.Equal(2, _device.Challenges.Count);
        session.Lock(VaultLockReason.Manual);

        Assert.Throws<InvalidMasterPasswordException>(() => ClaimedVault.Open(_vaultPath, _master));
        using var key = new HardwareKey(new SoftwareYubiKey(_secret), 1);
        using var reopened = ClaimedVault.Open(_vaultPath, _master, null, key);
        Assert.Equal("saved", reopened.Find("after")?.Password);
    }

    [Fact]
    public async Task A_yubikey_removed_in_settings_leaves_the_password_alone_opening_the_vault()
    {
        using (var start = Unlocked(slot: null))
        using (var adding = Settings(start))
        {
            Enter(adding.Access, _master);
            adding.Access.AttachHardwareKey = true;
            adding.Access.ReviewCommand.Press();
            await adding.Access.ChangeAsync();
            Assert.StartsWith("Changed.", _said.Last, StringComparison.Ordinal);
        }

        using var session = Unlocked(slot: 2);
        using var settings = Settings(session);
        var access = settings.Access;
        Assert.True(access.HasHardwareKey);

        Enter(access, _master);
        access.RemoveHardwareKey = true;
        access.ReviewCommand.Press();
        Assert.Equal("Afterwards the vault opens with its master password.", access.Summary);

        await access.ChangeAsync();

        Assert.StartsWith("Changed.", _said.Last, StringComparison.Ordinal);
        Assert.Null(session.HardwareKeySlot);
        Assert.Null(RecentVaults.Load(KeypasteHome.RecentPath(_home)).Single().HardwareKeySlot);
        session.Lock(VaultLockReason.Manual);

        using var opened = ClaimedVault.Open(_vaultPath, _master);
        Assert.Null(opened.HardwareKey);
    }

    [Fact]
    public async Task A_yubikey_that_is_not_plugged_in_is_not_added_and_nothing_is_written()
    {
        using var session = Unlocked(slot: null);
        using var settings = Settings(session);
        var access = settings.Access;
        var before = Snapshot();

        _device.Connected = false;
        Enter(access, _master);
        access.AttachHardwareKey = true;
        access.ReviewCommand.Press();
        await access.ChangeAsync();

        Assert.StartsWith("No YubiKey with slot 2 programmed is plugged in.", _said.Last, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());
        Assert.Null(session.HardwareKeySlot);
    }

    /// <summary>A backup needs all the vault opened with, so changing the password alone still names the key file and the YubiKey.</summary>
    [Fact]
    public async Task The_backups_line_names_every_factor_the_vault_opens_with()
    {
        _picker.KeyfilePath = Path.Combine(_directory, "vault.keyx");
        Assert.Equal(KeyfileCreationOutcome.Created, VaultKeyfile.Create(_picker.KeyfilePath, out _));
        using var session = Unlocked(slot: null);

        using (var adding = Settings(session))
        {
            Enter(adding.Access, _master);
            await adding.Access.ChooseKeyfileCommand.PressAsync();
            adding.Access.AttachHardwareKey = true;
            adding.Access.ReviewCommand.Press();
            await adding.Access.ChangeAsync();
            Assert.StartsWith("Changed.", _said.Last, StringComparison.Ordinal);
        }

        using var settings = Settings(session);
        var access = settings.Access;
        access.ChangeMethodCommand.Execute(UnlockMethod.Password);
        Enter(access, _master);

        foreach (var c in "a-later-master-password")
        {
            access.TypeNew(c);
            access.TypeConfirm(c);
        }

        access.ReviewCommand.Press();

        Assert.Equal("Backups still open with the current password, key file and YubiKey. If they may have leaked, delete them.", access.BackupCost);
    }

    private AppVaultSession Unlocked(int? slot)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _home, hardwareKeys: _device);

        using var master = TempVault.Secret(_master);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_vaultPath, master.Value, null, slot));
        RecentVaults.Save(
            KeypasteHome.RecentPath(_home), [new RecentVault(_vaultPath, AppClock.Start, null, slot)]);

        return session;
    }

    private SettingsViewModel Settings(AppVaultSession session) =>
        new(session, _home, new DesktopPreferences(_home), _picker) { Toast = _said.Tell };

    private static void Enter(VaultAccessViewModel access, string current)
    {
        foreach (var c in current)
        {
            access.TypeCurrent(c);
        }
    }

    private string Snapshot() =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_vaultPath))) + " " +
        string.Join(",", VaultBackups.List(_vaultPath).Select(backup => Path.GetFileName(backup.Path)));
}
