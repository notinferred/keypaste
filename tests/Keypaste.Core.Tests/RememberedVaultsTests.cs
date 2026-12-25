using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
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
    public void What_was_chosen_for_quick_unlock_is_written_kept_across_a_read_and_forgotten_with_its_vault()
    {
        var forgotten = Existing("forgotten.kdbx");
        var on = Existing("on.kdbx");
        var off = Existing("off.kdbx");
        Remember(forgotten, on, off);
        var settingsFile = KeypasteHome.SettingsPath(_home);
        Assert.Null(AppSettings.Load(settingsFile).QuickUnlockChoiceFor(Of(on)));
        Assert.True(AppSettings.Save(settingsFile, AppSettings.Load(settingsFile).WithQuickUnlock(Of(forgotten), true).WithQuickUnlock(Of(on), true).WithQuickUnlock(Of(off), false)));

        Assert.True(AppSettings.Load(settingsFile).QuickUnlockChoiceFor(Of(forgotten)));
        Assert.True(RememberedVaults.Forget(_home, forgotten));

        var settings = AppSettings.Load(settingsFile);
        Assert.Null(settings.QuickUnlockChoiceFor(Of(forgotten)));
        Assert.True(settings.QuickUnlockChoiceFor(Of(on)));
        Assert.False(settings.QuickUnlockChoiceFor(Of(off)));
    }

    /// <summary>The file holds 32 sections at most, and a person may answer for more vaults than that.</summary>
    [Fact]
    public void A_hundred_vaults_answers_are_kept_in_one_section_that_leaves_room_for_every_other_setting()
    {
        var settingsFile = KeypasteHome.SettingsPath(_home);
        List<string> vaults = [.. Enumerable.Range(0, 100).Select(number => Path.Combine(_home, $"a folder with a \"quoted\" name {new string('x', 120)}", $"{number}.kdbx"))];

        for (var at = 0; at < vaults.Count; at++)
        {
            Assert.True(AppSettings.Save(settingsFile, AppSettings.Load(settingsFile).WithQuickUnlock(Of(vaults[at]), at % 3 != 0)));
        }

        Assert.True(LocalAccount.Hold(_home, Existing("held.kdbx")));
        var settings = AppSettings.Load(settingsFile);
        Assert.Equal(vaults.Select((_, at) => (bool?)(at % 3 != 0)), vaults.Select(vault => settings.QuickUnlockChoiceFor(Of(vault))));
        Assert.Single(File.ReadLines(settingsFile), "[[quick_unlock]]");
    }

    [Fact]
    public void What_is_no_vault_in_the_answers_and_a_vault_that_is_gone_leave_the_rest_as_they_are()
    {
        var on = Existing("on.kdbx");
        var off = Existing("off.kdbx");
        var both = Existing("both.kdbx");
        var gone = Existing("gone.kdbx");
        var settingsFile = KeypasteHome.SettingsPath(_home);
        File.WriteAllText(settingsFile, $"[[quick_unlock]]\non = \"nonsense {Of(gone).Key}  {Of(both).Key} {Of(on).Key} {Of(on).Key} {Of(on).Key.ToUpperInvariant()}!\"\noff = \"{Of(off).Key} {Of(both).Key}\"\n");
        File.Delete(gone);

        var settings = AppSettings.Load(settingsFile);

        Assert.Equal((true, true, false, false), (settings.QuickUnlockChoiceFor(Of(on)), settings.QuickUnlockChoiceFor(Of(gone)), settings.QuickUnlockChoiceFor(Of(off)), settings.QuickUnlockChoiceFor(Of(both))));
        Assert.Equal(4, settings.QuickUnlock.Count);
    }

    /// <summary>A list holds 4,096 characters: an answer past that is refused, never written over another.</summary>
    [Fact]
    public void An_answer_the_file_has_no_room_for_is_refused_and_every_earlier_one_stays()
    {
        var settingsFile = KeypasteHome.SettingsPath(_home);
        var full = Enumerable.Range(0, 240).Aggregate(AppSettings.Default, (settings, number) => settings.WithQuickUnlock(Of(Path.Combine(_home, $"{number}.kdbx")), true));
        Assert.True(AppSettings.Save(settingsFile, full));
        var before = File.ReadAllText(settingsFile);

        Assert.False(AppSettings.Save(settingsFile, full.WithQuickUnlock(Of(Path.Combine(_home, "one-more.kdbx")), true)));

        Assert.Equal(before, File.ReadAllText(settingsFile));
        Assert.True(AppSettings.Save(settingsFile, full.WithQuickUnlock(Of(Path.Combine(_home, "0.kdbx")), false)));
        Assert.False(AppSettings.Load(settingsFile).QuickUnlockChoiceFor(Of(Path.Combine(_home, "0.kdbx"))));
    }

    [Fact]
    public void A_key_a_newer_keypaste_wrote_beside_the_answers_is_kept()
    {
        var settingsFile = KeypasteHome.SettingsPath(_home);
        File.WriteAllText(settingsFile, "[[quick_unlock]]\nlater = 3\n");

        Assert.True(AppSettings.Save(settingsFile, AppSettings.Load(settingsFile).WithQuickUnlock(Of("a.kdbx"), true).WithQuickUnlock(Of("a.kdbx"), null)));

        Assert.Contains("later = 3", File.ReadLines(settingsFile));
    }

    /// <summary>Made in the app or by <c>keypaste init</c>, both through one creation.</summary>
    [Fact]
    public void A_vault_made_where_a_deleted_one_stood_takes_none_of_its_answer_and_leaves_the_others()
    {
        var path = Path.Combine(_home, "made.kdbx");
        var other = Existing("other.kdbx");
        var settingsFile = KeypasteHome.SettingsPath(_home);
        Assert.True(AppSettings.Save(settingsFile, AppSettings.Default.WithQuickUnlock(Of(path), true).WithQuickUnlock(Of(other), true)));
        Assert.True(VaultClaim.TryAcquire(_home, path, OwnerKind.CommandLine, out var claim, out _, out _));

        using (claim)
        {
            Assert.Equal(VaultCreationOutcome.Created, VaultCreation.TryCreate(claim, path, "a password", "a password", null, null, CheapKeyDerivation.Policy, out var created, out _));
            created!.Dispose();
        }

        var settings = AppSettings.Load(settingsFile);
        Assert.Null(settings.QuickUnlockChoiceFor(Of(path)));
        Assert.True(settings.QuickUnlockChoiceFor(Of(other)));
    }

    /// <summary>An unlock holds its vault in the account and may record it as the chosen one, beside another vault's unlock and Settings.</summary>
    [Fact]
    public async Task Changes_made_at_once_are_all_kept()
    {
        for (var round = 0; round < 10; round++)
        {
            List<string> vaults = [.. Enumerable.Range(0, 8).Select(number => Existing($"{number}.kdbx"))];

            await Task.WhenAll(vaults.Select(vault => Task.Run(() => LocalAccount.Hold(_home, vault), TestContext.Current.CancellationToken)));

            Assert.Equal(vaults, LocalAccount.Vaults(_home).Order(StringComparer.Ordinal));
            await Task.WhenAll(vaults.Select(vault => Task.Run(() => RememberedVaults.Forget(_home, vault), TestContext.Current.CancellationToken)));
            Assert.Empty(LocalAccount.Vaults(_home));
        }
    }

    [Fact]
    public void A_vault_found_elsewhere_keeps_what_was_chosen_for_its_quick_unlock()
    {
        var gone = Path.Combine(_home, "gone.kdbx");
        Remember(gone);
        var settingsFile = KeypasteHome.SettingsPath(_home);
        Assert.True(AppSettings.Save(settingsFile, AppSettings.Load(settingsFile).WithQuickUnlock(Of(gone), true)));
        var found = Existing(Path.Combine("moved", "vault.kdbx"));

        Assert.True(RememberedVaults.Relocate(_home, gone, found));

        var settings = AppSettings.Load(settingsFile);
        Assert.True(settings.QuickUnlockChoiceFor(Of(found)));
        Assert.Null(settings.QuickUnlockChoiceFor(Of(gone)));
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

    private VaultIdentity Of(string vault) => VaultIdentity.Of(_home, vault);
}
