using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A vault whose file or folder a person marked read-only is never replaced, whatever would save it, though a save needs only the folder's
/// permission; it reads as before, and is written again once the mark is off. A file merely owned by somebody else is saved as ever.
/// </summary>
[Trait("Level", "Process")]
public sealed class ReadOnlyVaultTests : IDisposable
{
    private const string _password = "read-only-tests-master";
    private const string _secret = "read-only-tests-secret";

    private static readonly EntryName _github = new("work", "github");

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-read-only-home-").FullName;
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-read-only-").FullName;

    public ReadOnlyVaultTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, _password);
        vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = _secret });
        vault.Save();
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
        Directory.Delete(_home, recursive: true);
    }

    [Theory]
    [InlineData(ReadOnlyMark.File)]
    [InlineData(ReadOnlyMark.Locked)]
    [InlineData(ReadOnlyMark.Folder)]
    public void A_save_leaves_a_marked_vault_as_it_is_says_why_and_works_once_the_mark_is_off(string kind)
    {
        using var vault = ClaimedVault.Open(VaultPath, _password);
        Assert.Null(vault.WriteBlock);
        var before = Snapshot();

        using (ReadOnlyMark.Put(kind, VaultPath))
        {
            vault.AddEntry(new VaultEntry { Title = "new", Password = "p" });
            var waits = 0;

            var refused = Assert.Throws<VaultNotSavedException>(() => vault.SaveWaiting(_ => waits++));

            Assert.Equal($"Couldn't save: {ReadOnlyMark.Why(kind)}.", refused.Message);
            Assert.Equal(0, waits);
            Assert.Equal(before, Snapshot());
        }

        Assert.Null(vault.WriteBlock);
        vault.Save();
        using var reopened = ClaimedVault.Open(VaultPath, _password);
        Assert.NotNull(reopened.Find(new EntryName(string.Empty, "new")));
    }

    /// <summary>The mark can be put on while a save is already writing its new file, which then never takes the vault's place.</summary>
    [Fact]
    public void A_mark_put_on_during_a_save_still_holds()
    {
        using var vault = ClaimedVault.Open(VaultPath, _password);
        var before = File.ReadAllBytes(VaultPath);
        vault.AddEntry(new VaultEntry { Title = "new", Password = "p" });
        ReadOnlyMark? mark = null;
        vault.WhileWriting = _ => mark ??= ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);

        using (mark)
        {
            Assert.Equal("Couldn't save: the vault file is read-only.", Assert.Throws<VaultNotSavedException>(vault.Save).Message);
        }

        mark!.Dispose();
        Assert.Equal(before, File.ReadAllBytes(VaultPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    /// <summary>A link's own mark says nothing of the file it leads to, which is the one a save replaces.</summary>
    [Fact]
    public void The_file_a_link_leads_to_is_the_one_asked()
    {
        var link = VaultSaveTests.Link(Path.Combine(_home, "linked.kdbx"), VaultPath);
        using var vault = ClaimedVault.Open(link, _password);
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);

        Assert.Equal(VaultWriteBlock.File, vault.WriteBlock);
    }

    /// <summary>Somebody may write this file, only not this account, as in a folder shared with the colleague who owns it: replacing it works today and goes on working.</summary>
    [Fact]
    public void A_file_somebody_else_may_write_is_saved_as_before()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a file's owner and group are Unix modes here");
            return;
        }

        using var vault = ClaimedVault.Open(VaultPath, _password);
        File.SetUnixFileMode(VaultPath, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.GroupWrite);

        Assert.Null(vault.WriteBlock);
        vault.AddEntry(new VaultEntry { Title = "new", Password = "p" });
        vault.Save();
    }

    [Fact]
    public void Bookkeeping_nobody_asked_for_is_left_out_quietly_and_kept_for_when_it_can_be_saved()
    {
        using var vault = ClaimedVault.Open(VaultPath, _password);
        var before = Snapshot();

        using (ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath))
        {
            Assert.True(vault.CountUse(_github, DateTimeOffset.UtcNow));

            Assert.False(vault.SaveUses());
            Assert.False(vault.SaveOnly(_ => throw new InvalidOperationException("the edit ran")));
            Assert.Equal(before, Snapshot());
        }

        Assert.True(vault.SaveUses());
        using var reopened = ClaimedVault.Open(VaultPath, _password);
        Assert.Equal(1UL, reopened.ReadUses().Values.Single().Count);
    }

    [Fact]
    public void Changing_the_password_merging_a_copy_and_restoring_a_backup_are_refused_before_anything_changes()
    {
        var copy = Path.Combine(_directory, "vault (conflicted copy 2026-11-09 120000).kdbx");
        File.Copy(VaultPath, copy);
        ForeignEdit.InFile(copy, _password, database => database.RootGroup.Notes = "another device");
        using (var saving = ClaimedVault.Open(VaultPath, _password))
        {
            saving.AddEntry(new VaultEntry { Title = "second", Password = "p" });
            saving.Save();
        }

        var backup = VaultBackups.Inspect(VaultPath, VaultBackups.List(VaultPath)[0], _password);
        using var vault = ClaimedVault.Open(VaultPath, _password);
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);
        var before = Snapshot();

        Assert.Throws<VaultNotSavedException>(() => vault.ChangeAccess(new VaultAccessChange(SetPassword: true, AccessKeyfileChange.Keep), "another-long-password", "another-long-password"));
        var merged = vault.MergeConflictedCopy(copy, save: true);
        Assert.Equal((VaultMergeSaveOutcome.SaveFailed, "the vault file is read-only"), (merged.Outcome, merged.Reason));
        Assert.Equal("Couldn't restore: the vault file is read-only.", Assert.Throws<VaultRestoreException>(() => ClaimedVault.Restore(backup)).Message);

        Assert.Equal(before, Snapshot());
    }

    /// <summary>
    /// A field another program added with no type, a setup key above all, is given its type in memory when the file may not be saved, so what
    /// an agent, a run, a terminal and a browser get is what the same file gives when it may.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_read_only_vault_gives_the_answers_the_same_file_gives_when_it_can_be_saved(bool firstUpgrade)
    {
        const string Key = "otpauth://totp/Site?secret=JBSWY3DPEHPK3PXP";
        var path = firstUpgrade ? UpgradeFixture.Copy(_home) : VaultPath;
        var password = firstUpgrade ? UpgradeFixture.Password : _password;

        if (!firstUpgrade)
        {
            using var seeded = ClaimedVault.Open(path, password);
            ProjectVariables.Set(seeded, "shop", "API_KEY", "sk-live-1");
            seeded.Save();
        }

        ForeignEdit.InFile(path, password, database =>
        {
            foreach (var entry in database.RootGroup.GetEntries(true).Where(entry => entry.Strings.Exists("API_KEY")))
            {
                entry.CustomData.Remove("keypaste.fields");
                entry.Strings.Set("ADDED_2FA", new KeePassLib.Security.ProtectedString(true, Key));
            }
        });
        var before = File.ReadAllBytes(path);
        List<string> readOnly;

        using (ReadOnlyMark.Put(ReadOnlyMark.File, path))
        {
            using var vault = ClaimedVault.Open(path, password);
            Assert.Null(VaultUpgrade.Run(vault));
            Assert.Equal((firstUpgrade, VaultSaveStatus.Saved), (vault.AwaitsUpgrade, vault.SaveState().Status));
            readOnly = Answers(vault);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        using var writable = ClaimedVault.Open(path, password);
        VaultUpgrade.Run(writable);
        Assert.NotEqual(before, File.ReadAllBytes(path));

        Assert.Equal(Answers(writable), readOnly);
        Assert.Contains(readOnly, answer => answer.Contains("sk-live-1", StringComparison.Ordinal));
        Assert.Contains(readOnly, answer => answer.Contains("ADDED_2FA OneTimeCode", StringComparison.Ordinal));
        Assert.DoesNotContain(readOnly, answer => answer.Contains(Key, StringComparison.Ordinal));
    }

    /// <summary>Nobody agreed to a first upgrade made in memory, so a file that can be written again is not upgraded by the next save.</summary>
    [Fact]
    public void A_first_upgrade_made_in_memory_is_saved_only_once_the_vault_is_opened_again()
    {
        var path = UpgradeFixture.Copy(_home);
        var before = File.ReadAllBytes(path);

        using (var vault = ClaimedVault.Open(path, UpgradeFixture.Password))
        {
            using (ReadOnlyMark.Put(ReadOnlyMark.File, path))
            {
                Assert.Null(VaultUpgrade.Run(vault));
            }

            Assert.Equal(VaultWriteBlock.Upgrade, vault.WriteBlock);
            Assert.Throws<VaultNotSavedException>(vault.Save);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        using var upgraded = ClaimedVault.Open(path, UpgradeFixture.Password);
        Assert.NotNull(VaultUpgrade.Run(upgraded));
        Assert.Equal(SavedRead.Current, upgraded.ReadSaved(out _));
    }

    /// <summary>Types given in memory are written by the next save once the file can be, with no unlock between.</summary>
    [Fact]
    public void Types_given_in_memory_are_kept_by_the_next_save_once_the_file_can_be_written()
    {
        ForeignEdit.Apply(VaultPath, _password, _github.Title, DateTime.UtcNow, entry =>
        {
            entry.CustomData.Remove("keypaste.fields");
            entry.Strings.Set("ADDED_2FA", new KeePassLib.Security.ProtectedString(true, "otpauth://totp/Site?secret=JBSWY3DPEHPK3PXP"));
        });
        using var vault = ClaimedVault.Open(VaultPath, _password);

        using (ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath))
        {
            Assert.Null(VaultUpgrade.Run(vault));
        }

        Assert.Null(vault.WriteBlock);
        vault.Save();

        using var read = Vault.OpenReadOnly(VaultPath, _password);
        Assert.Equal(FieldType.OneTimeCode, read.Fields(_github)!.Single(field => field.Name == "ADDED_2FA").Type);
    }

    /// <summary>Agent rules, allowed folders and pairings are sealed under a count the vault keeps, so a change to one is refused with the reason and leaves what held before.</summary>
    [Fact]
    public void A_change_to_agent_rules_folders_or_pairings_is_refused_and_leaves_them_as_they_were()
    {
        using var vault = ClaimedVault.Open(VaultPath, _password);
        var rulesFile = AgentRulesFile.For(_home, VaultIdentity.Of(_home, VaultPath));
        AgentSave Save(Func<Vault, bool> edit) => OwnersWrite.To(vault, edit);
        var rules = new SealedAgentRules(rulesFile, () => vault, Save);
        var folders = FolderAllowances.For(_home, VaultIdentity.Of(_home, VaultPath), () => vault, Save);
        var pairings = new BrowserPairings(Path.Combine(_home, "browsers.json"));
        PairingVault[] vaults = [new PairingVault(vault, Save)];
        var key = Convert.ToBase64String(new byte[32]);
        Assert.True(rules.TryChange(held => held.WithRun("claude-code", run: true), out var problem), problem);
        Assert.True(folders.TryAllow(_home, "p4qz9kab", "copy", DateTimeOffset.UnixEpoch, out problem), problem);
        Assert.True(pairings.TryAdd(vaults, "laptop", BrowserIdentity.ChromeWebStore, key, DateTimeOffset.UnixEpoch, out problem), problem);
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);
        var before = Snapshot();

        Assert.False(rules.TryChange(held => held.WithRun("codex", run: true), out problem));
        Assert.EndsWith("the vault file is read-only", problem.TrimEnd('.'), StringComparison.Ordinal);
        Assert.False(folders.TryAllow(_directory, "p4qz9kab", "copy", DateTimeOffset.UnixEpoch, out problem));
        Assert.EndsWith("the vault file is read-only", problem.TrimEnd('.'), StringComparison.Ordinal);
        Assert.False(pairings.TryAdd(vaults, "work", BrowserIdentity.ChromeWebStore, key, DateTimeOffset.UnixEpoch, out problem));
        Assert.EndsWith("the vault file is read-only", problem.TrimEnd('.'), StringComparison.Ordinal);

        Assert.True(rules.TryRead(out var now, out _));
        Assert.Null(rules.Ignored);
        Assert.Equal((true, false), (now.Runs("claude-code"), now.Runs("codex")));
        Assert.Single(folders.All());
        Assert.Equal("laptop", Assert.Single(pairings.List([vault])).Id);
        Assert.Equal(before, Snapshot());
    }

    /// <summary>What the vault answers for every field and login, and for a project's run, refusals included.</summary>
    private static List<string> Answers(Vault vault)
    {
        var clock = new FixedClock();
        var source = new VaultCredentialSource(() => vault, clock);
        List<string> answers = [];

        foreach (var entry in vault.ReadEntries().OrderBy(entry => entry.Path, StringComparer.Ordinal))
        {
            var name = EntryName.Of(entry) with { Uuid = entry.Uuid };

            foreach (var field in vault.Fields(name)!.Select(field => field.Name).Concat(["password", "username"]).Distinct(StringComparer.Ordinal))
            {
                var stored = source.StoredType(name, field);

                var given = source.TryRead(name, field, FieldTypes.Of(stored ?? FieldType.Secret).Release, out var value, out var failure, out _);
                using (value)
                {
                    answers.Add($"{entry.Path} {field} {stored}: {(given ? new string(value!.Value) : failure.ToString())}");
                }
            }

            var login = vault.ReadSavedLogin(entry.Uuid!, out var saved);
            answers.Add($"{entry.Path} login {login}: {saved?.Username.Value ?? saved?.Username.Refusal} {saved?.Password.Value ?? saved?.Password.Refusal}");
        }

        var run = EnvResolution.Resolve(vault, "shop", clock);
        answers.Add($"run {run.Outcome}");
        answers.AddRange(run.Variables.OrderBy(variable => variable.Key, StringComparer.Ordinal).Select(variable => $"run {variable.Key}={variable.Value}"));
        return answers;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 7, 26, 15, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Every file in the vault's folder, backups included, by name and content.</summary>
    private Dictionary<string, string> Snapshot() =>
        Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories)
            .ToDictionary(file => file, file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))));
}
