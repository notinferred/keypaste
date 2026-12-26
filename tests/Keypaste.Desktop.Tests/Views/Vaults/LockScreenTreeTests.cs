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
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Vaults;

/// <summary>
/// What a screen reader finds on the vault screen and the lock screen: KeePassXC's databases by name, Create a vault and the foot's links, no
/// agent named on the lock, the YubiKey beside the key file, and Windows Hello or Touch ID before the master password where it can unlock.
/// </summary>
[Trait("Level", "UI")]
public sealed class LockScreenTreeTests
{
    [Fact]
    public Task The_vault_screen_names_KeePassXCs_databases_Create_a_vault_Open_a_file_and_the_terms() => HeadlessSession.On(() =>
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
        Assert.Contains("work.kdbx", names);
        Assert.Contains("Create a vault", names);
        Assert.Contains("Open a file…", names);
        Assert.Contains("Terms of use", names);
        Assert.DoesNotContain("Get started", names);
    });

    [Fact]
    public Task A_vault_without_a_slot_offers_every_kind_of_key_in_Use_a_key_and_the_screen_names_no_agent() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, hardwareKeys: new SoftwareYubiKey(new byte[20]));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var names = Names(window);
        Assert.Contains("Use a key", names);
        Assert.DoesNotContain(names, name => name.Contains("agent", StringComparison.OrdinalIgnoreCase));

        var useAKey = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "UseAKey");
        var (menu, _) = Rendering.Menus.Open(useAKey);
        var kinds = menu.Items.OfType<MenuItem>().Where(item => item.IsVisible).ToList();
        Assert.Equal(["Key file…", "Hardware key"], kinds.Select(item => item.Header as string));
        kinds[1].Command!.Execute(null);
        menu.Hide();

        names = Names(window);
        Assert.Contains("YubiKey", names);
        Assert.Contains("slot 2", names);
        Assert.DoesNotContain("Use a key", names);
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
        Assert.Contains("YubiKey", names);
        Assert.Contains("slot 2", names);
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
        session.TurnedOnEarlier(fixture.Path_);
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        Assert.True(session.CanResume(session.VaultPath));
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
