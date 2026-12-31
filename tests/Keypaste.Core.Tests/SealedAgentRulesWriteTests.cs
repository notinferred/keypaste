using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Changes to a vault's agent rules lose none of each other, a reader never sees a change half made, one that stops part-way through is
/// settled by the next read, and rules that are ignored stay as they are until the person starts them over.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SealedAgentRulesWriteTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _other = "cursor";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-rules-write-").FullName;
    private readonly Vault _vault;
    private readonly AgentRulesFile _file;
    private readonly SealedAgentRules _rules;
    private readonly RulesWrite _writing = new();

    public SealedAgentRulesWriteTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Password = "SENTINEL-RULES-WRITE" });
        _vault.Save();
        _file = AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, VaultPath));
        _rules = Over(_vault);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string NextPath => _file.Path + ".next";

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>A second change that starts while the first is being saved waits for it and builds on it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_changes_at_once_are_both_kept(bool hasRules)
    {
        if (hasRules)
        {
            Change(_rules, rules => rules.Saying(FieldType.Note, AccessRule.Block));
        }

        Task? second = null;
        var first = new SealedAgentRules(_file, () => _vault, _writing, edit =>
        {
            second ??= Task.Run(() => Change(Over(_vault), rules => rules.Connecting(_other)), Token);
            second.Wait(TimeSpan.FromSeconds(1), Token);
            return Saved(_vault, edit);
        });

        Change(first, rules => rules.Connecting(_agent));
        await second!;

        var held = Read(_rules);
        Assert.Equal((true, true), (held.Knows(_agent), held.Knows(_other)));
        Assert.Equal(hasRules ? AccessRule.Block : AccessRule.Ask, held.Answers(FieldType.Note));
        Assert.Null(_rules.Ignored);
    }

    /// <summary>While another keypaste holds the rules' lock a change ends in a message within the wait, and changes nothing.</summary>
    [Fact]
    public void A_held_lock_ends_in_a_message_and_changes_nothing()
    {
        Change(_rules, rules => rules.Connecting(_agent));
        var before = File.ReadAllText(_file.Path);

        using (new FileStream(_file.Path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            Assert.False(_rules.TryChange(rules => rules.Connecting(_other), out var problem));
            Assert.Contains("another keypaste is changing these agent rules", problem, StringComparison.Ordinal);
        }

        Assert.Equal(before, File.ReadAllText(_file.Path));
        Assert.Equal((true, false), (Read(_rules).Knows(_agent), Read(_rules).Knows(_other)));
    }

    /// <summary>A lock file whose process is gone holds nobody up.</summary>
    [Fact]
    public void A_lock_file_left_behind_is_no_obstacle()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file.Path)!);
        File.WriteAllText(_file.Path + ".lock", "left by a process that is gone");

        Change(_rules, rules => rules.Connecting(_agent));

        Assert.True(Read(_rules).Knows(_agent));
    }

    /// <summary>From the vault counting a change to the file holding it, a reader gets the rules last kept, not the defaults and not the new ones.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_reader_during_a_change_gets_the_rules_last_kept(bool afterTheSave)
    {
        Change(_rules, rules => rules.Connecting(_agent));
        (bool, bool, string?)? seen = null;
        var writer = new SealedAgentRules(_file, () => _vault, _writing, edit =>
        {
            edit(_vault);

            if (afterTheSave)
            {
                _vault.Save();
            }

            var reader = Over(_vault);
            var held = Read(reader);
            seen = (held.Knows(_agent), held.Knows(_other), reader.Ignored);

            if (!afterTheSave)
            {
                _vault.Save();
            }

            return AgentSave.Saved;
        });

        Change(writer, rules => rules.Connecting(_other));

        Assert.Equal((true, false, null), seen);
        Assert.Equal((true, true), (Read(_rules).Knows(_agent), Read(_rules).Knows(_other)));
    }

    /// <summary>A change whose save puts a merged copy in place of the open one is seen whole or not at all, also by a reader that began with the copy before it.</summary>
    [Fact]
    public void A_change_that_swaps_the_open_copy_is_never_read_half_made()
    {
        Change(_rules, rules => rules.Connecting(_agent));
        var identity = VaultIdentity.Of(_directory, VaultPath);
        var proposed = LinkedAccess.Read(_vault, identity, Read(_rules).Sentences);

        using (var other = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword))
        {
            other.AddEntry(new VaultEntry { GroupPath = "work", Title = "gitlab", Password = "SENTINEL-RULES-SWAP" });
            other.Save();
        }

        var open = _vault;
        Vault? merged = null;
        (bool, bool, string?)? during = null;
        var writer = new SealedAgentRules(_file, () => open, _writing, edit =>
        {
            edit(open);
            var save = open.MergeAnotherSave();
            Assert.Equal(VaultMergeSaveOutcome.Saved, save.Outcome);
            open = merged = save.Copy!;
            during = Seen(new SealedAgentRules(_file, () => open, _writing, edit => Saved(open, edit)));
            Assert.Null(_writing.KeptAccessId(identity.Key));
            return AgentSave.Saved;
        });

        var asked = 0;
        var reader = new SealedAgentRules(
            _file,
            () =>
            {
                var before = open;

                if (++asked == 2)
                {
                    Change(writer, rules => rules.Connecting(_other) with { Sentences = proposed.Sentences });
                }

                return asked > 2 ? open : before;
            },
            _writing,
            edit => Saved(open, edit));

        var after = Seen(reader);

        using (merged)
        {
            Assert.NotNull(merged);
            Assert.Equal(((true, false, null), (true, true, null)), (during, after));
            Assert.Equal(_vault.NewAccessId, _writing.KeptAccessId(identity.Key));
        }
    }

    /// <summary>A screen that borrowed the previous copy can finish reading it after a reload and a rules change.</summary>
    [Fact]
    public void Reading_a_replaced_copy_with_the_same_root_cannot_forget_the_current_id()
    {
        Change(_rules, rules => rules.Connecting(_agent));
        var identity = VaultIdentity.Of(_directory, VaultPath);
        using var open = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        _writing.Reopened(open);
        var current = new SealedAgentRules(_file, () => open, _writing, edit => Saved(open, edit));
        Change(current, rules => rules with { Sentences = LinkedAccess.Read(open, identity, rules.Sentences).Sentences });
        var id = Assert.IsType<string>(_writing.KeptAccessId(identity.Key));

        _ = Read(_rules);

        Assert.Equal(id, _writing.KeptAccessId(identity.Key));
    }

    /// <summary>The file being unreadable for a moment refuses its rules but does not change an unlock's vault.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[unfinished")]
    public void An_interrupted_read_does_not_forget_the_id_this_unlock_kept(string? temporary)
    {
        var identity = VaultIdentity.Of(_directory, VaultPath);
        Change(_rules, rules => rules with { Sentences = LinkedAccess.Read(_vault, identity, rules.Sentences).Sentences });
        var id = Assert.IsType<string>(_writing.KeptAccessId(identity.Key));
        var before = File.ReadAllBytes(_file.Path);
        if (temporary is null)
        {
            File.Delete(_file.Path);
            _ = Read(_rules);
            Assert.Equal(SealedAgentRules.MissingText, _rules.Ignored);
        }
        else
        {
            File.WriteAllText(_file.Path, temporary);
            if (temporary.Length == 0)
            {
                _ = Read(_rules);
                Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
            }
            else
            {
                Assert.False(_rules.TryRead(out _, out _));
            }
        }

        Assert.Equal(id, _writing.KeptAccessId(identity.Key));
        File.WriteAllBytes(_file.Path, before);
        _ = Read(_rules);
        Assert.Equal(id, _writing.KeptAccessId(identity.Key));
    }

    /// <summary>A reader still holding a copy the unlock closed cannot take the ID off the final line at lock.</summary>
    [Fact]
    public void A_read_of_a_closed_copy_leaves_the_kept_id_alone()
    {
        var identity = VaultIdentity.Of(_directory, VaultPath);
        Change(_rules, rules => rules with { Sentences = LinkedAccess.Read(_vault, identity, rules.Sentences).Sentences });
        var id = Assert.IsType<string>(_writing.KeptAccessId(identity.Key));
        _vault.Dispose();

        Assert.True(_rules.TryRead(out _, out var problem), problem);
        Assert.Equal(id, _writing.KeptAccessId(identity.Key));
    }

    /// <summary>A lock while a change is being saved leaves its reader without the vault's rules, and the next unlock has the change whole.</summary>
    [Fact]
    public void A_change_a_lock_interrupts_is_whole_at_the_next_unlock()
    {
        Change(_rules, rules => rules.Connecting(_agent));
        Vault? open = _vault;
        var writer = new SealedAgentRules(_file, () => open, _writing, edit =>
        {
            var saved = Saved(open!, edit);
            open = null;
            var locked = new SealedAgentRules(_file, () => open, _writing, _ => saved);
            Assert.True(locked.TryRead(out var rules, out _));
            Assert.Equal((false, false), (rules.Knows(_agent), rules.Knows(_other)));
            return saved;
        });

        Assert.True(writer.TryChange(rules => rules.Connecting(_other), out var problem), problem);

        using var next = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        Assert.Equal((true, true, null), Seen(Over(next)));
        Assert.False(File.Exists(NextPath));
    }

    /// <summary>A change that stopped once the vault had counted it is finished by the next start, first ever or not.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_change_stopped_after_the_vault_counted_it_is_finished_at_the_next_start(bool hasRules)
    {
        if (hasRules)
        {
            Change(_rules, rules => rules.Connecting(_agent));
        }

        Stop(saves: true, rules => rules.Connecting(_other));

        using var next = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        var rules = Over(next);
        var held = Read(rules);

        Assert.Equal((hasRules, true, null), (held.Knows(_agent), held.Knows(_other), rules.Ignored));
        Assert.True(File.Exists(_file.Path));
        Assert.False(File.Exists(NextPath));
        Assert.Equal(held, Read(rules));
    }

    /// <summary>
    /// A change that stopped before the vault counted it leaves the rules as they were, and what it left is dropped; put in the file later,
    /// once the vault has counted another change, it is ignored.
    /// </summary>
    [Fact]
    public void A_change_the_vault_never_counted_never_holds()
    {
        Change(_rules, rules => rules.Connecting(_agent));
        Stop(saves: false, rules => rules.Letting(FieldType.Secret));
        Assert.True(File.Exists(NextPath), "nothing was left beside the file");
        var never = File.ReadAllText(NextPath);

        using var next = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        var rules = Over(next);
        Assert.Equal((true, AccessRule.Ask), (Read(rules).Knows(_agent), Read(rules).Answers(FieldType.Secret)));
        Assert.Null(rules.Ignored);
        Assert.False(File.Exists(NextPath));

        Change(rules, held => held.Connecting(_other));
        File.WriteAllText(_file.Path, never);

        Assert.Equal(AccessRule.Ask, Read(rules).Answers(FieldType.Secret));
        Assert.Equal(SealedAgentRules.IgnoredText, rules.Ignored);

        File.Delete(_file.Path);
        File.WriteAllText(NextPath, never);

        Assert.Equal(AccessRule.Ask, Read(rules).Answers(FieldType.Secret));
        Assert.Equal(SealedAgentRules.MissingText, rules.Ignored);
    }

    /// <summary>A save that is refused leaves the rules as they were and nothing beside them.</summary>
    [Fact]
    public void A_refused_save_leaves_the_rules_and_nothing_beside_them()
    {
        Change(_rules, rules => rules.Connecting(_agent));
        var before = File.ReadAllText(_file.Path);
        var refused = new SealedAgentRules(_file, () => _vault, new RulesWrite(), _ => new AgentSave(AgentSaveOutcome.Refused, "the vault is busy"));

        Assert.False(refused.TryChange(rules => rules.Connecting(_other), out _));

        Assert.Equal(before, File.ReadAllText(_file.Path));
        Assert.False(File.Exists(NextPath));
        Assert.True(Read(_rules).Knows(_agent));
    }

    /// <summary>
    /// An older copy of the vault put back beside newer rules does not vouch for them: they are ignored and said to be, a lock that records
    /// the types seen leaves them as they are, and the newer vault put back again follows them.
    /// </summary>
    [Fact]
    public void An_older_vault_copy_ignores_newer_rules_and_leaves_them()
    {
        Change(_rules, rules => rules.Connecting(_agent).Letting(FieldType.Note, _agent));
        var older = File.ReadAllBytes(VaultPath);
        Change(_rules, rules => rules.Connecting(_other));
        var newer = File.ReadAllBytes(VaultPath);
        var kept = File.ReadAllText(_file.Path);
        File.WriteAllBytes(VaultPath, older);

        using (var restored = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword))
        {
            LeavesIgnoredRules(restored, kept, SealedAgentRules.NewerText);

            // The vault's file changed under this unlock, so even starting over waits for the newer vault.
            File.WriteAllBytes(VaultPath, newer);
            Assert.False(Over(restored).TryStartOver(SealedAgentRules.NewerText, out var problem));
            Assert.Contains("lock and unlock", problem, StringComparison.Ordinal);
            Assert.Equal(kept, File.ReadAllText(_file.Path));
        }

        using var again = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        var rules = Over(again);
        Assert.Equal((true, true, null), (Read(rules).Knows(_agent), Read(rules).Knows(_other), rules.Ignored));
    }

    /// <summary>A lock that records the types seen leaves an edited file as it is, still ignored and still said to be.</summary>
    [Fact]
    public void Types_seen_never_start_an_edited_file_over()
    {
        Change(_rules, rules => rules.Connecting(_agent).Letting(FieldType.Note, _agent));
        Assert.True(_file.TryReadFile(out var read, out _));
        Assert.True(_file.TryWrite(read.Rules.Letting(FieldType.Secret), read.Seal, out var problem), problem);

        LeavesIgnoredRules(_vault, File.ReadAllText(_file.Path), SealedAgentRules.IgnoredText);
    }

    /// <summary>A rules file gone though the vault counted one is said to be ignored, and no lock makes a new one.</summary>
    [Fact]
    public void A_rules_file_that_is_gone_is_said_and_not_made_again()
    {
        Change(_rules, rules => rules.Saying(FieldType.Text, AccessRule.Block));
        File.Delete(_file.Path);

        LeavesIgnoredRules(_vault, kept: null, SealedAgentRules.MissingText);

        Assert.True(_rules.TryStartOver(SealedAgentRules.MissingText, out var problem), problem);
        Change(_rules, rules => rules.Connecting(_agent));
        Assert.True(Read(_rules).Knows(_agent));
        Assert.Null(_rules.Ignored);
    }

    /// <summary>
    /// Rules sealed by a keypaste that kept no seal in the vault hold by the count, and the first change keeps one, after which the earlier
    /// file is ignored like any other older one.
    /// </summary>
    [Fact]
    public void Rules_sealed_before_the_vault_kept_seals_are_taken_over_once()
    {
        Change(_rules, rules => rules.Connecting(_agent));
        WithoutKeptSeal(_vault, _file);
        var earlier = File.ReadAllText(_file.Path);

        Assert.True(Read(_rules).Knows(_agent));
        Assert.Null(_rules.Ignored);
        Assert.Equal(earlier, File.ReadAllText(_file.Path));

        Change(_rules, rules => rules.Connecting(_other));
        Assert.Equal((true, true), (Read(_rules).Knows(_agent), Read(_rules).Knows(_other)));
        Assert.True(HoldsKeptSeal(_vault));

        File.WriteAllText(_file.Path, earlier);
        Assert.Equal((true, true), (Read(_rules).Knows(_agent), Read(_rules).Knows(_other)));
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
    }

    /// <summary>Owners of several vaults starting at once in a new home agree on the one identity their rules are sealed over.</summary>
    [Fact]
    public async Task Owners_starting_at_once_agree_on_the_homes_identity()
    {
        for (var home = 0; home < 20; home++)
        {
            var directory = Path.Combine(_directory, $"home-{home}");
            using var start = new Barrier(4);
            var made = await Task.WhenAll(Enumerable.Range(0, 4).Select(owner => Task.Factory.StartNew(
                () =>
                {
                    var file = AgentRulesFile.For(directory, VaultIdentity.Of(directory, Path.Combine(directory, $"{owner}.kdbx")));
                    start.SignalAndWait(Token);
                    Assert.True(file.TryEnsureHomeId(out var id, out var problem), problem);
                    return id;
                },
                Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default)));

            Assert.Equal([AgentRulesFile.Shared(directory).HomeId()], made.Distinct());
        }
    }

    /// <summary>Takes the seal the vault keeps for a home away, as a vault an earlier keypaste saved has none.</summary>
    internal static void WithoutKeptSeal(Vault vault, AgentRulesFile file)
    {
        vault.WriteRecord(new EntryName(ReservedGroups.Keys, SealedAgentRules.CountTitle(file.HomeId()!)), AcafIds.Agent, "seal", string.Empty);
        vault.Save();
    }

    /// <summary>Counts one write as keypaste 1.0.2 does, in its own record, with no file of this form counted where this is the home's first.</summary>
    internal static void AsAnEarlierKeypasteCounts(Vault vault, AgentRulesFile file, bool isFirst)
    {
        vault.WriteRecord(new EntryName(ReservedGroups.Keys, SealedAgentRules.EarlierCountTitle(file.HomeId()!)), AcafIds.Agent, "count", "1");

        if (isFirst)
        {
            vault.WriteRecord(new EntryName(ReservedGroups.Keys, SealedAgentRules.CountTitle(file.HomeId()!)), AcafIds.Agent, "count", string.Empty);
            WithoutKeptSeal(vault, file);
        }

        vault.Save();
    }

    /// <summary>Whether the vault keeps a seal for any home.</summary>
    internal static bool HoldsKeptSeal(Vault vault) => vault.ReadRecords(ReservedGroups.Keys, "seal").Any(record => record.Value is { Length: > 0 });

    private void LeavesIgnoredRules(Vault vault, string? kept, string reason)
    {
        var rules = Over(vault);
        Assert.Equal(AccessRule.Ask, Read(rules).Answers(FieldType.Note, _agent));
        Assert.Equal(reason, rules.Ignored);

        _ = vault.Types.Effective("0b1c", "token", FieldType.Secret);
        Assert.True(SealedAgentRules.HoldsSeenTypes(vault));
        Assert.False(SealedAgentRules.TryRecordSeenAtClose(_file, vault, _writing, out var problem));

        Assert.StartsWith(reason, problem, StringComparison.Ordinal);
        Assert.Equal(kept, File.Exists(_file.Path) ? File.ReadAllText(_file.Path) : null);
        Assert.Equal(AccessRule.Ask, Read(rules).Answers(FieldType.Note, _agent));
        Assert.Equal(reason, rules.Ignored);
    }

    /// <summary>Makes a change that ends, as a crash ends it, once the vault saved it or just before.</summary>
    private void Stop(bool saves, Func<AgentRules, AgentRules> change)
    {
        // A copy of its own, since a crash takes the open vault with it.
        using var open = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        var stopping = new SealedAgentRules(_file, () => open, new RulesWrite(), edit =>
        {
            // The key the first change makes is saved before the change is.
            if (SealedAgentRules.KeyOf(open) is null)
            {
                return Saved(open, edit);
            }

            if (saves)
            {
                Saved(open, edit);
            }

            throw new InvalidOperationException("stopped");
        });

        Assert.Throws<InvalidOperationException>(() => stopping.TryChange(change, out _));
    }

    private SealedAgentRules Over(Vault vault) => new(_file, () => vault, ReferenceEquals(vault, _vault) ? _writing : new RulesWrite(), edit => Saved(vault, edit));

    private static AgentSave Saved(Vault vault, Func<Vault, bool> edit)
    {
        edit(vault);
        vault.Save();
        return AgentSave.Saved;
    }

    private static (bool Agent, bool Other, string? Ignored) Seen(SealedAgentRules rules)
    {
        var held = Read(rules);
        return (held.Knows(_agent), held.Knows(_other), rules.Ignored);
    }

    private static void Change(SealedAgentRules rules, Func<AgentRules, AgentRules> change) => Assert.True(rules.TryChange(change, out var problem), problem);

    private static AgentRules Read(SealedAgentRules rules)
    {
        Assert.True(rules.TryRead(out var held, out var problem), problem);
        return held;
    }
}
