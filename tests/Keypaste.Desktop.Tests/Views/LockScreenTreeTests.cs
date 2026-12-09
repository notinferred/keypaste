using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Audit;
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
/// What a screen reader finds on the welcome and the lock screen: KeePassXC's databases by
/// name, no word about agents, the YubiKey beside the key file, and Windows Hello or Touch ID at the password's end where it can unlock.
/// </summary>
[Trait("Level", "UI")]
public sealed class LockScreenTreeTests
{
    [Fact]
    public Task The_welcome_lists_KeePassXCs_databases_and_names_no_agent() => HeadlessSession.On(() =>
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
        Assert.Contains("work", names);
        Assert.Contains("Create a vault…", names);
        Assert.Contains("Open a vault…", names);
        Assert.DoesNotContain(names, name => name.Contains("agent", StringComparison.OrdinalIgnoreCase));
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
        RecentVaults.Save(KeypasteHome.RecentPath(fixture.Home), [new RecentVault(fixture.Path_, DateTimeOffset.UtcNow, HardwareKeySlot: 2)]);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, hardwareKeys: new SoftwareYubiKey(new byte[20]));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var names = Names(window);
        Assert.Contains("YubiKey · slot 2", names);
        Assert.Contains("Unlock without a YubiKey", names);
    });

    /// <summary>
    /// A vault Windows Hello or Touch ID can open again offers it by its own name at the end of the master password's field,
    /// or on a Mac with no fingerprint to read the Mac's password, and Unlock stays the one filled action.
    /// </summary>
    [Theory]
    [InlineData("Windows Hello", false, "Unlock with Windows Hello")]
    [InlineData("Touch ID", false, "Unlock with Touch ID")]
    [InlineData("Touch ID", true, "Unlock with your Mac password")]
    public Task A_vault_its_quick_unlock_can_resume_offers_it_in_the_password_field_with_Unlock_the_one_filled_action(string keys, bool asksPassword, string label) => HeadlessSession.On(() =>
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
        Assert.Contains("Unlock", names);
        Assert.DoesNotContain("Use master password", names);
        Assert.DoesNotContain(names, name => name.Contains("agent", StringComparison.OrdinalIgnoreCase));

        var quick = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "QuickUnlock");
        Assert.Equal(label, AutomationProperties.GetName(quick));
        var unlock = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Unlock");
        AccentElements.AssertOne(window, unlock, $"the lock screen offering {keys}");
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
