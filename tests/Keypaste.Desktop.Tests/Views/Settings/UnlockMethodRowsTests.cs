using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Settings;

/// <summary>Each unlock method's button says Add… while the vault has none and Change… once it has one, and a screen reader hears the same act.</summary>
[Trait("Level", "UI")]
public sealed class UnlockMethodRowsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_methods_button_and_its_name_say_the_same_act(bool password) => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        var path = Path.Combine(home.Path, "vault.kdbx");
        var keyfile = Path.Combine(home.Path, "vault.keyx");

        using (var vault = ClaimedVault.Create(path, TempVault.Password))
        {
            vault.Save();
        }

        if (!password)
        {
            Assert.Equal(KeyfileCreationOutcome.Created, VaultKeyfile.Create(keyfile, out _));
            ForeignEdit.InFile(path, TempVault.Password, database =>
            {
                database.MasterKey = new KeePassLib.Keys.CompositeKey();
                database.MasterKey.AddUserKey(new KeePassLib.Keys.KcpKeyFile(keyfile));
            });
        }

        var key = new SoftwareYubiKey(new byte[20]);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path, hardwareKeys: key);
        using var master = TempVault.Secret(password ? TempVault.Password : string.Empty);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value, password ? null : keyfile));
        using var settings = new SettingsViewModel(session, home.Path, new DesktopPreferences(home.Path), new FakeVaultFilePicker()) { Section = SettingsSectionChoice.ThisVault };
        var window = new Window { Width = 1280, Height = 1200, Content = new SettingsView { DataContext = settings } };
        window.Show();
        WindowInput.Drain();

        Assert.Equal(password ? ("Change…", "Change the master password") : ("Add…", "Add a master password"), Said("ChangePassword"));
        Assert.Equal(password ? ("Add…", "Add a key file") : ("Change…", "Change the key file"), Said("ChangeKeyfile"));
        Assert.Equal(("Add…", "Add a YubiKey"), Said("ChangeHardwareKey"));
        window.Close();

        (string?, string?) Said(string name)
        {
            var button = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name && button.IsEffectivelyVisible);
            return (button.Content as string, AutomationProperties.GetName(button));
        }
    });
}
