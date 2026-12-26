using System.Text;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Recommendations;
using Keypaste.Core.Settings;
using Keypaste.Core.SiteIcons;
using Xunit;

namespace Keypaste.Core.Tests.SiteIcons;

/// <summary>
/// The icon library's answers saved beside a vault: readable only with that vault open, about its own items' websites alone, and gone
/// wherever the vault is forgotten. Anything else in the file's place is no file.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SavedSiteIconsTests : IDisposable
{
    private const string _password = "correct horse battery staple";
    private const string _next = "a different horse entirely";
    private const string _square = "M2 2H22V22H2Z";

    private static readonly DateTimeOffset _asked = new(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-saved-icons-").FullName;

    private string VaultPath => Path.Combine(_home, "vault.kdbx");

    private VaultIdentity Identity => VaultIdentity.Of(_home, VaultPath);

    private string IconsPath => KeypasteHome.SiteIconsPath(_home, Identity);

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void What_is_saved_is_found_at_the_next_unlock_and_names_no_website_on_the_disk()
    {
        using (var vault = Seed("https://github.com/login", "https://none.example.org"))
        {
            var icons = Open(vault);
            icons.Keep(vault, "github.com", Answer("github.com"));
            icons.Keep(vault, "example.org", new SavedSiteIcon(SiteIconSet.None, _asked));
            SaveWithKey(icons, vault);
        }

        var bytes = File.ReadAllBytes(IconsPath);
        Assert.Equal(SavedSiteIcons.Step, bytes.Length);
        Assert.Equal(Identity.Key, Path.GetFileName(IconsPath));

        foreach (var name in new[] { "github", "example", _square })
        {
            Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(name)));
        }

        using var again = ClaimedVault.Open(VaultPath, _password);
        var saved = Open(again);
        Assert.Equal(_asked, saved.Find("github.com")!.Asked);
        Assert.NotNull(saved.Find("github.com")!.Icons.For("github.com"));
        Assert.Null(saved.Find("example.org")!.Icons.For("none.example.org"));
        Assert.Null(saved.Find("gitlab.com"));
        Assert.False(saved.HasUnwritten);
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("version")]
    [InlineData("short")]
    [InlineData("empty")]
    [InlineData("plain")]
    [InlineData("large")]
    [InlineData("other vault")]
    public void A_file_that_is_not_this_vaults_own_is_no_file(string what)
    {
        using var vault = Seed("https://github.com");
        SaveGithub(vault);
        var bytes = File.ReadAllBytes(IconsPath);

        switch (what)
        {
            case "changed":
                bytes[^100] ^= 1;
                break;
            case "version":
                // The number at the end of the first line, which the encryption also covers.
                bytes["keypaste site-icons ".Length]++;
                break;
            case "short":
                bytes = bytes[..^1];
                break;
            case "empty":
                bytes = [];
                break;
            case "plain":
                bytes = Encoding.ASCII.GetBytes($"github.com 0 1\ngithub.com {_square}\n".PadRight(SavedSiteIcons.Step));
                break;
            case "large":
                bytes = new byte[SavedSiteIcons.MaximumText + (4 * SavedSiteIcons.Step)];
                break;
        }

        var identity = what == "other vault" ? VaultIdentity.Of(_home, Path.Combine(_home, "other.kdbx")) : Identity;
        File.WriteAllBytes(KeypasteHome.SiteIconsPath(_home, identity), bytes);

        Assert.Null(SavedSiteIcons.Open(_home, identity, vault).Find("github.com"));
    }

    [Fact]
    public void Another_vaults_key_does_not_open_it()
    {
        using var vault = Seed("https://github.com");
        SaveGithub(vault);
        using var other = ClaimedVault.Create(Path.Combine(_home, "other.kdbx"), _password);
        SaveKeyAlone(other);

        Assert.Null(SavedSiteIcons.Open(_home, Identity, other).Find("github.com"));
        Assert.NotNull(SavedSiteIcons.Open(_home, Identity, vault).Find("github.com"));
    }

    [Fact]
    public void Each_write_is_under_another_nonce()
    {
        using var vault = Seed("https://github.com");
        var icons = SaveGithub(vault);
        var first = File.ReadAllBytes(IconsPath);
        icons.Keep(vault, "github.com", Answer("github.com"));
        Assert.True(icons.Write(vault));

        Assert.NotEqual(first.AsSpan(0, 64).ToArray(), File.ReadAllBytes(IconsPath).AsSpan(0, 64).ToArray());
    }

    [Fact]
    public void A_vault_without_the_website_keeps_nothing_and_gets_no_key()
    {
        using var vault = Seed();
        var before = File.ReadAllBytes(VaultPath);
        var icons = Open(vault);
        icons.Keep(vault, "github.com", Answer("github.com"));

        Assert.False(icons.HasUnwritten);
        Assert.False(icons.SaveKey(vault));
        Assert.False(icons.Write(vault));
        Assert.Null(SiteIconKey.Of(vault));
        Assert.Equal(before, File.ReadAllBytes(VaultPath));
        Assert.False(File.Exists(IconsPath));
    }

    [Fact]
    public void Websites_in_the_recycle_bin_or_keypastes_own_records_are_not_the_vaults()
    {
        using var vault = Seed("https://github.com", "https://gitlab.com");
        Assert.Equal(["github.com", "gitlab.com"], vault.ReadIconSites().Order(StringComparer.Ordinal));

        vault.RemoveEntry(new EntryName(string.Empty, "item 1"));
        Assert.Equal(["github.com"], vault.ReadIconSites());
    }

    [Fact]
    public void A_website_no_item_has_any_more_goes_at_the_next_write()
    {
        using var vault = Seed("https://github.com", "https://gitlab.com");
        var icons = Open(vault);
        icons.Keep(vault, "gitlab.com", Answer("gitlab.com"));
        SaveWithKey(icons, vault);

        vault.RemoveEntry(new EntryName(string.Empty, "item 1"));
        vault.Save();
        icons.ItemsChanged();
        icons.Keep(vault, "github.com", Answer("github.com"));
        Assert.True(icons.Write(vault));

        var saved = Open(vault);
        Assert.NotNull(saved.Find("github.com"));
        Assert.Null(saved.Find("gitlab.com"));
    }

    [Fact]
    public void Past_its_size_the_answers_asked_for_longest_ago_are_left_out()
    {
        const int sites = 40;
        using var vault = Seed([.. Enumerable.Range(0, sites).Select(i => $"https://site{i}.com")]);
        var icons = Open(vault);
        var long_ = $"M0 0{string.Concat(Enumerable.Repeat("L1 1", 15_000))}Z";

        for (var i = 0; i < sites; i++)
        {
            Assert.True(SiteIconSet.TryRead($"site{i}.com", Encoding.ASCII.GetBytes($"site{i}.com {long_}\n"), out var set));
            icons.Keep(vault, $"site{i}.com", new SavedSiteIcon(set, _asked.AddMinutes(i)));
        }

        SaveWithKey(icons, vault);

        Assert.InRange(new FileInfo(IconsPath).Length, SavedSiteIcons.MaximumText - SavedSiteIcons.Step, SavedSiteIcons.MaximumText + SavedSiteIcons.Step);
        var saved = Open(vault);
        Assert.Null(saved.Find("site0.com"));
        Assert.NotNull(saved.Find($"site{sites - 1}.com"));
    }

    /// <summary>The key goes along with whatever save comes first, here an ordinary edit's, and until it is in the file nothing is written under it.</summary>
    [Fact]
    public void The_first_save_carries_the_key_and_nothing_is_written_before_it()
    {
        using var vault = Seed("https://github.com");
        var icons = Open(vault);
        icons.Keep(vault, "github.com", Answer("github.com"));
        Assert.False(icons.Write(vault));
        Assert.True(icons.HasUnwritten);
        Assert.False(File.Exists(IconsPath));

        vault.AddTag(new EntryName(string.Empty, "item 0"), "edited");
        vault.Save();

        using (var file = Vault.OpenReadOnly(VaultPath, _password))
        {
            Assert.NotNull(SiteIconKey.Of(file));
        }

        Assert.False(icons.SaveKey(vault));
        Assert.True(icons.Write(vault));
    }

    /// <summary>An agent's setting is saved through SaveOnly, which refuses a vault holding other changes: a save that failed with the key in it must not leave one.</summary>
    [Fact]
    public void A_save_that_fails_with_the_key_leaves_no_change_and_the_next_setting_is_saved()
    {
        using var vault = Seed("https://github.com");
        var before = File.ReadAllBytes(VaultPath);
        var icons = Open(vault);
        icons.Keep(vault, "github.com", Answer("github.com"));
        var setting = new EntryName(ReservedGroups.Agents, "claude-code");
        bool Never(Vault edited, out Action? undo) => edited.WriteRecord(setting, Agents.AcafIds.Agent, "acaf", """{"acaf":1,"mode":"never"}""", out undo);

        Assert.True(Never(vault, out var takeBack));
        Assert.ThrowsAny<Exception>(() => vault.SaveWaiting(_ => { }, attempts: 1, duringAttempt: _ => throw new IOException("There is not enough space on the disk.")));
        takeBack!();

        Assert.Equal(VaultSaveStatus.Saved, vault.SaveState().Status);
        Assert.False(icons.Write(vault));
        Assert.Equal(before, File.ReadAllBytes(VaultPath));

        Assert.True(vault.SaveOnly(edited => Never(edited, out _)));
        using var file = Vault.OpenReadOnly(VaultPath, _password);
        Assert.Contains(file.ReadRecords(ReservedGroups.Agents, "acaf"), record => record.Title == setting.Title);
        Assert.NotNull(SiteIconKey.Of(file));
        Assert.True(icons.Write(vault));
    }

    [Fact]
    public void A_setting_refused_for_other_unsaved_changes_adds_no_key()
    {
        using var vault = Seed("https://github.com");
        var icons = Open(vault);
        icons.Keep(vault, "github.com", Answer("github.com"));
        vault.AddTag(new EntryName(string.Empty, "item 0"), "unsaved");

        Assert.False(vault.SaveOnly(_ => true));
        Assert.False(icons.SaveKey(vault));
        Assert.Null(SiteIconKey.Of(vault));
    }

    [Fact]
    public void A_key_that_cant_be_made_never_stops_the_save()
    {
        using var vault = Seed("https://github.com");
        var icons = Open(vault);
        icons.WriteKey = _ => throw new InvalidOperationException("injected");
        icons.Keep(vault, "github.com", Answer("github.com"));
        var item = new EntryName(string.Empty, "item 0");

        Assert.True(vault.SaveOnly(edited => edited.AddTag(item, "setting")));

        Assert.Equal(VaultSaveStatus.Saved, vault.SaveState().Status);
        Assert.False(icons.Write(vault));
        using var file = Vault.OpenReadOnly(VaultPath, _password);
        Assert.Equal(["setting"], file.Tags(item));
        Assert.Null(SiteIconKey.Of(file));
    }

    /// <summary>A vault marked read-only gets no key, reports nothing and keeps its answers in memory; one that has its key already saves them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_read_only_vault_gets_no_key_and_is_left_as_it_is(bool hasKey)
    {
        using var vault = Seed("https://github.com");

        if (hasKey)
        {
            SaveGithub(vault);
            File.Delete(IconsPath);
        }

        var icons = Open(vault);
        var before = File.ReadAllBytes(VaultPath);
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);
        icons.Keep(vault, "github.com", Answer("github.com"));

        Assert.False(icons.SaveKey(vault));
        Assert.Equal(hasKey, icons.Write(vault));
        Assert.Equal(hasKey, SiteIconKey.Of(vault) is not null);
        Assert.NotNull(icons.Find("github.com"));
        Assert.Equal(VaultSaveStatus.Saved, vault.SaveState().Status);
        Assert.Equal(before, File.ReadAllBytes(VaultPath));
    }

    /// <summary>As hidden as every other record of keypaste's: from lists, search, agents allowed everything, browsers and Security's checks.</summary>
    [Fact]
    public void Nothing_lists_finds_or_releases_the_key()
    {
        using var vault = Seed("https://github.com");
        SaveGithub(vault);
        var key = Convert.ToBase64String(SiteIconKey.Of(vault)!);
        var name = new EntryName(ReservedGroups.Keys, ReservedGroups.SiteIconsKey);
        Assert.Single(vault.ReadEntries(includeReserved: true), entry => entry.GroupPath == name.GroupPath && entry.Title == name.Title);

        Assert.DoesNotContain(vault.ReadEntries(), entry => ReservedGroups.IsReserved(entry.GroupPath));
        Assert.Empty(vault.Search(ReservedGroups.SiteIconsKey));
        Assert.Empty(vault.Search(key));
        Assert.Equal(SavedRead.Current, vault.ReadSavedIndex(showsUsername: true, showsLinkedHosts: true, out var index));
        Assert.DoesNotContain(index!, entry => ReservedGroups.IsReserved(entry.Listing.Name.GroupPath));
        Assert.Equal(SavedRead.Current, vault.ReadSavedBrowserItems(out var items));
        Assert.DoesNotContain(items!, item => ReservedGroups.IsReserved(item.Name.GroupPath));
        Assert.DoesNotContain(PasswordHealthCheck.Check(vault, _asked).Items, item => ReservedGroups.IsReserved(item.Entry.GroupPath));

        Assert.True(EntryExposure.TryCreate(["**", ".keypaste/**"], out var everything, out var error), error);
        Assert.True(new Approval.VaultEntryNameLister(() => vault).TryList(everything, out var names, out _));
        Assert.DoesNotContain(names, entry => ReservedGroups.IsReserved(entry.Name.GroupPath));
        Assert.Equal(ExposureReach.None, everything.Reach(name, []));
    }

    [Fact]
    public void A_vault_opened_to_read_shows_what_was_saved_and_gets_no_key()
    {
        using (var vault = Seed("https://github.com"))
        {
            SaveGithub(vault);
        }

        using (var open = Vault.OpenReadOnly(VaultPath, _password))
        {
            Assert.NotNull(Open(open).Find("github.com"));
        }

        File.Delete(IconsPath);
        var other = Path.Combine(_home, "other.kdbx");

        using (var created = ClaimedVault.Create(other, _password))
        {
            created.AddEntry(new VaultEntry { Title = "item", Password = "x", Url = "https://github.com" });
            created.Save();
        }

        var before = File.ReadAllBytes(other);
        using var reading = Vault.OpenReadOnly(other, _password);
        var icons = SavedSiteIcons.Open(_home, VaultIdentity.Of(_home, other), reading);
        icons.Keep(reading, "github.com", Answer("github.com"));
        Assert.False(icons.Write(reading));
        Assert.Equal(before, File.ReadAllBytes(other));
    }

    [Fact]
    public void A_new_password_brings_another_key_in_the_same_save_and_the_old_file_goes()
    {
        using var claim = Claim();
        byte[] old;

        using (var vault = Seed(claim, "https://github.com"))
        {
            SaveGithub(vault);
            old = SiteIconKey.Of(vault)!;
            var saves = 0;
            vault.AddBeforeEachSave(_ =>
            {
                saves++;
                return false;
            });

            Assert.Equal(VaultAccessOutcome.Changed, vault.ChangeAccess(new VaultAccessChange(true, AccessKeyfileChange.Keep), _next, _next).Outcome);
            Assert.Equal(1, saves);
        }

        Assert.False(File.Exists(IconsPath));

        using (var kept = Vault.OpenReadOnly(VaultBackups.List(VaultPath)[0].Path, _password))
        {
            Assert.Equal(old, SiteIconKey.Of(kept));
        }

        using var changed = Vault.OpenReadOnly(VaultPath, _next, null);
        Assert.NotNull(SiteIconKey.Of(changed));
        Assert.NotEqual(old, SiteIconKey.Of(changed));
    }

    [Fact]
    public void A_password_change_that_fails_keeps_the_key_and_the_file()
    {
        using var claim = Claim();
        using var vault = Seed(claim, "https://github.com");
        SaveGithub(vault);
        var key = SiteIconKey.Of(vault);
        List<EntryName> edited = [];
        vault.Edited += (_, edit) => edited.AddRange(edit.Entries);

        Assert.Throws<VaultException>(() => vault.ChangeAccess(
            new VaultAccessChange(true, AccessKeyfileChange.Keep), _next, _next, duringAttempt: _ => throw new InvalidOperationException("injected")));

        Assert.Equal(key, SiteIconKey.Of(vault));
        Assert.Empty(edited);
        Assert.Equal(VaultSaveStatus.Saved, vault.SaveState().Status);
        Assert.NotNull(Open(vault).Find("github.com"));
    }

    [Fact]
    public void A_password_change_in_a_vault_without_a_key_makes_none()
    {
        using var claim = Claim();
        using var vault = Seed(claim, "https://github.com");
        vault.ChangeAccess(new VaultAccessChange(true, AccessKeyfileChange.Keep), _next, _next);

        using var changed = Vault.OpenReadOnly(VaultPath, _next, null);
        Assert.Null(SiteIconKey.Of(changed));
    }

    /// <summary>Two computers each gave their copy a key before either saw the other's: the merged vault holds one, and says nothing of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_copies_that_each_made_a_key_merge_into_one_and_nothing_is_reported(bool theirsLater)
    {
        Seed("https://github.com").Dispose();
        var elsewhere = Path.Combine(_home, "elsewhere.kdbx");
        File.Copy(VaultPath, elsewhere);
        var start = DateTimeOffset.UtcNow;
        byte[] theirs;

        using (var copy = ClaimedVault.Open(elsewhere, _password, new ManualClock(start.AddHours(theirsLater ? 2 : 1))))
        {
            SaveKeyAlone(copy);
            theirs = SiteIconKey.Of(copy)!;
        }

        using var open = ClaimedVault.Open(VaultPath, _password, new ManualClock(start.AddHours(theirsLater ? 1 : 2)));
        SaveGithub(open);
        var mine = SiteIconKey.Of(open)!;
        File.Copy(elsewhere, VaultPath, overwrite: true);

        var merge = open.MergeAnotherSave();
        using var merged = merge.Copy;

        Assert.NotNull(merged);
        Assert.Empty(merge.Report!.Conflicts);
        Assert.Empty(merge.Report.Kept);
        Assert.Empty(merge.Report.Combined);
        Assert.Single(merged.ReadRecords(ReservedGroups.Keys, SiteIconKey.KeyField), record => record.Title == ReservedGroups.SiteIconsKey);
        Assert.Equal(theirsLater ? theirs : mine, SiteIconKey.Of(merged));
        Assert.Equal(theirsLater, Open(merged).Find("github.com") is null);
    }

    [Theory]
    [InlineData("forget")]
    [InlineData("found elsewhere")]
    [InlineData("clear")]
    public void Forgetting_a_vault_moving_it_or_clearing_the_recent_ones_deletes_its_file(string how)
    {
        using (var vault = Seed("https://github.com"))
        {
            SaveGithub(vault);
        }

        RecentVaults.Save(KeypasteHome.RecentPath(_home), [new RecentVault(VaultPath, _asked)]);
        var beside = Path.Combine(KeypasteHome.SiteIconsDirectory(_home), "notes.txt");
        File.WriteAllText(beside, "theirs");
        var left = Path.Combine(KeypasteHome.SiteIconsDirectory(_home), $".{Identity.Key}.0123456789abcdef.tmp");
        var besideLeft = Path.Combine(KeypasteHome.SiteIconsDirectory(_home), $".{Identity.Key}.notes.tmp");
        File.WriteAllText(left, "cut short");
        File.WriteAllText(besideLeft, "theirs");

        switch (how)
        {
            case "forget":
                RememberedVaults.Forget(_home, VaultPath);
                break;
            case "found elsewhere":
                RememberedVaults.Relocate(_home, VaultPath, Path.Combine(_home, "moved.kdbx"));
                break;
            default:
                RememberedVaults.ClearRecent(_home);
                Assert.Empty(RecentVaults.Load(KeypasteHome.RecentPath(_home)));
                break;
        }

        Assert.False(File.Exists(IconsPath));
        Assert.False(File.Exists(left));
        Assert.True(File.Exists(beside));
        Assert.True(File.Exists(besideLeft));
    }

    [Fact]
    public void Once_forgotten_nothing_is_written_again()
    {
        using var vault = Seed("https://github.com");
        var icons = SaveGithub(vault);
        icons.Forget();
        icons.Keep(vault, "github.com", Answer("github.com"));

        Assert.False(icons.Write(vault));
        Assert.Null(icons.Find("github.com"));
        Assert.False(File.Exists(IconsPath));
    }

    /// <summary>A vault's lock ends its use of this, whatever still holds it.</summary>
    [Fact]
    public void Once_let_go_it_holds_no_website_takes_none_and_leaves_the_file()
    {
        using var vault = Seed("https://github.com");
        var icons = SaveGithub(vault);
        var file = File.ReadAllBytes(IconsPath);

        icons.LetGo();
        icons.Keep(vault, "github.com", Answer("github.com"));

        Assert.Null(icons.Find("github.com"));
        Assert.False(icons.HasUnwritten);
        Assert.False(icons.Write(vault));
        Assert.Equal(file, File.ReadAllBytes(IconsPath));
    }

    /// <summary>A key only in memory is lost at the lock, and a file under it would open for no one.</summary>
    [Fact]
    public void Nothing_is_written_under_a_key_whose_save_failed()
    {
        using var vault = Seed("https://github.com");
        var icons = Open(vault);
        icons.Keep(vault, "github.com", Answer("github.com"));
        Assert.ThrowsAny<Exception>(() => vault.SaveWaiting(_ => { }, attempts: 1, duringAttempt: _ => throw new IOException("There is not enough space on the disk.")));

        Assert.NotNull(SiteIconKey.Of(vault));
        Assert.False(icons.Write(vault));
        Assert.False(File.Exists(IconsPath));
    }

    [Fact]
    public void Clearing_the_recent_vaults_deletes_nothing_through_a_folder_that_is_a_link()
    {
        using var vault = Seed();
        var theirs = Directory.CreateDirectory(Path.Combine(_home, "theirs")).FullName;
        var file = Path.Combine(theirs, Identity.Key);
        File.WriteAllText(file, "theirs");

        try
        {
            Directory.CreateSymbolicLink(KeypasteHome.SiteIconsDirectory(_home), theirs);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("this account can't make a link");
        }

        RememberedVaults.ClearRecent(_home);

        Assert.True(File.Exists(file));
    }

    private static void SaveKeyAlone(Vault vault)
    {
        vault.AddBeforeEachWrite(SiteIconKey.WriteFirst);
        vault.Save();
    }

    private static SavedSiteIcon Answer(string site)
    {
        Assert.True(SiteIconSet.TryRead(site, Encoding.ASCII.GetBytes($"{site} {_square}\n"), out var icons));
        return new SavedSiteIcon(icons, _asked);
    }

    private SavedSiteIcons Open(Vault vault) => SavedSiteIcons.Open(_home, Identity, vault);

    private SavedSiteIcons SaveGithub(Vault vault)
    {
        var icons = Open(vault);
        icons.Keep(vault, "github.com", Answer("github.com"));
        SaveWithKey(icons, vault);
        return icons;
    }

    private static void SaveWithKey(SavedSiteIcons icons, Vault vault)
    {
        Assert.True(icons.SaveKey(vault));
        Assert.True(icons.Write(vault));
    }

    // In this test's own home, where a password change deletes the file.
    private Ownership.VaultClaim Claim()
    {
        Assert.True(Ownership.VaultClaim.TryAcquire(_home, VaultPath, Ownership.OwnerKind.CommandLine, out var claim, out var refusal), refusal);
        return claim;
    }

    private Vault Seed(params string[] addresses) => Filled(ClaimedVault.Create(VaultPath, _password), addresses);

    private Vault Seed(Ownership.VaultClaim claim, params string[] addresses) =>
        Filled(Vault.Create(claim, VaultPath, _password, CheapKeyDerivation.Policy), addresses);

    private static Vault Filled(Vault vault, string[] addresses)
    {
        for (var i = 0; i < addresses.Length; i++)
        {
            vault.AddEntry(new VaultEntry { Title = $"item {i}", Password = "example-password", Url = addresses[i] });
        }

        vault.Save();
        return vault;
    }
}
