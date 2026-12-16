using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// What a screen reader finds on first run and the lock screen: the welcome's two ways in and KeePassXC's databases by name, no
/// agent named on the lock, the YubiKey beside the key file, and Windows Hello or Touch ID before the master password where it can unlock.
/// </summary>
[Trait("Level", "UI")]
public sealed class LockScreenTreeTests
{
    [Fact]
    public Task The_welcome_offers_its_two_ways_in_and_Open_a_KeePass_file_lists_KeePassXCs_databases_by_name() => HeadlessSession.On(async () =>
    {
        using var home = new TempHome();
        using var files = new TempHome();
        var vault = Path.Combine(files.Path, "work.kdbx");
        using (var created = ClaimedVault.Create(vault, TempVault.Password))
        {
            created.Save();
        }

        var ini = Path.Combine(files.Path, "keepassxc.ini");
        File.WriteAllText(ini, $"[General]\nLastDatabases={vault.Replace(@"\", @"\\", StringComparison.Ordinal)}\n");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        using var model = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { }, keePassXcConfigs: () => [ini]);
        var window = Show(model);

        var names = Names(window);
        Assert.Contains("Get started", names);
        Assert.Contains("Open a KeePass file", names);
        Assert.DoesNotContain("work", names);

        await model.FirstRun!.OpenKeePassFileCommand.ExecuteAsync(null);
        names = Names(window);
        Assert.Contains("work.kdbx", names);
        Assert.Contains("Choose another file…", names);
    });

    [Fact]
    public Task A_vault_without_a_slot_offers_the_YubiKey_beside_the_key_file_and_the_screen_names_no_agent() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, hardwareKeys: new SoftwareYubiKey(new byte[20]));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var names = Names(window);
        Assert.Contains("Unlock with a key file too", names);
        Assert.Contains("Unlock with a YubiKey too", names);
        Assert.DoesNotContain(names, name => name.Contains("agent", StringComparison.OrdinalIgnoreCase));

        var yubiKey = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "UseHardwareKey");
        WindowInput.Reveal(window, yubiKey);
        WindowInput.Press(window, yubiKey);
        WindowInput.Release(window, yubiKey);

        names = Names(window);
        Assert.Contains("YubiKey · slot 2", names);
        Assert.DoesNotContain("Unlock with a YubiKey too", names);
    });

    [Fact]
    public Task A_vault_whose_recent_entry_records_a_slot_shows_its_YubiKey_directly() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        RecentVaults.Save(KeypasteHome.RecentPath(fixture.Home), [new RecentVault(fixture.Path_, AppClock.Start, HardwareKeySlot: 2)]);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, hardwareKeys: new SoftwareYubiKey(new byte[20]));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var names = Names(window);
        Assert.Contains("YubiKey · slot 2", names);
        Assert.Contains("Unlock without a YubiKey", names);
    });

    /// <summary>
    /// A vault Windows Hello or Touch ID can open again offers it by its own name before the master password's field, or on a Mac with
    /// no fingerprint to read the Mac's password; Return on the field unlocks, so no Unlock button stands beside it.
    /// </summary>
    [Theory]
    [InlineData("Windows Hello", false, "Unlock with Windows Hello")]
    [InlineData("Touch ID", false, "Unlock with Touch ID")]
    [InlineData("Touch ID", true, "Unlock with your Mac password")]
    public Task A_vault_its_quick_unlock_can_resume_offers_it_before_the_master_password(string keys, bool asksPassword, string label) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        using var session = new AppVaultSession(
            CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, quickUnlock: new FakeQuickUnlockKeys(keys) { AsksPassword = asksPassword });
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        Assert.Equal(QuickUnlockOutcome.Done, session.KeepForQuickUnlock());
        session.Lock(VaultLockReason.Manual);

        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
        var window = Show(model);

        var names = Names(window);
        Assert.Contains(label, names);
        Assert.Contains("Master password", names);
        Assert.True(names.IndexOf(label) < names.IndexOf("Master password"), "the quick unlock is not read before the master password");
        Assert.DoesNotContain("Unlock", names);
        Assert.DoesNotContain("Use master password", names);
        Assert.DoesNotContain(names, name => name.Contains("agent", StringComparison.OrdinalIgnoreCase));

        var quick = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "QuickUnlock");
        Assert.Equal(label, AutomationProperties.GetName(quick));
        Assert.DoesNotContain("primary", quick.Classes);
    });

    private static Window Show(UnlockViewModel model)
    {
        var window = new Window { Width = 800, Height = 900, Content = new UnlockView { DataContext = model } };
        window.Show();
        WindowInput.Drain();
        return window;
    }

    private static List<string> Names(Window window)
    {
        WindowInput.Drain();
        return [.. Visible(ControlAutomationPeer.CreatePeerForElement(window)).Select(peer => peer.GetName() ?? string.Empty)];
    }

    private static IEnumerable<AutomationPeer> Visible(AutomationPeer peer)
    {
        foreach (var child in peer.GetChildren())
        {
            if (child is ControlAutomationPeer { Owner.IsEffectivelyVisible: true })
            {
                yield return child;

                foreach (var descendant in Visible(child))
                {
                    yield return descendant;
                }
            }
        }
    }
}
