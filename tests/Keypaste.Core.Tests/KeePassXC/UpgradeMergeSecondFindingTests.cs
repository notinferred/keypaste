using System.Globalization;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>Merges by the installed KeePassXC, which trims a history to the vault's limit, and by keypaste, where a value could go wrong without a question or be nowhere.</summary>
[Trait("Level", "Process")]
public sealed class UpgradeMergeSecondFindingTests : IDisposable
{
    private const string _password = "pw";
    private const int _historyLimit = 10;

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-upgrade-merge-").FullName;
    private int _copies;

    private string A => Path.Combine(_directory, "a.kdbx");

    private string B => Path.Combine(_directory, "b.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>The older copy set FOO and then removed it, never seeing the value the upgraded copy had given it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_value_set_after_the_upgrade_is_still_somewhere_when_an_old_copy_set_and_removed_the_variable(bool inKeePassXc)
    {
        Seed(note: true);
        Upgrade(A, 2);
        Set(A, 3, "FOO", "foo-3");
        OldEdit(B, 5, "FOO", "foo-5");
        OldEdit(B, 6, "FOO", null);

        Merge(inKeePassXc, 7);

        Assert.Contains("foo-3", Values(A));
    }

    /// <summary>The older copy set FOO and then put the whole .env item in its Trash.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_value_set_after_the_upgrade_is_still_somewhere_when_an_old_copy_changed_and_deleted_the_item(bool inKeePassXc)
    {
        Seed(note: false);
        Upgrade(A, 2);
        Set(A, 3, "FOO", "foo-3");
        OldEdit(B, 5, "FOO", "foo-5");
        ForeignEdit.InFile(B, _password, database =>
        {
            var bin = new PwGroup(true, true, "Recycle Bin", PwIcon.TrashBin);
            database.RootGroup.AddGroup(bin, true);
            database.RecycleBinUuid = bin.Uuid;
            var home = database.RootGroup.GetEntries(true).Single(IsHome);
            home.ParentGroup.Entries.Remove(home);
            bin.AddEntry(home, true);
            home.LocationChanged = Day(6).UtcDateTime;
        });

        Merge(inKeePassXc, 7);

        Assert.Contains("foo-3", Values(A));
    }

    /// <summary>The note on .env was edited in the upgraded copy after the older copy set FOO, so KeePassXC keeps the upgraded .env and puts the older copy's in its history.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_value_an_old_copy_set_is_used_or_asked_about_when_the_note_was_edited_later(bool inKeePassXc)
    {
        Seed(note: true);
        Upgrade(A, 2);
        OldEdit(B, 5, "FOO", "foo-5");
        ForeignEdit.InFile(A, _password, database => Change(database.RootGroup.GetEntries(true).Single(IsHome), 6, PwDefs.NotesField, "another note"));

        Merge(inKeePassXc, 7);

        AssertUsedOrAsked("foo-5");
    }

    /// <summary>Each history is full, so KeePassXC's merge leaves as many versions as there were and the same last change.</summary>
    [Fact]
    public void A_value_an_old_copy_set_is_used_or_asked_about_when_the_merge_trims_a_full_history()
    {
        Seed(note: false);

        for (var day = 6; day <= 28; day += 2)
        {
            OldEdit(A, day, "BAR", Value("bar", day));
        }

        Upgrade(A, 29);
        OldEdit(B, 21, "FOO", "foo-21");

        Merge(inKeePassXc: true, 30);

        AssertUsedOrAsked("foo-21");
    }

    /// <summary>FOO was set last in the copy then upgraded; the older copy only gets a file attached to .env.</summary>
    [Fact]
    public void A_file_attached_in_an_old_copy_does_not_bring_an_older_value_back_unasked()
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", "foo-3");
        Upgrade(A, 4);
        ForeignEdit.InFile(B, _password, database =>
        {
            var home = database.RootGroup.GetEntries(true).Single(IsHome);
            home.CreateBackup(null);
            home.Binaries.Set("setup.txt", new ProtectedBinary(false, [1, 2, 3]));
            home.LastModificationTime = Day(5).UtcDateTime;
        });

        Merge(inKeePassXc: true, 6);

        AssertUsedOrAsked("foo-3");
    }

    /// <summary>The older copy tried another BAR and put the old one back, and never touched FOO, which the other copy changed.</summary>
    [Fact]
    public void Another_variable_changed_and_put_back_in_an_old_copy_does_not_bring_an_older_value_back_unasked()
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", "foo-3");
        OldEdit(B, 5, "BAR", "bar-5");
        OldEdit(A, 6, "FOO", "foo-6");
        Upgrade(A, 7);
        OldEdit(B, 8, "BAR", "bar-1");

        Merge(inKeePassXc: true, 9);

        AssertUsedOrAsked("foo-6");
    }

    /// <summary>The trimmed history starts with the later FOO, and the first one is there only from the older copy's edits of BAR.</summary>
    [Fact]
    public void A_history_trimmed_by_a_merge_does_not_bring_an_older_value_back_unasked()
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", "foo-3");

        for (var day = 4; day <= 12; day++)
        {
            OldEdit(day % 2 == 0 ? B : A, day, "BAR", Value("bar", day));
        }

        Upgrade(A, 13);
        OldEdit(B, 15, "BAR", "bar-15");

        Merge(inKeePassXc: true, 16);

        AssertUsedOrAsked("foo-3");
    }

    /// <summary>FOO was changed more often than a history holds in the upgraded copy, then BAR as often in the older one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_value_changed_past_the_history_limit_does_not_give_way_to_the_first_one_unasked(bool inKeePassXc)
    {
        Seed(note: false);
        Upgrade(A, 2);

        for (var day = 3; day <= 14; day++)
        {
            Set(A, day, "FOO", Value("foo", day));
        }

        for (var day = 15; day <= 26; day++)
        {
            OldEdit(B, day, "BAR", Value("bar", day));
        }

        Merge(inKeePassXc, 27);

        AssertUsedOrAsked("foo-14");
    }

    /// <summary>The person picked one of the two, and the older copy, still with its own .env, changes BAR again.</summary>
    [Theory]
    [InlineData("foo-1")]
    [InlineData("foo-3")]
    public void A_question_answered_once_is_not_asked_again_after_the_next_edit_of_another_variable(string picked)
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", "foo-3");
        Upgrade(A, 4);
        OldEdit(B, 5, "BAR", "bar-5");
        Merge(inKeePassXc: true, 6);
        Assert.Contains("is on more than one item", Run(A), StringComparison.Ordinal);
        var other = ForeignEdit.Read(A, _password, database => database.RootGroup.GetEntries(true)
            .Where(entry => entry.ParentGroup.Name == "shop" && entry.Strings.Exists("FOO") && entry.Strings.ReadSafe("FOO") != picked)
            .Select(entry => new EntryName("env/shop", entry.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() }).Single());
        InKeypaste(A, 7, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(other, out _)));
        OldEdit(B, 8, "BAR", "bar-8");

        Merge(inKeePassXc: true, 9);

        Assert.Equal($"BAR=bar-8 FOO={picked}", Run(A));
    }

    /// <summary>KeePassXC merged the two copies in B before any upgrade, which put the first FOO back in use there; A, upgraded, still uses the later one.</summary>
    [Fact]
    public void A_value_a_merge_before_the_upgrade_put_back_does_not_replace_the_later_one_unasked()
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", "foo-3");
        OldEdit(B, 5, "BAR", "bar-5");
        KeePassXcMerges(B, A);
        Upgrade(A, 6);
        Upgrade(B, 7);

        Merge(inKeePassXc: false, 8);

        AssertUsedOrAsked("foo-3");
    }

    /// <summary>Two copies upgraded apart; one renames a stage, the other then changes the project's own record.</summary>
    [Fact]
    public void A_stage_renamed_after_two_upgrades_keeps_its_name_when_the_other_copys_record_changed_later()
    {
        Seed(note: false);
        ForeignEdit.InFile(A, _password, database => database.RootGroup.GetEntries(true).Single(IsHome).AddTag("env:shop:prod"));
        File.Copy(A, B, overwrite: true);
        Upgrade(A, 2);
        Upgrade(B, 3);
        var stage = string.Empty;
        InKeypaste(A, 4, vault =>
        {
            stage = Assert.Single(ProjectMemberships.Read(vault).StageIdsOf(Assert.Single(ProjectMemberships.Read(vault).IdsOf("shop")), "prod"));
            Assert.True(StageRename.Preview(vault, "shop", "prod", "live").TryApply(vault, out var problem), problem);
        });
        InKeypaste(B, 5, vault =>
        {
            vault.AddTag(new EntryName("env/shop", "FOO"), "env:shop:test");
            ProjectRecords.Ensure(vault, "shop");
        });

        Merge(inKeePassXc: false, 6);

        using var merged = Open(A, 7);
        var places = ProjectMemberships.Read(merged).Places;
        Assert.Equal(["live"], places.Projects.SelectMany(project => project.Stages).Single(each => each.Key == places.KeyOf(stage)).Names);
    }

    private static string Value(string name, int day) => string.Create(CultureInfo.InvariantCulture, $"{name}-{day}");

    private void AssertUsedOrAsked(string value)
    {
        var got = Run(A);
        Assert.True(got.Split(' ').Contains($"FOO={value}") || (got.Contains("is on more than one item", StringComparison.Ordinal) && Live(A).Contains(value)), $"{value} is not in use and nothing asks: {got}; the file {(Values(A).Contains(value) ? "still has" : "no longer has")} it");
    }

    private void Merge(bool inKeePassXc, int day)
    {
        if (inKeePassXc)
        {
            KeePassXcMerges(A, B);
        }
        else
        {
            MergeCopy(A, B, day);
        }

        Upgrade(A, day);
    }

    private static void KeePassXcMerges(string into, string from)
    {
        var (exit, _, error) = KeePassXcCli.Try(_password, ["merge", "-q", "-s", into, from]);
        Assert.True(exit == 0, $"keepassxc-cli merge exited {exit}: {error}");
    }

    private static DateTimeOffset Day(int day) => new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day - 1);

    private static Vault Open(string path, int day) => ClaimedVault.Open(path, _password, new ManualClock(Day(day)));

    private static void InKeypaste(string path, int day, Action<Vault> work)
    {
        using var vault = Open(path, day);
        work(vault);
        vault.Save();
    }

    private static void Upgrade(string path, int day)
    {
        using var vault = Open(path, day);
        VaultUpgrade.Run(vault);
    }

    private static void Set(string path, int day, string name, string value) =>
        InKeypaste(path, day, vault => Assert.True(vault.SetFields(new EntryName("env/shop", name), [new FieldWrite(name, value)])));

    private void MergeCopy(string into, string from, int day)
    {
        var copy = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"copy-{++_copies}.kdbx"));
        File.Copy(from, copy);
        using var vault = Open(into, day);
        var merged = vault.MergeConflictedCopy(copy, save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
    }

    /// <summary>What a command run in <c>shop/dev</c> gets, or why it gets nothing.</summary>
    private static string Run(string path)
    {
        using var vault = Open(path, 50);
        var resolved = EnvResolution.Resolve(vault, "shop", "dev", TimeProvider.System);
        return resolved.Outcome == EnvOutcome.Resolved
            ? string.Join(' ', resolved.Variables.Select(variable => $"{variable.Key}={variable.Value}").Order(StringComparer.Ordinal))
            : $"{resolved.Outcome}: {string.Join(' ', resolved.Problems)}";
    }

    /// <summary>Every value the file holds anywhere, its histories and Trash included.</summary>
    private static HashSet<string> Values(string path) =>
        ForeignEdit.Read(path, _password, database => database.RootGroup.GetEntries(true)
            .SelectMany(entry => entry.History.Append(entry)).SelectMany(entry => entry.Strings).Select(field => field.Value.ReadString()).ToHashSet(StringComparer.Ordinal));

    /// <summary>Every value an item outside the Trash holds now.</summary>
    private static HashSet<string> Live(string path) =>
        ForeignEdit.Read(path, _password, database => database.RootGroup.GetEntries(true).Where(entry => !entry.ParentGroup.Uuid.Equals(database.RecycleBinUuid))
            .SelectMany(entry => entry.Strings).Select(field => field.Value.ReadString()).ToHashSet(StringComparer.Ordinal));

    private static bool IsHome(PwEntry entry) => entry.Strings.ReadSafe(PwDefs.TitleField) == ".env" && entry.ParentGroup.Name == "shop";

    private static void OldEdit(string path, int day, string name, string? value) =>
        ForeignEdit.InFile(path, _password, database => Change(database.RootGroup.GetEntries(true).Single(IsHome), day, name, value));

    private static void Change(PwEntry entry, int day, string name, string? value)
    {
        entry.CreateBackup(null);

        // Every app keeps no more versions than the vault's limit.
        while (entry.History.UCount > _historyLimit)
        {
            entry.History.RemoveAt(0);
        }

        if (value is null)
        {
            entry.Strings.Remove(name);
        }
        else
        {
            entry.Strings.Set(name, new ProtectedString(true, value));
        }

        entry.LastModificationTime = Day(day).UtcDateTime;
    }

    private static PwEntry AddHome(PwGroup shop, int day, params (string Name, string Value)[] variables)
    {
        var at = Day(day).UtcDateTime;
        var home = new PwEntry(true, true) { CreationTime = at, LastModificationTime = at, LastAccessTime = at, LocationChanged = at, ExpiryTime = at };
        home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
        home.AddTag("env:shop");

        foreach (var (name, value) in variables)
        {
            home.Strings.Set(name, new ProtectedString(true, value));
        }

        shop.AddEntry(home, true);
        return home;
    }

    /// <summary>The vault keypaste 1.0.2 made on day 1 with FOO and BAR on <c>env/shop/.env</c>, as two copies.</summary>
    private void Seed(bool note, int historyLimit = _historyLimit, bool trash = true)
    {
        using (var vault = ClaimedVault.Create(A, _password, new ManualClock(Day(1))))
        {
            vault.Save();
        }

        ForeignEdit.InFile(A, _password, database =>
        {
            database.HistoryMaxItems = historyLimit;
            database.RecycleBinEnabled = trash;
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var env = new PwGroup(true, true, "env", PwIcon.Folder);
            var shop = new PwGroup(true, true, "shop", PwIcon.Folder);
            database.RootGroup.AddGroup(env, true);
            env.AddGroup(shop, true);
            var home = AddHome(shop, 1, ("FOO", "foo-1"), ("BAR", "bar-1"));

            if (note)
            {
                home.Strings.Set(PwDefs.NotesField, new ProtectedString(false, "ask Sam before a change"));
            }
        });
        File.Copy(A, B);
    }
}
