using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A vault at a new path keeps only what its earlier agent rules block, and rules keypaste isn't using change only once the person starts
/// them over, with the old file kept.
/// </summary>
[Trait("Level", "Integration")]
public sealed class IgnoredAgentRulesTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _wayOut = "keypaste agents start-over";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-rules-ignored-").FullName;
    private readonly string _first;
    private Vault _vault;
    private SealedAgentRules _rules;

    public IgnoredAgentRulesTests()
    {
        _first = PathIn("first", "vault.kdbx");
        File.WriteAllText(PathIn("first", "notes.txt"), "beside the vault");
        _vault = ClaimedVault.Create(_first, EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Password = "SENTINEL-RULES-IGNORED" });
        _vault.Save();
        _rules = Over(_vault, _first);
        Change(rules => rules.Connecting(_agent).Letting(FieldType.Secret).Saying(FieldType.Note, AccessRule.Block));
    }

    private string OldDirectory => Path.Combine(_directory, "agents", "old");

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>
    /// A vault opened at a new path follows only what its earlier rules block, moved or copied, and starts its own from those blocks, leaving
    /// the earlier file as it was; back at its first path, its rules hold again.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_vault_at_a_new_path_keeps_only_what_its_rules_block(bool isMoved)
    {
        var kept = File.ReadAllText(RulesOf(_first).Path);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => Bring(_first, second, isMoved));

        Assert.Equal((AccessRule.Ask, AccessRule.Block, SealedAgentRules.MayBeCopyText), Held());
        Refuses(SealedAgentRules.MayBeCopyText);
        Assert.False(File.Exists(RulesOf(second).Path));

        if (isMoved)
        {
            Reopen(_first, () => File.Move(second, _first));
            Assert.Equal((AccessRule.Allow, AccessRule.Block, null), Held());
            Reopen(second, () => File.Move(_first, second));
        }

        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out var problem), problem);
        Assert.Equal((AccessRule.Ask, AccessRule.Block, null), Held());
        Assert.Equal(kept, File.ReadAllText(RulesOf(_first).Path));
    }

    /// <summary>A vault that starts over from what its earlier rules block still knows each tool's maker and that one isn't the person's, and holds none as confirmed or for any program.</summary>
    [Fact]
    public void Starting_over_keeps_a_tools_maker_and_a_no()
    {
        Change(rules => rules with
        {
            Agents =
            [
                new KnownAgent(_agent) { Maker = "anthropic", Confirmed = AgentConfirmation.Yes },
                new KnownAgent("gemini-cli") { Confirmed = AgentConfirmation.No },
                new KnownAgent("devin") { Confirmed = AgentConfirmation.Yes, IsAnyProgram = true },
            ],
        });
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        KnownAgent[] known = [new(_agent) { Maker = "anthropic" }, new("gemini-cli") { Confirmed = AgentConfirmation.No }, new("devin")];

        Assert.Equal(known, Known());
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out var problem), problem);
        Assert.Equal(known, Known());

        IEnumerable<KnownAgent> Known()
        {
            Assert.True(_rules.TryRead(out var held, out var unread), unread);
            return TestRules.WithoutConnections(held).Agents.OrderBy(agent => Array.FindIndex(known, each => each.Name == agent.Name));
        }
    }

    /// <summary>
    /// Once the person says a vault moved, all its earlier rules hold for it where it is, and once they say it is a copy, only what those
    /// refuse; either way new rules are kept for it again.
    /// </summary>
    [Theory]
    [InlineData(true, AccessRule.Allow)]
    [InlineData(false, AccessRule.Ask)]
    public void The_persons_answer_settles_whether_a_vault_moved(bool isMoved, AccessRule allowed)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => Bring(_first, second, isMoved));

        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Equal(VaultIdentity.Of(_directory, _first).Key, _rules.MovedFrom);

        Assert.True(isMoved ? _rules.TryMove(out var problem) : _rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);

        Assert.Equal((allowed, AccessRule.Block), Answers());
        Assert.Null(_rules.MovedFrom);
        Assert.Empty(Linked().MayBe);
        Say(AccessActions.Use, AccessRule.Block);
        Assert.Equal((AccessRule.Block, AccessRule.Block), Answers());
    }

    /// <summary>After a confirmed move neither a backup restored at the old path nor the original left there owns the moved vault's activity.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_vault_at_the_previous_path_is_a_copy_after_a_confirmed_move(bool restoreBackup)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var original = Assert.IsType<string>(Linked().Vault);
        var before = File.ReadAllBytes(_first);
        var earlier = RulesOf(_first);
        var kept = File.ReadAllBytes(earlier.Path);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => Bring(_first, second, restoreBackup));

        Assert.True(_rules.TryMove(out var problem), problem);
        Assert.Equal(original, Linked().Vault);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        Reopen(_first, () =>
        {
            if (restoreBackup)
            {
                File.WriteAllBytes(_first, before);
            }
        });

        var writing = new RulesWrite();
        _rules = new SealedAgentRules(earlier, () => _vault, writing, edit => Saved(_vault, edit));
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
        Assert.Null(writing.KeptAccessId(earlier.VaultKey));
        Assert.False(File.Exists(earlier.Path));
        Assert.Equal(kept, File.ReadAllBytes(Assert.Single(Directory.GetFiles(OldDirectory, $"{earlier.VaultKey}-*.toml"))));
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        var copy = Assert.IsType<string>(writing.KeptAccessId(earlier.VaultKey));
        Assert.NotEqual(original, copy);
        Assert.Equal(copy, Linked().Vault);
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Reopen(second, () => { });
        Assert.Equal(original, Linked().Vault);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
    }

    /// <summary>A copy settled before the move may still name the original by its earlier path.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_earlier_copy_cannot_give_the_moved_id_back_to_the_old_path(bool movedRulesPresent)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Assert.IsType<string>(Linked().Vault);
        var copy = PathIn("copy", "vault.kdbx");
        Reopen(copy, () => File.Copy(_first, copy));
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out var problem), problem);
        var other = Assert.IsType<string>(Linked().Vault);
        Say(AccessActions.Use, AccessRule.Block);
        var moved = PathIn("moved", "vault.kdbx");
        Reopen(moved, () => File.Copy(_first, moved));
        Assert.True(_rules.TryMove(out problem), problem);
        Assert.Equal(id, Linked().Vault);

        Reopen(_first, () =>
        {
            if (!movedRulesPresent)
            {
                File.Move(RulesOf(moved).Path, PathIn("away", "rules.toml"));
            }
        });
        Assert.Equal((AccessRule.Block, AccessRule.Block), Answers());
        Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
        Assert.Null(Linked().Vault);
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        var restored = Assert.IsType<string>(Linked().Vault);
        Assert.NotEqual(id, restored);
        Assert.NotEqual(other, restored);
        Assert.Equal((AccessRule.Block, AccessRule.Block), Answers());
    }

    /// <summary>The earlier path can still be open in the same app, even in the unlock that first kept the ID.</summary>
    [Fact]
    public void The_original_still_open_when_a_move_is_confirmed_becomes_a_copy()
    {
        var writing = new RulesWrite();
        var earlier = RulesOf(_first);
        _rules = new SealedAgentRules(earlier, () => _vault, writing, edit => Saved(_vault, edit));
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Assert.IsType<string>(writing.KeptAccessId(earlier.VaultKey));
        var second = PathIn("second", "vault.kdbx");
        File.Copy(_first, second);
        using var moved = ClaimedVault.Open(second, EnvStoreTests.MasterPassword);
        var there = Over(moved, second);

        Assert.True(there.TryMove(out var problem), problem);
        Assert.Null(writing.KeptAccessId(earlier.VaultKey));
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        var copy = Assert.IsType<string>(writing.KeptAccessId(earlier.VaultKey));
        Assert.NotEqual(id, copy);
        Assert.Equal(copy, Linked().Vault);
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
    }

    /// <summary>A stop before the vault save leaves the earlier rules alone. A stop after it leaves the move to finish at the next read.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stopped_move_gives_the_id_and_the_allow_to_only_one_path(bool saved)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Linked().Vault;
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        var earlier = RulesOf(_first);
        var kept = File.ReadAllBytes(earlier.Path);
        StopMove(_vault, saved);

        Reopen(second, () => { });
        Assert.Equal((saved ? AccessRule.Allow : AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Equal(saved ? id : null, Linked().Vault);
        Reopen(_first, () => { });
        Assert.Equal((saved ? AccessRule.Ask : AccessRule.Allow, AccessRule.Block), Answers());
        Assert.Equal(saved ? null : id, Linked().Vault);
        Assert.Equal(!saved, File.Exists(earlier.Path));
        if (saved)
        {
            Assert.Equal(kept, File.ReadAllBytes(Assert.Single(Directory.GetFiles(OldDirectory, $"{earlier.VaultKey}-*.toml"))));
        }
    }

    /// <summary>A second move can find the first one's counted rules beside their file.</summary>
    [Fact]
    public void Moving_again_after_a_stop_finishes_the_first_move_too()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Linked().Vault;
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        StopMove(_vault, saved: true);

        var third = PathIn("third", "vault.kdbx");
        Reopen(third, () => File.Move(second, third));
        Assert.True(_rules.TryMove(out var problem), problem);
        Assert.Equal(id, Linked().Vault);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        Assert.False(File.Exists(RulesOf(second).Path));
        Assert.False(File.Exists(RulesOf(_first).Path));
        Reopen(_first, () => { });
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
    }

    /// <summary>While a move was stopped the original may have counted more changes of its own.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Recovery_cannot_take_a_changed_file_or_give_its_id_to_both_vaults(bool sealedChange, bool pending)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        var second = PathIn("second", "vault.kdbx");
        File.Copy(_first, second);
        using var moved = ClaimedVault.Open(second, EnvStoreTests.MasterPassword);
        var destination = RulesOf(second);
        StopMove(moved, saved: true);
        var earlier = RulesOf(_first);
        var before = File.ReadAllBytes(earlier.Path);
        if (sealedChange)
        {
            Say(AccessActions.DeleteForever, AccessRule.Block);
        }
        else
        {
            Edit(earlier);
        }

        var changed = File.ReadAllBytes(earlier.Path);
        if (pending)
        {
            File.Move(earlier.Path, earlier.Path + ".next");
            File.WriteAllBytes(earlier.Path, before);
        }

        var writing = new RulesWrite();
        var resumed = new SealedAgentRules(destination, () => moved, writing, edit => Saved(moved, edit));

        Assert.False(resumed.TryRead(out _, out _));
        Assert.Null(writing.KeptAccessId(destination.VaultKey));
        Assert.Equal(changed, File.ReadAllBytes(pending ? earlier.Path + ".next" : earlier.Path));
        if (sealedChange)
        {
            Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        }
        else
        {
            Assert.Equal(SealedAgentRules.MayBeCopyText, Held().Ignored);
            Assert.Equal(AccessRule.Ask, Answers().Use);
        }
    }

    /// <summary>The old path can have settings of its own by the time an interrupted move finishes.</summary>
    [Fact]
    public void Finishing_a_move_after_the_old_path_was_settled_leaves_the_copy_alone()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Linked().Vault;
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        var destination = RulesOf(second);
        File.Move(destination.Path, destination.Path + ".next");

        Reopen(_first, () => { });
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        var copy = Assert.IsType<string>(Linked().Vault);
        Assert.NotEqual(id, copy);
        var earlier = RulesOf(_first);
        var settled = File.ReadAllBytes(earlier.Path);
        Reopen(second, () => { });

        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        Assert.Equal(id, Linked().Vault);
        Assert.Equal(settled, File.ReadAllBytes(earlier.Path));
        Assert.False(File.Exists(destination.Path + ".next"));
    }

    /// <summary>Starting the settings over after losing the file cannot restore the earlier ID.</summary>
    [Fact]
    public void Starting_over_after_losing_the_file_leaves_the_old_activity_with_the_old_id()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        var id = Assert.IsType<string>(Linked().Vault);
        Reopen(_first, () => { });
        var file = RulesOf(_first);
        var writing = new RulesWrite();
        _rules = new SealedAgentRules(file, () => _vault, writing, edit => Saved(_vault, edit));
        Assert.Equal(id, Linked().Vault);
        File.Delete(file.Path);
        Assert.Equal(SealedAgentRules.MissingText, Held().Ignored);
        Assert.Equal(id, writing.KeptAccessId(file.VaultKey));

        Assert.True(_rules.TryStartOver(SealedAgentRules.MissingText, out var problem), problem);

        var fresh = Assert.IsType<string>(writing.KeptAccessId(file.VaultKey));
        Assert.NotEqual(id, fresh);
        Assert.Equal(fresh, Linked().Vault);
    }

    /// <summary>The old settings cannot be in use at both paths while the move waits for somewhere to keep them.</summary>
    [Fact]
    public void A_move_waits_to_use_the_id_until_the_previous_rules_are_aside()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        var id = Linked().Vault;
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        var earlier = RulesOf(_first);
        var kept = File.ReadAllBytes(earlier.Path);
        var writing = new RulesWrite();
        var file = RulesOf(second);
        _rules = new SealedAgentRules(file, () => _vault, writing, edit => Saved(_vault, edit));
        File.WriteAllText(OldDirectory, "a file where the folder goes");

        Assert.False(_rules.TryMove(out var problem));
        Assert.Contains("could not be kept", problem, StringComparison.Ordinal);
        Assert.Equal(kept, File.ReadAllBytes(earlier.Path));
        Assert.False(_rules.TryRead(out _, out _));
        Assert.Null(writing.KeptAccessId(file.VaultKey));
        Assert.False(_rules.TryChange(rules => rules.Connecting("cursor"), out _));

        File.Delete(OldDirectory);
        Assert.Equal(AccessRule.Allow, Answers().Use);
        Assert.Equal(id, writing.KeptAccessId(file.VaultKey));
        Assert.False(File.Exists(earlier.Path));
        Assert.Equal(kept, File.ReadAllBytes(Assert.Single(Directory.GetFiles(OldDirectory))));
    }

    /// <summary>While the previous rules are changing, a move can neither take them nor save the new rules.</summary>
    [Fact]
    public void A_move_cannot_take_the_previous_rules_from_another_write()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        var before = File.ReadAllBytes(second);
        var earlier = RulesOf(_first);
        using (var held = earlier.HoldIfFree())
        {
            Assert.NotNull(held);
            Assert.False(_rules.TryMove(out _));
            Assert.True(File.Exists(earlier.Path));
            Assert.False(File.Exists(RulesOf(second).Path));
            Assert.Equal(before, File.ReadAllBytes(second));
        }

        Assert.True(_rules.TryMove(out var problem), problem);
        Assert.Equal(AccessRule.Allow, Answers().Use);
    }

    /// <summary>An Always allow until keypaste locks ended when the vault locked, so saying afterwards that the vault moved gives nothing of it.</summary>
    [Fact]
    public void Saying_it_moved_brings_back_no_allow_that_ended_when_keypaste_locked()
    {
        var linked = Linked();
        AccessSentence untilLock = new(AccessStatement.NewId(), Who.Agent(_agent), AccessActions.Use, new AccessPlace { Vault = linked.Vault }, null, AccessRule.Allow) { End = AccessEnd.AtLock };
        Change(rules => rules with { Sentences = linked.With(untilLock) });
        Assert.Equal(AccessRule.Allow, Answers().Use);
        Reopen(_first, () => { });
        Assert.Equal(AccessRule.Ask, Answers().Use);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Move(_first, second));

        Assert.True(_rules.TryMove(out var problem), problem);

        Assert.Equal(AccessRule.Ask, Answers().Use);
    }

    /// <summary>What a later copy of the vault allows isn't this one's, so saying it moved gives nothing of it.</summary>
    [Fact]
    public void Saying_it_moved_takes_nothing_a_later_copy_sealed()
    {
        var older = PathIn("second", "vault.kdbx");
        Reopen(_first, () => File.Copy(_first, older));
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        Reopen(older, () => { });

        Assert.False(_rules.TryMove(out var problem));
        Assert.Equal(SealedAgentRules.NewerText, problem);
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
    }

    /// <summary>With several files that fit, what each of them blocks holds, and nothing either allows.</summary>
    [Fact]
    public void Several_files_that_fit_each_keep_their_blocks()
    {
        var older = File.ReadAllBytes(_first);
        File.Copy(RulesOf(_first).Path, RulesOf(PathIn("third", "vault.kdbx")).Path);
        Change(rules => rules.Saying(FieldType.Note, AccessRule.Ask).Saying(FieldType.Url, AccessRule.Block).Connecting("cursor"));
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.WriteAllBytes(second, older));

        Assert.Equal((AccessRule.Ask, AccessRule.Block, SealedAgentRules.MayBeCopyText), Held());
        Assert.True(_rules.TryRead(out var held, out var problem), problem);
        Assert.Equal((AccessRule.Block, AccessRule.Ask), (held.Answers(FieldType.Url), held.Answers(FieldType.File)));
    }

    /// <summary>A file another program put where a moved vault's rules were, unsealed or edited, decides nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_another_program_put_there_is_never_taken(bool keepsTheSeal)
    {
        var file = RulesOf(_first);
        Assert.True(file.TryReadFile(out var read, out var problem), problem);
        Assert.True(file.TryWrite(read.Rules.Letting(FieldType.Note), keepsTheSeal ? read.Seal : null, out problem), problem);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Move(_first, second));

        Assert.Equal((AccessRule.Ask, AccessRule.Ask, SealedAgentRules.MissingText), Held());
        Assert.True(File.Exists(file.Path));
        Assert.False(File.Exists(RulesOf(second).Path));
    }

    /// <summary>While the rules are ignored every change is refused with the reason and what the person can do, and the file and the vault's count stay.</summary>
    [Theory]
    [InlineData("edited", SealedAgentRules.IgnoredText)]
    [InlineData("deleted", SealedAgentRules.MissingText)]
    [InlineData("older vault", SealedAgentRules.NewerText)]
    public void A_change_while_the_rules_are_ignored_is_refused_with_the_reason(string how, string reason)
    {
        var file = RulesOf(_first);

        switch (how)
        {
            case "edited":
                Edit(file);
                break;
            case "deleted":
                File.Delete(file.Path);
                break;
            default:
                var older = File.ReadAllBytes(_first);
                Change(rules => rules.Connecting("cursor"));
                Change(rules => rules.Connecting("gemini-cli"));
                Reopen(_first, () => File.WriteAllBytes(_first, older));
                break;
        }

        var before = File.Exists(file.Path) ? File.ReadAllText(file.Path) : null;
        var vault = File.ReadAllBytes(_first);
        Assert.Equal((AccessRule.Ask, how == "older vault" ? AccessRule.Block : AccessRule.Ask, reason), Held());

        Refuses(reason);

        Assert.Equal(before, File.Exists(file.Path) ? File.ReadAllText(file.Path) : null);
        Assert.Equal(vault, File.ReadAllBytes(_first));
        Assert.Equal(reason, Held().Ignored);
    }

    /// <summary>Starting over leaves the defaults, keeps the old file as it was, and changes are made again.</summary>
    [Fact]
    public void Starting_over_keeps_the_old_file_and_takes_changes_again()
    {
        var file = RulesOf(_first);
        Edit(file);
        var edited = File.ReadAllText(file.Path);

        Assert.True(_rules.TryStartOver(SealedAgentRules.IgnoredText, out var problem), problem);

        Assert.Equal((AccessRule.Ask, AccessRule.Ask, null), Held());
        Assert.Equal(edited, File.ReadAllText(Assert.Single(Directory.GetFiles(OldDirectory))));
        Change(rules => rules.Connecting(_agent));
        Assert.True(_rules.TryRead(out var held, out _));
        Assert.True(held.Knows(_agent));
    }

    /// <summary>Only the last three old files of a vault are kept, and another vault's stay.</summary>
    [Fact]
    public void The_last_three_old_files_are_kept()
    {
        var file = RulesOf(_first);
        Directory.CreateDirectory(OldDirectory);
        var anothers = Path.Combine(OldDirectory, "0123456789abcdef-20260101T000000000.toml");
        File.WriteAllText(anothers, "another vault's");
        List<string> edited = [];

        for (var time = 0; time < 4; time++)
        {
            Change(rules => rules.Connecting($"agent-{time}"));
            Edit(file);
            edited.Add(File.ReadAllText(file.Path));
            Assert.True(_rules.TryStartOver(SealedAgentRules.IgnoredText, out var problem), problem);
        }

        Assert.True(File.Exists(anothers));
        Assert.Equal(edited[1..], Directory.GetFiles(OldDirectory).Where(kept => kept != anothers).Order(StringComparer.Ordinal).Select(File.ReadAllText));
    }

    /// <summary>When the old file can't be kept, or the vault can't be saved, nothing changes.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Starting_over_that_fails_changes_nothing(bool keepsTheOld)
    {
        var file = RulesOf(_first);
        Edit(file);
        var edited = File.ReadAllText(file.Path);

        if (!keepsTheOld)
        {
            File.WriteAllText(OldDirectory, "a file where the folder goes");
        }

        var refused = new SealedAgentRules(file, () => _vault, new RulesWrite(), keepsTheOld ? _ => new AgentSave(AgentSaveOutcome.Refused, "the vault is busy") : edit => Saved(_vault, edit));

        Assert.False(refused.TryStartOver(SealedAgentRules.IgnoredText, out var problem));

        Assert.Contains(keepsTheOld ? "the vault is busy" : "could not be kept", problem, StringComparison.Ordinal);
        Assert.Equal(edited, File.ReadAllText(file.Path));
        Assert.Equal(SealedAgentRules.IgnoredText, Held().Ignored);
    }

    /// <summary>When the reason the person was asked about no longer holds, as when a file is put back meanwhile, nothing starts over.</summary>
    [Fact]
    public void A_reason_that_changed_while_asking_starts_nothing_over()
    {
        var file = RulesOf(_first);
        Edit(file);
        var edited = File.ReadAllText(file.Path);

        Assert.False(_rules.TryStartOver(SealedAgentRules.MissingText, out var problem));

        Assert.Contains("try again", problem, StringComparison.Ordinal);
        Assert.Equal(edited, File.ReadAllText(file.Path));
    }

    /// <summary>Rules in use never start over.</summary>
    [Fact]
    public void Rules_in_use_never_start_over()
    {
        var before = File.ReadAllText(RulesOf(_first).Path);

        Assert.False(_rules.TryStartOver(said: null, out var problem));

        Assert.Contains("in use", problem, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(RulesOf(_first).Path));
        Assert.False(Directory.Exists(OldDirectory));
    }

    /// <summary>A file that can't be read, or is larger than any rules file, refuses every agent and says the way out, and the rules start over from it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_that_cannot_be_read_is_started_over_from(bool isLarge)
    {
        var file = RulesOf(_first);
        File.WriteAllText(file.Path, "this is no rules file");

        if (isLarge)
        {
            using var large = new FileStream(file.Path, FileMode.Open, FileAccess.Write);
            large.SetLength(3L * 1024 * 1024 * 1024);
        }

        Assert.False(_rules.TryRead(out _, out _));
        Refuses("left it as it is");

        Assert.True(_rules.TryStartOver(said: null, out var problem), problem);
        Assert.Equal((AccessRule.Ask, AccessRule.Ask, null), Held());
        Assert.Single(Directory.GetFiles(OldDirectory));
    }

    /// <summary>A pipe in the file's place holds no reader up, and is set aside like any other file.</summary>
    [Fact]
    public async Task A_pipe_in_the_files_place_holds_no_reader_up()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a pipe has a place in a folder on Unix alone");
        var file = RulesOf(_first);
        File.Delete(file.Path);

        using (var made = System.Diagnostics.Process.Start("mkfifo", [file.Path]))
        {
            await made.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        var problem = await Task.Run(() => _rules.TryRead(out _, out var why) ? null : why, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Contains("not a regular file", problem, StringComparison.Ordinal);
        Assert.True(_rules.TryStartOver(said: null, out problem), problem);
        Assert.Null(Held().Ignored);
    }

    /// <summary>Rules the vault counted that wait beside a file that can't be read hold again, rather than starting over.</summary>
    [Fact]
    public void Counted_rules_beside_an_unreadable_file_hold_again()
    {
        var file = RulesOf(_first);
        File.Move(file.Path, file.Path + ".next");
        File.WriteAllText(file.Path, "this is no rules file");

        Assert.True(_rules.TryStartOver(said: null, out var problem), problem);

        Assert.Equal((AccessRule.Allow, AccessRule.Block, null), Held());
    }

    /// <summary>What the first vault's rules block for one agent holds in a second one before and after it starts its own.</summary>
    [Fact]
    public void One_agents_block_holds_in_a_second_vault_that_starts_its_own()
    {
        Change(rules => rules.Saying(FieldType.Url, AccessRule.Block, _agent).Connecting("cursor"));
        var copy = PathIn("second", "vault.kdbx");
        Reopen(copy, () => File.Copy(_first, copy));
        Assert.True(_rules.TryRead(out var before, out var problem), problem);
        Assert.Equal(AccessRule.Block, before.Answers(FieldType.Url, _agent));

        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);

        Assert.True(_rules.TryRead(out var after, out problem), $"after starting over: {problem}");
        Assert.Equal(AccessRule.Block, after.Answers(FieldType.Url, _agent));
    }

    /// <summary>A second copy opened after the first vault was renamed gets nothing the rules allow, and neither does the renamed one before the person says which it is.</summary>
    [Fact]
    public void A_copy_opened_after_a_rename_gets_no_allow()
    {
        var copy = PathIn("second", "backup.kdbx");
        var renamed = PathIn("first", "renamed.kdbx");
        Reopen(copy, () =>
        {
            File.Copy(_first, copy);
            File.Move(_first, renamed);
        });
        var inCopy = Held();
        Reopen(renamed, () => { });

        Assert.Equal((AccessRule.Ask, AccessRule.Block, SealedAgentRules.MayBeCopyText), inCopy);
        Assert.Equal(inCopy, Held());
    }

    /// <summary>A folder in the file's place is said, and nothing starts over.</summary>
    [Fact]
    public void Starting_over_with_a_folder_in_the_files_place_says_what_became_of_it()
    {
        var file = RulesOf(_first);
        File.Delete(file.Path);
        Directory.CreateDirectory(file.Path);

        var started = _rules.TryStartOver(said: null, out var problem);

        Assert.False(started);
        Assert.Contains("is a folder", problem, StringComparison.Ordinal);
        Assert.True(Directory.Exists(file.Path));
    }

    /// <summary>An older copy at another path keeps what the newer rules block.</summary>
    [Fact]
    public void An_older_copy_at_another_path_keeps_the_blocks()
    {
        var older = File.ReadAllBytes(_first);
        Change(rules => rules.Connecting("cursor"));
        var copy = PathIn("second", "vault.kdbx");
        Reopen(copy, () => File.WriteAllBytes(copy, older));

        var held = Held();

        Assert.Equal((AccessRule.Ask, AccessRule.Block), (held.Secret, held.Note));
    }

    /// <summary>A damaged count of the vault's changes is said, refuses each change with the way out, and is counted anew once the rules start over.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_damaged_count_is_said_and_can_be_started_over_from(bool hasFile)
    {
        var file = RulesOf(_first);
        var earlier = File.ReadAllText(file.Path);
        _vault.WriteRecord(new EntryName(ReservedGroups.Keys, SealedAgentRules.CountTitle(file.HomeId()!)), AcafIds.Agent, "count", "damaged");
        _vault.Save();

        if (!hasFile)
        {
            File.Delete(file.Path);
        }

        var note = hasFile ? AccessRule.Block : AccessRule.Ask;
        Assert.Equal((AccessRule.Ask, note, SealedAgentRules.UncountedText), Held());
        Refuses(SealedAgentRules.UncountedText);

        Assert.True(_rules.TryStartOver(SealedAgentRules.UncountedText, out var problem), problem);
        Assert.Equal((note, null), (Held().Note, Held().Ignored));
        Change(rules => rules.Connecting("cursor"));

        File.WriteAllText(file.Path, earlier);
        Assert.Equal((AccessRule.Ask, SealedAgentRules.IgnoredText), (Held().Secret, Held().Ignored));
    }

    /// <summary>Starting over from a file that can't be read, or that isn't the vault's, keeps what its rules at another path block.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Starting_over_in_a_wrong_files_place_keeps_the_blocks_elsewhere(bool isReadable)
    {
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        var file = RulesOf(second);
        File.WriteAllText(file.Path, isReadable ? string.Empty : "this is no rules file");

        Assert.True(_rules.TryStartOver(isReadable ? SealedAgentRules.MayBeCopyText : null, out var problem), problem);

        Assert.Equal((AccessRule.Ask, AccessRule.Block, null), Held());
        Assert.Single(Directory.GetFiles(OldDirectory));
    }

    /// <summary>A stop between keeping the old file and saving the new rules leaves nothing allowed and lets the person start over again.</summary>
    [Fact]
    public void A_stop_part_way_through_starting_over_can_be_started_over_again()
    {
        var file = RulesOf(_first);
        Edit(file);
        var stops = new SealedAgentRules(file, () => _vault, new RulesWrite(), _ => throw new InvalidOperationException("stopped"));
        Assert.Throws<InvalidOperationException>(() => stops.TryStartOver(SealedAgentRules.IgnoredText, out _));

        var held = Held();
        Assert.Equal((AccessRule.Ask, SealedAgentRules.MissingText), (held.Secret, held.Ignored));
        Assert.Single(Directory.GetFiles(OldDirectory));
        Assert.True(_rules.TryStartOver(SealedAgentRules.MissingText, out var problem), problem);
        Assert.Null(Held().Ignored);
    }

    /// <summary>A file that can't be read for a moment is read again once it can, so its blocks hold.</summary>
    [Fact]
    public void A_file_busy_for_a_moment_is_read_again()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a file's mode is set on Unix alone");
            return;
        }

        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        var first = RulesOf(_first).Path;
        File.SetUnixFileMode(first, UnixFileMode.None);
        _ = Held();
        File.SetUnixFileMode(first, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        Assert.Equal(AccessRule.Block, Held().Note);
    }

    /// <summary>With the vault's count damaged and its kept seal whole, the file that seal is of keeps its blocks.</summary>
    [Fact]
    public void A_damaged_count_keeps_the_blocks_of_the_file_sealed_last()
    {
        _vault.WriteRecord(new EntryName(ReservedGroups.Keys, SealedAgentRules.CountTitle(RulesOf(_first).HomeId()!)), AcafIds.Agent, "count", "damaged");
        _vault.Save();

        Assert.Equal((AccessRule.Ask, AccessRule.Block), (Held().Secret, Held().Note));
    }

    /// <summary>A field recorded as a blocked type stays blocked at a new path when its stored type is a looser one.</summary>
    [Fact]
    public void A_field_recorded_as_a_blocked_type_stays_blocked_at_a_new_path()
    {
        var item = new string('a', 32);
        Change(rules => rules.Confirming(new ConfirmedType(item, "PEM", FieldType.PrivateKey)));
        Assert.Equal(AccessRule.Block, Pem());
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));

        Assert.Equal(AccessRule.Block, Pem());

        AccessRule Pem()
        {
            Assert.True(_rules.TryRead(out var held, out var problem), problem);
            return held.Answers(held.ConfirmedFor(item, "PEM") ?? FieldType.Text, _agent);
        }
    }

    /// <summary>Where files record different types for one field, the strictest holds, and of two as strict the one that is blocked; a type looser than a Secret is not kept.</summary>
    [Fact]
    public void Types_recorded_at_other_paths_hold_as_the_strictest()
    {
        var item = new string('b', 32);
        AgentRules Recording(params (string Field, FieldType Type)[] types) =>
            types.Aggregate(AgentRules.Defaults.Saying(FieldType.Note, AccessRule.Block), (rules, each) => rules.Confirming(new ConfirmedType(item, each.Field, each.Type)));

        var held = AgentRules.OnlyBlocks(
        [
            Recording(("KEY", FieldType.PrivateKey), ("MEMO", FieldType.Certificate), ("HOST", FieldType.Text)),
            Recording(("KEY", FieldType.Secret), ("MEMO", FieldType.Note), ("HOST", FieldType.Text)),
        ]);

        Assert.Equal((FieldType.PrivateKey, FieldType.Note, FieldType.Secret), (held.ConfirmedFor(item, "KEY"), held.ConfirmedFor(item, "MEMO"), held.ConfirmedFor(item, "HOST")));
    }

    /// <summary>Rules don't start over while a file that may hold their blocks can't be opened, since nothing looks for it afterwards.</summary>
    [Fact]
    public void Starting_over_waits_for_a_file_that_cannot_be_opened()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a file's mode is set on Unix alone");
            return;
        }

        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        var first = RulesOf(_first).Path;
        File.SetUnixFileMode(first, UnixFileMode.None);

        Assert.False(_rules.TryStartOver(Held().Ignored, out var problem));
        Assert.Contains(first, problem, StringComparison.Ordinal);

        File.SetUnixFileMode(first, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.True(_rules.TryStartOver(Held().Ignored, out problem), problem);
        Assert.Equal((AccessRule.Block, null), (Held().Note, Held().Ignored));
    }

    /// <summary>A field renamed while its rules can't be followed is blocked under the new name once they start over, also after a start-over that was refused.</summary>
    [Fact]
    public void A_block_follows_a_rename_made_before_a_refused_start_over()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a file's mode is set on Unix alone");
            return;
        }

        var item = new EntryName("work", "github");
        _vault.SetFields(item, [new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text)]);
        _vault.Save();
        var id = _vault.EntryUuid(item)!;
        Change(rules => rules.SayingIn(_vault, AccessActions.Read, AccessRule.Block, new AccessPlace { Item = id, Field = "Region" }, _agent));
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        var first = RulesOf(_first).Path;
        File.SetUnixFileMode(first, UnixFileMode.None);
        _vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit("Region", "Zone")] });
        Assert.False(_rules.TryStartOver(Held().Ignored, out _));

        File.SetUnixFileMode(first, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.True(_rules.TryStartOver(Held().Ignored, out var problem), problem);

        Assert.Equal(AccessRule.Block, Linked().Request(Who.Agent(_agent), AccessActions.Read, id, "Zone", new RuledType(FieldType.Text))!.Decide(default).Answer);
    }

    /// <summary>The home's one earlier file for every vault gives a copy nothing it allows.</summary>
    [Fact]
    public void The_homes_earlier_file_gives_a_copy_no_allow()
    {
        var shared = AgentRulesFile.Shared(_directory);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () =>
        {
            File.Copy(_first, second);
            File.Move(RulesOf(_first).Path, shared.Path);
        });
        _rules = new SealedAgentRules(RulesOf(second), () => _vault, new RulesWrite(), edit => Saved(_vault, edit), shared);

        Assert.Equal((AccessRule.Ask, AccessRule.Block), (Held().Secret, Held().Note));
    }

    private void StopMove(Vault vault, bool saved)
    {
        var earlier = RulesOf(_first);
        var kept = File.ReadAllBytes(earlier.Path);
        var rules = new SealedAgentRules(RulesOf(vault.Path), () => vault, new RulesWrite(), edit =>
        {
            Assert.Equal(kept, File.ReadAllBytes(earlier.Path));
            if (saved)
            {
                Saved(vault, edit);
            }

            throw new InvalidOperationException("stopped");
        });
        Assert.Throws<InvalidOperationException>(() => rules.TryMove(out _));
    }

    private LinkedAccess Linked()
    {
        Assert.True(_rules.TryRead(out var held, out var problem), problem);
        return LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, _vault.Path), held.Sentences);
    }

    private void Say(AccessActions action, AccessRule answer)
    {
        var linked = Linked();
        AccessSentence said = new(AccessStatement.NewId(), Who.Agent(_agent), action, new AccessPlace { Vault = linked.Vault }, null, answer);
        Change(rules => rules with { Sentences = linked.With(said) });
    }

    /// <summary>What decides using its item, and deleting it forever.</summary>
    private (AccessRule Use, AccessRule Delete) Answers()
    {
        var linked = Linked();
        var item = _vault.EntryUuid(new EntryName("work", "github"))!.ToLowerInvariant();
        return (Of(AccessActions.Commands), Of(AccessActions.DeleteForever));

        AccessRule Of(AccessActions action) =>
            linked.Request(Who.Agent(_agent), action, item, RequestSubject.Parse("password"), new RuledType(FieldType.Secret))!.Decide(DateTimeOffset.UtcNow).Answer;
    }

    private static void Edit(AgentRulesFile file)
    {
        Assert.True(file.TryReadFile(out var read, out var problem), problem);
        Assert.True(file.TryWrite(read.Rules.Letting(FieldType.Note), read.Seal, out problem), problem);
    }

    private static SealedAgentRules Over(AgentRulesFile file, Vault vault) => new(file, () => vault, new RulesWrite(), edit => Saved(vault, edit));

    private static AgentSave Saved(Vault vault, Func<Vault, bool> edit)
    {
        edit(vault);
        vault.Save();
        return AgentSave.Saved;
    }

    private SealedAgentRules Over(Vault vault, string path) => Over(RulesOf(path), vault);

    private AgentRulesFile RulesOf(string path) => AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, path));

    private string PathIn(string folder, string name)
    {
        Directory.CreateDirectory(Path.Combine(_directory, folder));
        return Path.Combine(_directory, folder, name);
    }

    private static void Bring(string from, string to, bool isMoved)
    {
        if (isMoved)
        {
            File.Move(from, to);
        }
        else
        {
            File.Copy(from, to);
        }
    }

    /// <summary>Closes the vault, does something to its file, and opens the one at a path.</summary>
    private void Reopen(string path, Action meanwhile)
    {
        _vault.Dispose();
        meanwhile();
        _vault = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
        _rules = Over(_vault, path);
    }

    private void Change(Func<AgentRules, AgentRules> change) => Assert.True(_rules.TryChange(change, out var problem), problem);

    private void Refuses(string reason)
    {
        Assert.False(_rules.TryChange(rules => rules.Connecting("cursor"), out var problem));
        Assert.Contains(reason, problem, StringComparison.Ordinal);
        Assert.Contains(_wayOut, problem, StringComparison.Ordinal);
    }

    private (AccessRule Secret, AccessRule Note, string? Ignored) Held()
    {
        Assert.True(_rules.TryRead(out var held, out var problem), problem);
        return (held.Answers(FieldType.Secret), held.Answers(FieldType.Note), _rules.Ignored);
    }
}
