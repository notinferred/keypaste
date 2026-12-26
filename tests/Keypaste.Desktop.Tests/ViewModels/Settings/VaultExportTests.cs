using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>
/// The Settings screen's backups section: where the copies are, and an encrypted copy of the open
/// vault written wherever the person says.
/// </summary>
/// <remarks>
/// The app moves no bytes (its <c>BannedSymbols</c> lists), so what is asserted here is that the
/// button reaches <see cref="Vault.ExportTo"/> and reports what it said. Each "nothing was written"
/// asserts first that the picker was reached, for <see cref="FakeVaultFilePicker"/>'s reason.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class VaultExportTests
{
    private readonly SaidNotices _said = new();

    [Fact]
    public async Task An_export_is_the_open_vaults_bytes_and_opens_with_its_password()
    {
        using var fixture = new TempVault();
        using var session = Unlocked(fixture);
        var picker = new FakeVaultFilePicker { ExportPath = Path.Combine(fixture.Home, "elsewhere.kdbx") };
        using var model = Screen(session, fixture, picker);

        await model.ExportAsync();

        Assert.Equal(1, picker.ExportCalls);
        Assert.Equal(File.ReadAllBytes(fixture.Path_), File.ReadAllBytes(picker.ExportPath));

        using var copy = ClaimedVault.Open(picker.ExportPath, TempVault.Password);
        Assert.Equal(TempVault.ExamplePassword, copy.Find("example")?.Password);
        Assert.Contains("elsewhere.kdbx", _said.Last, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false, false, "master password")]
    [InlineData(false, true, false, "key file")]
    [InlineData(false, false, true, "hardware key")]
    [InlineData(true, true, false, "master password and key file")]
    [InlineData(true, false, true, "master password and hardware key")]
    [InlineData(false, true, true, "key file and hardware key")]
    [InlineData(true, true, true, "master password, key file and hardware key")]
    public async Task The_sheet_and_the_notice_name_everything_the_copy_needs_to_open(bool password, bool keyfile, bool hardwareKey, string needs)
    {
        using var fixture = new TempVault();
        var device = new SoftwareYubiKey(RandomNumberGenerator.GetBytes(20));
        var path = Path.Combine(fixture.Home, "factors.kdbx");
        var typed = password ? TempVault.Password : string.Empty;
        var keyfilePath = keyfile ? Path.Combine(fixture.Home, "factors.key") : null;

        if (keyfilePath is not null)
        {
            File.WriteAllBytes(keyfilePath, RandomNumberGenerator.GetBytes(32));
        }

        using (var key = hardwareKey ? new HardwareKey(device, 2) : null)
        using (var made = ClaimedVault.CreateWith(path, typed, keyfilePath, key))
        {
            made.Save();
        }

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), hardwareKeys: device);
        using (var master = TempVault.Secret(typed))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value, keyfilePath, hardwareKey ? 2 : null));
        }

        var picker = new FakeVaultFilePicker { ExportPath = Path.Combine(fixture.Home, "elsewhere.kdbx") };
        using var model = Screen(session, fixture, picker);
        var sheet = new ExportSheetViewModel("factors", 0, UseText.FactorsOf(session.Unlocked!), () => { }, () => { });

        await model.ExportAsync();

        Assert.Equal($"Encrypted. Opens with this vault's {needs}.", sheet.OpensWith);
        Assert.Equal($"An encrypted copy is at {picker.ExportPath}. It opens with this vault's {needs}.", _said.Last);

        using var again = hardwareKey ? new HardwareKey(device, 2) : null;
        using var copy = ClaimedVault.Open(picker.ExportPath, typed, keyfilePath, again);
        Assert.Equal((password, keyfile, hardwareKey), (copy.HasPassword, copy.KeyfilePath is not null, copy.HardwareKey is not null));
    }

    [Fact]
    public async Task A_vault_unlocked_while_the_picker_was_open_is_not_copied_in_its_place()
    {
        using var fixture = new TempVault();
        using var other = new TempVault();
        using var session = Unlocked(fixture);
        var picker = new FakeVaultFilePicker
        {
            ExportPath = Path.Combine(fixture.Home, "elsewhere.kdbx"),
            WhileExportOpen = () =>
            {
                session.Lock(VaultLockReason.Manual);
                using var master = TempVault.Secret(TempVault.Password);
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(other.Path_, master.Value));
            },
        };
        using var model = Screen(session, fixture, picker);

        await model.ExportAsync();

        Assert.Equal(1, picker.ExportCalls);
        Assert.False(File.Exists(picker.ExportPath));
        Assert.Equal("The vault locked before the copy was made. Nothing was written. Unlock it, then try again.", _said.Last);
    }

    [Fact]
    public async Task The_suggested_name_is_dated_and_is_not_one_a_backup_would_have()
    {
        using var fixture = new TempVault();
        using var session = Unlocked(fixture, new ManualClock(new DateTimeOffset(2026, 9, 20, 12, 0, 0, TimeSpan.Zero)));
        var picker = new FakeVaultFilePicker();

        using var screen = Screen(session, fixture, picker);
        await screen.ExportAsync();

        Assert.Matches("^test-copy-202609(19|20|21)\\.kdbx$", picker.SuggestedExportName);
    }

    [Fact]
    public async Task A_cancelled_picker_writes_nothing()
    {
        using var fixture = new TempVault();
        using var session = Unlocked(fixture);
        var picker = new FakeVaultFilePicker();
        using var model = Screen(session, fixture, picker);
        var before = Directory.GetFileSystemEntries(fixture.Home);

        await model.ExportAsync();

        Assert.Equal(1, picker.ExportCalls);
        Assert.Equal(before, Directory.GetFileSystemEntries(fixture.Home));
        Assert.Empty(_said.All);
    }

    [Fact]
    public async Task An_existing_file_is_refused_and_left_alone()
    {
        using var fixture = new TempVault();
        using var session = Unlocked(fixture);
        var taken = Path.Combine(fixture.Home, "taken.kdbx");
        File.WriteAllText(taken, "somebody's file");
        var picker = new FakeVaultFilePicker { ExportPath = taken };
        using var model = Screen(session, fixture, picker);

        await model.ExportAsync();

        Assert.Equal(1, picker.ExportCalls);
        Assert.Equal("somebody's file", File.ReadAllText(taken));
        Assert.Contains("already exists", _said.Last, StringComparison.Ordinal);
    }

    private static AppVaultSession Unlocked(TempVault fixture, ManualClock? clock = null)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, clock ?? new ManualClock(AppClock.Start));

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));

        return session;
    }

    private SettingsViewModel Screen(AppVaultSession session, TempVault fixture, FakeVaultFilePicker picker) =>
        new(session, fixture.Home, new DesktopPreferences(fixture.Home), picker) { Toast = _said.Tell };
}
