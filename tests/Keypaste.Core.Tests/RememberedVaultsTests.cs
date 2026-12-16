using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A vault removed or found elsewhere changes every list that names it: the recent vaults, the account and the chosen vault.</summary>
[Trait("Level", "Integration")]
public sealed class RememberedVaultsTests : IDisposable
{
    private static readonly DateTimeOffset _monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-remembered-tests-").FullName;

    private string RecentFile => KeypasteHome.RecentPath(_home);

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void Forgetting_the_chosen_vault_takes_it_off_every_list_and_chooses_the_most_recent_vault_still_there()
    {
        var removed = Existing("removed.kdbx");
        var gone = Path.Combine(_home, "gone.kdbx");
        var kept = Existing("kept.kdbx");
        var older = Existing("older.kdbx");
        Remember(removed, gone, kept, older);
        Assert.True(LocalAccount.Hold(_home, older));
        Assert.True(LocalAccount.Hold(_home, removed));
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_home, removed, onlyIfNone: false));

        Assert.True(RememberedVaults.Forget(_home, removed));

        Assert.Equal([gone, kept, older], RecentVaults.Load(RecentFile).Select(vault => vault.Path));
        Assert.Equal([older], LocalAccount.Vaults(_home));
        Assert.Equal(kept, ChosenVault.Read(_home));
        Assert.True(File.Exists(removed));
    }

    [Fact]
    public void Forgetting_another_vault_leaves_the_chosen_one_and_forgetting_the_last_chooses_none()
    {
        var chosen = Existing("chosen.kdbx");
        var other = Existing("other.kdbx");
        Remember(chosen, other);
        ChosenVault.Choose(_home, chosen, onlyIfNone: false);

        Assert.True(RememberedVaults.Forget(_home, other));
        Assert.Equal(chosen, ChosenVault.Read(_home));

        Assert.True(RememberedVaults.Forget(_home, chosen));
        Assert.Null(ChosenVault.Read(_home));
        Assert.Empty(RecentVaults.Load(RecentFile));
    }

    [Fact]
    public void Forgetting_a_vault_forgets_the_kinds_New_item_made_last_in_it()
    {
        var forgotten = Existing("forgotten.kdbx");
        var kept = Existing("kept.kdbx");
        Remember(forgotten, kept);
        var settingsFile = KeypasteHome.SettingsPath(_home);
        Assert.True(AppSettings.Save(settingsFile, AppSettings.Load(settingsFile).WithKindUsed(forgotten, "SshKey").WithKindUsed(kept, "Wifi")));

        Assert.True(RememberedVaults.Forget(_home, forgotten));

        var settings = AppSettings.Load(settingsFile);
        Assert.Empty(settings.KindsUsedIn(forgotten));
        Assert.Equal(["Wifi"], settings.KindsUsedIn(kept));
        Assert.DoesNotContain("forgotten", File.ReadAllText(settingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void A_vault_found_elsewhere_keeps_the_kinds_New_item_made_last_in_it()
    {
        var gone = Path.Combine(_home, "gone.kdbx");
        Remember(gone);
        var settingsFile = KeypasteHome.SettingsPath(_home);
        Assert.True(AppSettings.Save(settingsFile, AppSettings.Load(settingsFile).WithKindUsed(gone, "Server")));
        var found = Existing(Path.Combine("moved", "vault.kdbx"));

        Assert.True(RememberedVaults.Relocate(_home, gone, found));

        var settings = AppSettings.Load(settingsFile);
        Assert.Equal(["Server"], settings.KindsUsedIn(found));
        Assert.Empty(settings.KindsUsedIn(gone));
    }

    [Fact]
    public void A_quick_unlock_turned_off_is_written_kept_across_a_read_and_forgotten_with_its_vault()
    {
        var forgotten = Existing("forgotten.kdbx");
        var kept = Existing("kept.kdbx");
        Remember(forgotten, kept);
        var settingsFile = KeypasteHome.SettingsPath(_home);
        Assert.True(AppSettings.Save(settingsFile, AppSettings.Load(settingsFile).WithQuickUnlockOff(forgotten, true).WithQuickUnlockOff(kept, true)));

        Assert.True(AppSettings.Load(settingsFile).QuickUnlockIsOff(forgotten));
        Assert.True(RememberedVaults.Forget(_home, forgotten));

        var settings = AppSettings.Load(settingsFile);
        Assert.False(settings.QuickUnlockIsOff(forgotten));
        Assert.True(settings.QuickUnlockIsOff(kept));
        Assert.False(settings.WithQuickUnlockOff(kept, false).QuickUnlockIsOff(kept));
    }

    [Fact]
    public void A_vault_found_elsewhere_keeps_its_quick_unlock_off()
    {
        var gone = Path.Combine(_home, "gone.kdbx");
        Remember(gone);
        var settingsFile = KeypasteHome.SettingsPath(_home);
        Assert.True(AppSettings.Save(settingsFile, AppSettings.Load(settingsFile).WithQuickUnlockOff(gone, true)));
        var found = Existing(Path.Combine("moved", "vault.kdbx"));

        Assert.True(RememberedVaults.Relocate(_home, gone, found));

        var settings = AppSettings.Load(settingsFile);
        Assert.True(settings.QuickUnlockIsOff(found));
        Assert.False(settings.QuickUnlockIsOff(gone));
    }

    [Fact]
    public void A_missing_vault_found_elsewhere_is_named_by_its_new_file_on_every_list_keeping_its_key_file()
    {
        var gone = Path.Combine(_home, "gone.kdbx");
        var keyfile = Existing("vault.keyx");
        var other = Existing("other.kdbx");
        RecentVaults.Save(RecentFile, [new RecentVault(other, _monday), new RecentVault(gone, _monday.AddDays(-1), keyfile)]);
        LocalAccount.Hold(_home, gone);
        ChosenVault.Choose(_home, gone, onlyIfNone: false);
        var found = Existing(Path.Combine("moved", "vault.kdbx"));

        Assert.True(RememberedVaults.Relocate(_home, gone, found));

        Assert.Equal(
            [new RecentVault(other, _monday), new RecentVault(found, _monday.AddDays(-1), keyfile)],
            RecentVaults.Load(RecentFile));
        Assert.Equal([found], LocalAccount.Vaults(_home));
        Assert.Equal(found, ChosenVault.Read(_home));
    }

    [Fact]
    public void A_missing_vault_found_where_a_listed_vault_already_is_leaves_that_one_listed_once()
    {
        var gone = Path.Combine(_home, "gone.kdbx");
        var listed = Existing("listed.kdbx");
        Remember(listed, gone);
        LocalAccount.Hold(_home, gone);
        LocalAccount.Hold(_home, listed);

        Assert.True(RememberedVaults.Relocate(_home, gone, listed));

        Assert.Equal([listed], RecentVaults.Load(RecentFile).Select(vault => vault.Path));
        Assert.Equal([listed], LocalAccount.Vaults(_home));
    }

    private string Existing(string name)
    {
        var path = Path.Combine(_home, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1]);
        return path;
    }

    /// <summary>Remembers the vaults, the first the most recent.</summary>
    private void Remember(params string[] vaults) =>
        Assert.True(RecentVaults.Save(RecentFile, [.. vaults.Select((vault, i) => new RecentVault(vault, _monday.AddHours(-i)))]));
}
