using System.Globalization;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>Changes of an old .env item after the upgrade, as people make them with an older keypaste, KeePassXC and more than two devices.</summary>
[Trait("Level", "Process")]
public sealed class EnvDifferenceFindingTests : IDisposable
{
    private const string _password = "pw";
    private const int _historyLimit = 10;

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-env-difference-").FullName;
    private int _copies;

    private string A => Path.Combine(_directory, "a.kdbx");

    private string B => Path.Combine(_directory, "b.kdbx");

    private string C => Path.Combine(_directory, "c.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>The Trash was emptied after the upgrade, so KeePassXC brings the older copy's .env item back into its folder. A command only reads the vault, before the app opened it again.</summary>
    [Fact]
    public void A_variable_deleted_after_the_upgrade_is_not_used_again_by_a_command_that_only_reads()
    {
        Seed(note: false);
        Upgrade(A, 2);
        InKeypaste(A, 3, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", "FOO"), out _)));
        InKeypaste(A, 4, vault => vault.EmptyRecycleBin());
        KeePassXcMerges(A, B);

        using var read = Vault.OpenReadOnly(A, _password);

        Assert.True(VaultUpgrade.MustConvert(read) || !Resolved(read).Contains("FOO=", StringComparison.Ordinal), $"a command that reads gets {Resolved(read)}");
    }

    /// <summary>The same, once the app opened the vault.</summary>
    [Fact]
    public void A_variable_deleted_after_the_upgrade_is_listed_when_an_older_copy_brings_it_back()
    {
        Seed(note: false);
        Upgrade(A, 2);
        InKeypaste(A, 3, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", "FOO"), out _)));
        InKeypaste(A, 4, vault => vault.EmptyRecycleBin());
        OldEdit(B, 5, "BAR", "bar-5");
        KeePassXcMerges(A, B);
        Upgrade(A, 6);

        Assert.Equal("BAR=bar-1", Run(A));
        Assert.Contains("BAR=bar-5", Listed(A), StringComparison.Ordinal);
    }

    /// <summary>KeePassXC merged an older copy's change in, and a command only reads the vault before any keypaste opened it to write.</summary>
    [Fact]
    public void A_command_that_only_reads_says_that_an_older_copy_changed_a_variable()
    {
        Seed(note: false);
        Upgrade(A, 2);
        OldEdit(B, 5, "FOO", "foo-5");
        KeePassXcMerges(A, B);

        using var read = Vault.OpenReadOnly(A, _password);

        Assert.Contains("FOO=foo-1", Resolved(read), StringComparison.Ordinal);
        Assert.True(VaultUpgrade.MustConvert(read) || read.EnvDifferences().Count > 0, "nothing says the older copy has another FOO");
    }

    /// <summary>Two devices, upgraded apart, are asked the same question. Each person deletes the other of the two items before the copies are merged.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_devices_that_pick_differently_never_leave_a_variable_on_no_item_unsaid(bool inKeePassXc)
    {
        Seed(note: false);
        OldEdit(B, 3, "FOO", "foo-3");
        Upgrade(A, 4);
        Upgrade(B, 5);
        Merge(inKeePassXc, 6);
        Assert.Contains("is on more than one item", Run(A), StringComparison.Ordinal);
        File.Copy(A, B, overwrite: true);
        DeletesItemWith(A, 7, "foo-1");
        DeletesItemWith(B, 8, "foo-3");

        Merge(inKeePassXc, 9);

        Assert.True(Run(A).Contains("FOO", StringComparison.Ordinal) || Listed(A).Contains("FOO", StringComparison.Ordinal), $"FOO is on no item and nothing says so: {Run(A)}");
        Assert.Superset(new HashSet<string> { "foo-1", "foo-3" }, Values(A));
    }

    /// <summary>One device deletes a variable, or takes its removal, and the other, not synced yet, sets it later.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_variable_set_later_than_it_was_deleted_on_the_other_device_is_never_gone_unsaid(bool takesRemoval, bool inKeePassXc)
    {
        Seed(note: false);
        var old = Path.Combine(_directory, "old.kdbx");
        File.Copy(A, old);
        Upgrade(A, 2);
        File.Copy(A, B, overwrite: true);

        if (takesRemoval)
        {
            OldEdit(old, 3, "FOO", null);
            KeePassXcMerges(B, old);
            Upgrade(B, 3);
            InKeypaste(B, 4, vault => Assert.True(vault.TakeEnvDifference(vault.EnvDifferences().Single(difference => difference.Key == "FOO"))));
        }
        else
        {
            InKeypaste(B, 4, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", "FOO"), out _)));
        }

        Set(A, 6, "FOO", "foo-6");

        Merge(inKeePassXc, 7);

        Assert.Contains("foo-6", Values(A));
        Assert.True(Run(A).Contains("FOO=foo-6", StringComparison.Ordinal) || Listed(A).Contains("FOO=foo-6", StringComparison.Ordinal), $"foo-6, set last, is not in use and nothing says so: {Run(A)}, listed {Listed(A)}");
    }

    /// <summary>
    /// The older keypaste's person puts the whole .env item in the Trash both devices share. KeePassXC leaves out when an item was moved where both
    /// copies have it in one group, so its merge says nothing of it, and each variable keeps its value.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_env_item_an_older_copy_deleted_is_listed(bool inKeePassXc)
    {
        Seed(note: false);
        var bin = new PwUuid(true);

        foreach (var path in new[] { A, B })
        {
            ForeignEdit.InFile(path, _password, database =>
            {
                var trash = new PwGroup(true, true, "Recycle Bin", PwIcon.TrashBin) { Uuid = bin };
                database.RootGroup.AddGroup(trash, true);
                database.RecycleBinUuid = bin;
            });
        }

        Upgrade(A, 2);
        ForeignEdit.InFile(B, _password, database =>
        {
            var home = database.RootGroup.GetEntries(true).Single(IsHome);
            home.ParentGroup.Entries.Remove(home);
            database.RootGroup.FindGroup(bin, true).AddEntry(home, true);
            home.LocationChanged = Day(5).UtcDateTime;
        });

        Merge(inKeePassXc, 6);

        Assert.Equal(inKeePassXc ? string.Empty : "BAR=(removed) FOO=(removed)", Listed(A));
        Assert.Equal("BAR=bar-1 FOO=foo-1", Run(A));
    }

    /// <summary>
    /// One device changed a login's password at the site. On the other the person tried another password and put the old one back, later. With a note
    /// only the first added, the item is named as joined, with the replaced password in its history.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_login_changed_on_one_device_and_changed_and_put_back_on_the_other_is_named_with_both_values_kept(bool withNote)
    {
        Seed(note: false);
        InKeypaste(A, 2, vault => vault.AddEntry(new VaultEntry { GroupPath = "logins", Title = "mail", Password = "mail-1" }));
        File.Copy(A, B, overwrite: true);
        Login(B, 3, "mail-3", withNote ? "recovery codes in the safe" : null);
        Login(A, 4, "mail-4", null);
        Login(A, 5, "mail-1", null);
        var copy = Path.Combine(_directory, "copy.kdbx");
        File.Copy(B, copy);

        using var vault = Open(A, 6);
        var merged = vault.MergeConflictedCopy(copy, save: true);

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        Assert.Contains("mail-3", Values(A));
        Assert.Equal(["mail"], withNote ? merged.Report!.Combined.Select(item => item.Title) : merged.Report!.Conflicts.Select(conflict => conflict.Item.Title));
    }

    /// <summary>
    /// Random runs over three devices: two upgraded ones that set the variables' own items, and one on an older keypaste, with a clock of its own, that
    /// keeps changing its .env item. Copies merge in any direction but into the old one, by either app. A command gets the value last set on an own
    /// item or taken, never one of the older copy's nobody took, and what the older copy has last is listed until it is answered.
    /// </summary>
    [Theory]
    [MemberData(nameof(Runs))]
    public void Three_devices_in_any_order_never_use_and_always_list_what_the_older_one_has(int seed)
    {
#pragma warning disable CA5394
        Random random = new(seed);
        Seed(note: seed % 2 == 0, historyLimit: seed % 3 == 0 ? -1 : 10, trash: seed % 5 != 0);
        File.Copy(A, C);
        Upgrade(A, 2);
        Upgrade(C, 3);
        var skew = random.Next(-60, 61) * 24;
        string[] names = ["FOO", "BAR"];
        Dictionary<string, string?> inUse = new(StringComparer.Ordinal) { ["FOO"] = "foo-1", ["BAR"] = "bar-1" };
        Dictionary<string, (int Change, string? Value)> old = new(StringComparer.Ordinal) { ["FOO"] = (0, "foo-1"), ["BAR"] = (0, "bar-1") };
        Dictionary<string, int> answered = new(StringComparer.Ordinal) { ["FOO"] = 0, ["BAR"] = 0 };
        Dictionary<string, Dictionary<string, (int Change, string? Value)>> seen = new(StringComparer.Ordinal) { [A] = new(old, StringComparer.Ordinal), [C] = new(old, StringComparer.Ordinal) };
        HashSet<string> removed = [];
        HashSet<string> set = ["foo-1", "bar-1"];
        List<string> steps = [];
        var length = random.Next(4, 14);

        for (var step = 0; step < length; step++)
        {
            var day = step + 4;
            var path = random.Next(2) == 0 ? A : C;
            var name = names[random.Next(2)];
            var value = string.Create(CultureInfo.InvariantCulture, $"{name}-{day}");

            switch (random.Next(9))
            {
                case 0 or 1 or 2:
                    var isRemoval = random.Next(4) == 0 && old[name].Value is not null;
                    steps.Add($"{day} old {name} {(isRemoval ? "removed" : value)}");
                    ForeignEdit.InFile(B, _password, database =>
                    {
                        Change(database.RootGroup.GetEntries(true).Single(IsHome), day, name, isRemoval ? null : value);
                        database.RootGroup.GetEntries(true).Single(IsHome).LastModificationTime = Day(day).UtcDateTime.AddHours(skew + 1);
                    });
                    old[name] = (day, isRemoval ? null : value);
                    set.UnionWith(isRemoval ? [] : [value]);
                    break;
                case 3 or 4 when !removed.Contains(name):
                    steps.Add($"{day} {Path.GetFileName(path)} sets {name}");
                    InKeypaste(path, day, vault => Assert.True(vault.SetFields(new EntryName("env/shop", name), [new FieldWrite(name, value)])));
                    inUse[name] = value;
                    set.Add(value);
                    break;
                case 5:
                    Say(day, path, "keypaste merges B into");
                    MergeCopy(path, B, day);
                    Saw(path, old);
                    break;
                case 6:
                    Say(day, path, "KeePassXC merges B into");
                    KeePassXcModel.Merge(path, B, _password);
                    Saw(path, old);
                    break;
                case 7:
                    var other = path == A ? C : A;
                    Say(day, path, "the other upgraded one goes into");

                    if (random.Next(2) == 0)
                    {
                        MergeCopy(path, other, day);
                    }
                    else
                    {
                        KeePassXcModel.Merge(path, other, _password);
                    }

                    Saw(path, seen[other]);
                    break;
                default:
                    Upgrade(path, day);
                    Answer(path, day);
                    break;
            }
        }
#pragma warning restore CA5394

        MergeCopy(A, C, 40);
        Saw(A, seen[C]);
        KeePassXcModel.Merge(A, B, _password);
        Saw(A, old);
        Upgrade(A, 41);

        var after = $"after {string.Join("; ", steps)}, clock {skew} h";
        var (got, listed, values) = (Run(A), Listed(A), Values(A));

        foreach (var name in names)
        {
            if (!removed.Contains(name))
            {
                Assert.True(got.Split(' ').Contains($"{name}={inUse[name]}"), $"{name} should be {inUse[name]}: {got}, listed {listed}, {after}");
            }

            var (change, last) = old[name];

            if (change > answered[name] && last != inUse[name] && !(last is null && removed.Contains(name)))
            {
                Assert.True(listed.Split(' ').Contains($"{name}={last ?? "(removed)"}"), $"{name}={last ?? "(removed)"} of the old copy is not listed: {got}, listed {listed}, {after}");
            }
        }

        Assert.True(set.All(values.Contains), $"lost {string.Join(' ', set.Where(value => !values.Contains(value)))}, {after}");

        void Say(int day, string path, string what) => steps.Add($"{day} {what} {Path.GetFileName(path)}");

        void Saw(string path, Dictionary<string, (int Change, string? Value)> theirs)
        {
            foreach (var name in names.Where(name => theirs[name].Change > seen[path][name].Change))
            {
                seen[path][name] = theirs[name];
            }
        }

        void Answer(string path, int day)
        {
            using var vault = Open(path, day);

            foreach (var difference in vault.EnvDifferences())
            {
                var takes = random.Next(2) == 0;
                var value = vault.ReadEnvDifferenceValue(difference);

                // Only an answer about the last thing this copy saw of the old one's, for a variable no copy lost, says what must be in use.
                if (removed.Contains(difference.Key) || value != seen[path][difference.Key].Value)
                {
                    continue;
                }

                steps.Add($"{day} {Path.GetFileName(path)} {(takes ? "takes" : "leaves")} {difference.Key}={value ?? "(removed)"}");
                Assert.True(takes ? vault.TakeEnvDifference(difference) : vault.LeaveEnvDifference(difference));
                answered[difference.Key] = Math.Max(answered[difference.Key], seen[path][difference.Key].Change);

                if (takes && value is null)
                {
                    removed.Add(difference.Key);
                }
                else if (takes)
                {
                    inUse[difference.Key] = value;
                }
            }

            vault.Save();
        }
    }

    public static TheoryData<int> Runs() => [.. Enumerable.Range(1, 300)];

    private static void Login(string path, int day, string password, string? note) =>
        ForeignEdit.InFile(path, _password, database =>
        {
            var login = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "mail");
            Change(login, day, PwDefs.PasswordField, password);

            if (note is not null)
            {
                login.Strings.Set(PwDefs.NotesField, new ProtectedString(false, note));
            }
        });

    private static void DeletesItemWith(string path, int day, string value)
    {
        var item = ForeignEdit.Read(path, _password, database => database.RootGroup.GetEntries(true)
            .Where(entry => entry.ParentGroup.Name == "shop" && entry.Strings.ReadSafe("FOO") == value)
            .Select(entry => new EntryName("env/shop", entry.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() }).Single());
        InKeypaste(path, day, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(item, out _)));
    }

    private static string Resolved(Vault vault)
    {
        var resolved = EnvResolution.Resolve(vault, "shop", "dev", TimeProvider.System);
        return string.Join(' ', resolved.Variables.Select(variable => $"{variable.Key}={variable.Value}").Order(StringComparer.Ordinal).Append(resolved.Outcome.ToString()));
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

    /// <summary>What waits for the person: each variable with what the old .env item has for it.</summary>
    private static string Listed(string path)
    {
        using var vault = Open(path, 50);
        return string.Join(' ', vault.EnvDifferences().Select(difference => $"{difference.Key}={vault.ReadEnvDifferenceValue(difference) ?? "(removed)"}"));
    }

    /// <summary>Every value the file holds anywhere, its histories and Trash included.</summary>
    private static HashSet<string> Values(string path) =>
        ForeignEdit.Read(path, _password, database => database.RootGroup.GetEntries(true)
            .SelectMany(entry => entry.History.Append(entry)).SelectMany(entry => entry.Strings).Select(field => field.Value.ReadString()).ToHashSet(StringComparer.Ordinal));

    private static bool IsHome(PwEntry entry) => entry.Strings.ReadSafe(PwDefs.TitleField).StartsWith(".env", StringComparison.Ordinal) && entry.ParentGroup.Name == "shop";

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
