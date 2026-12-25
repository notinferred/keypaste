using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Vaults;

/// <summary>
/// The vault screen offers the databases KeePassXC last opened, and the lock screen offers the YubiKey
/// beside the key file, chosen already where the vault's recent entry records a slot.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FirstRunTests : IDisposable
{
    private readonly TempHome _home = new();
    private readonly TempHome _files = new();
    private readonly AppVaultSession _session;
    private int _unlocked;

    public FirstRunTests() => _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _home.Path);

    private string Ini => Path.Combine(_files.Path, "keepassxc.ini");

    public void Dispose()
    {
        _session.Dispose();
        _home.Dispose();
        _files.Dispose();
    }

    [Fact]
    public async Task With_no_recent_vault_the_screen_offers_KeePassXCs_databases_and_choosing_one_unlocks_it()
    {
        var work = MakeVault("work.kdbx");
        var home = MakeVault("home.kdbx");
        File.WriteAllText(
            Ini,
            $"[General]\r\nLastActiveDatabase={home.Replace('\\', '/')}\r\nLastOpenedDatabases={Qt(work)}, {Qt(home)}\r\nLastDatabases={Qt(work)}, {Qt(home)}\r\n");
        var before = File.ReadAllBytes(Ini);

        using var model = NewModel(Ini);

        Assert.False(model.HasSelection);
        Assert.True(model.OffersKeePassXc);
        Assert.Equal([home, work], model.KeePassXc.Select(item => item.Path));
        Assert.Equal(["home.kdbx", "work.kdbx"], model.KeePassXc.Select(item => item.ToString()));

        model.SelectedKeePassXc = model.KeePassXc[0];

        Assert.Equal(home, model.SelectedPath);
        Assert.False(model.OffersKeePassXc);
        Type(model, TempVault.Password);
        await model.UnlockAsync();

        Assert.Equal(1, _unlocked);
        Assert.Equal(home, Assert.Single(RecentVaults.Load(KeypasteHome.RecentPath(_home.Path))).Path);
        Assert.Equal(before, File.ReadAllBytes(Ini));
    }

    [Fact]
    public void Without_KeePassXCs_settings_the_screen_lists_nothing_names_no_vault_and_is_the_create_form()
    {
        using var model = NewModel(Ini);

        Assert.False(model.OffersKeePassXc);
        Assert.Empty(model.KeePassXc);
        Assert.Empty(model.Heading);
        Assert.Equal(FirstRunStep.Form, model.FirstRun!.Step);
        Assert.True(model.IsCreating);
        Assert.False(model.OffersBackFromCreate);
    }

    [Fact]
    public void A_recent_vault_is_selected_and_KeePassXC_is_not_read()
    {
        var remembered = MakeVault("remembered.kdbx");
        RecentVaults.Save(KeypasteHome.RecentPath(_home.Path), [new RecentVault(remembered, AppClock.Start)]);
        File.WriteAllText(Ini, $"[General]\nLastDatabases={Qt(MakeVault("other.kdbx"))}\n");

        using var model = NewModel(Ini);

        Assert.Equal(remembered, model.SelectedPath);
        Assert.False(model.OffersKeePassXc);
        Assert.Empty(model.KeePassXc);
    }

    [Fact]
    public async Task A_vault_another_writer_remembered_survives_this_screen_forgetting_and_remembering_others()
    {
        var first = MakeVault("first.kdbx");
        var second = MakeVault("second.kdbx");
        var added = MakeVault("added.kdbx");
        var recent = KeypasteHome.RecentPath(_home.Path);
        RecentVaults.Save(recent, [new RecentVault(first, AppClock.Start), new RecentVault(second, AppClock.Start)]);

        using var model = NewModel(Ini);
        RecentVaults.Save(recent, RecentVaults.Remember(RecentVaults.Load(recent), added, AppClock.Start));

        model.Forget(second);

        Assert.Equal([added, first], RecentVaults.Load(recent).Select(vault => vault.Path).Order(StringComparer.Ordinal));

        model.SelectedRecent = model.Recent.Single(item => item.Path == first);
        Type(model, TempVault.Password);
        await model.UnlockAsync();

        Assert.Equal(1, _unlocked);
        Assert.Equal([added, first], RecentVaults.Load(recent).Select(vault => vault.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_database_that_is_not_a_vault_is_refused_where_it_is_chosen()
    {
        var imposter = Path.Combine(_files.Path, "imposter.kdbx");
        File.WriteAllText(imposter, "not a vault");
        File.WriteAllText(Ini, $"[General]\nLastDatabases={Qt(imposter)}\n");

        using var model = NewModel(Ini);
        model.SelectedKeePassXc = Assert.Single(model.KeePassXc);

        Assert.False(model.HasSelection);
        Assert.True(model.HasLooseError);
        Assert.Equal("That isn't a KeePass vault. Choose a .kdbx file.", model.Message);
    }

    [Fact]
    public void Where_a_build_reaches_YubiKeys_the_form_offers_one_and_a_vault_remembered_with_a_slot_has_it_chosen()
    {
        using var keyed = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _home.Path, hardwareKeys: new SoftwareYubiKey(new byte[20]));
        var plain = MakeVault("plain.kdbx");
        var slotted = MakeVault("slotted.kdbx");
        RecentVaults.Save(
            KeypasteHome.RecentPath(_home.Path),
            [new RecentVault(slotted, AppClock.Start, HardwareKeySlot: 1), new RecentVault(plain, AppClock.Start)]);

        using var model = new UnlockViewModel(keyed, _home.Path, new FakeVaultFilePicker(), () => { });

        Assert.Equal(slotted, model.SelectedPath);
        Assert.True(model.OffersHardwareKey);
        Assert.Equal("YubiKey · slot 1", model.HardwareKeyLabel);

        model.SelectedRecent = model.Recent.Single(item => item.Path == plain);
        Assert.False(model.UsesHardwareKey);
        Assert.True(model.UseHardwareKeyCommand.CanExecute(null));
    }

    private UnlockViewModel NewModel(string? keePassXcConfig) =>
        new(_session, _home.Path, new FakeVaultFilePicker(), () => _unlocked++, keePassXcConfigs: () => keePassXcConfig is null ? [] : [keePassXcConfig]);

    private string MakeVault(string name)
    {
        var path = Path.Combine(_files.Path, name);
        using var vault = ClaimedVault.Create(path, TempVault.Password);
        vault.Save();
        return path;
    }

    /// <summary>A path as QSettings writes it, backslashes doubled.</summary>
    private static string Qt(string path) => path.Replace(@"\", @"\\", StringComparison.Ordinal);

    private static void Type(UnlockViewModel model, string password)
    {
        model.ClearPassword();

        foreach (var c in password)
        {
            model.Type(c);
        }
    }
}
