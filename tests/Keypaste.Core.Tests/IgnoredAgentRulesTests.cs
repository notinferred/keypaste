using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Upgrades;
using Keypaste.Infrastructure;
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
        Change(rules => (rules with { Sentences = rules.Sentences.Shown() }).Connecting(_agent).Letting(FieldType.Secret).Saying(FieldType.Note, AccessRule.Block));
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

    /// <summary>The earlier file can still name the very path the vault came back to. Only a move takes its ID.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Returning_to_the_path_still_named_in_another_file_needs_an_answer(bool isMoved)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var original = Assert.IsType<string>(Linked().Vault);
        var second = PathIn("second", "vault.kdbx");
        File.Copy(_first, second);
        File.Move(RulesOf(_first).Path, RulesOf(second).Path);

        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
        Assert.Null(Linked().Vault);
        Assert.True(isMoved ? _rules.TryMove(out var problem) : _rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);

        Assert.Equal((isMoved ? AccessRule.Allow : AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Equal(isMoved, original == Assert.IsType<string>(Linked().Vault));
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
        Assert.Equal(kept, File.ReadAllBytes(earlier.Path));
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        Assert.Equal(kept, File.ReadAllBytes(Assert.Single(Directory.GetFiles(OldDirectory))));
        var copy = Assert.IsType<string>(writing.KeptAccessId(earlier.VaultKey));
        Assert.NotEqual(original, copy);
        Assert.Equal(copy, Linked().Vault);
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Reopen(second, () => { });
        Assert.Equal(original, Linked().Vault);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
    }

    /// <summary>A path can also be known for a different root group. That entry cannot hide the ID in use here.</summary>
    [Fact]
    public void A_previous_vault_at_the_same_path_cannot_hide_a_move()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Linked().Vault;
        var second = PathIn("second", "vault.kdbx");
        var otherRoot = Guid.NewGuid().ToString("N");
        Change(rules => rules with
        {
            Sentences = rules.Sentences with
            {
                Vaults =
                [
                    new KnownVault(AccessStatement.NewId(), RulesOf(_first).VaultKey, otherRoot, _first),
                    new KnownVault(AccessStatement.NewId(), RulesOf(second).VaultKey, otherRoot, second),
                    .. rules.Sentences.Vaults,
                ],
            },
        });
        Assert.Equal(id, Linked().Vault);
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        Assert.Equal(id, Linked().Vault);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        Reopen(_first, () => { });
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Null(Linked().Vault);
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

        Reopen(_first, () => { });
        if (!movedRulesPresent)
        {
            var away = PathIn("away", "rules.toml");
            File.Move(RulesOf(moved).Path, away);
            Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
            Assert.Null(_rules.Ignored);
            Assert.Equal(id, Linked().Vault);
            File.Move(away, RulesOf(moved).Path);
        }

        Assert.Equal((AccessRule.Block, AccessRule.Block), Answers());
        Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
        Assert.Null(Linked().Vault);
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        var restored = Assert.IsType<string>(Linked().Vault);
        Assert.NotEqual(id, restored);
        Assert.NotEqual(other, restored);
        Assert.Equal((AccessRule.Block, AccessRule.Block), Answers());
        Reopen(moved, () => { });
        Assert.Equal(id, Linked().Vault);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
    }

    /// <summary>The earlier path can still be open in the same app, even in the unlock that first kept the ID.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_original_still_open_when_a_move_is_confirmed_becomes_a_copy(bool alsoWaiting)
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
        if (alsoWaiting)
        {
            File.Copy(earlier.Path, earlier.Path + ".next");
        }

        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Null(writing.KeptAccessId(earlier.VaultKey));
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
        Assert.Equal(kept, File.ReadAllBytes(earlier.Path));
        Assert.False(File.Exists(RulesOf(second).Path + ".next"));
    }

    /// <summary>A stop before counting a move still leaves a different vault's file at the destination for its copies to follow.</summary>
    [Fact]
    public void A_stopped_move_leaves_the_destinations_refusals_in_place()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        var second = PathIn("second", "vault.kdbx");
        var backup = PathIn("backup", "vault.kdbx");
        var file = RulesOf(second);
        using (var previous = ClaimedVault.Create(second, EnvStoreTests.MasterPassword))
        {
            Assert.True(Over(file, previous).TryChange(rules => rules.Saying(FieldType.Url, AccessRule.Block), out var problem), problem);
        }

        var kept = File.ReadAllBytes(file.Path);
        Reopen(second, () =>
        {
            File.Move(second, backup);
            File.Copy(_first, second);
        });
        StopMove(_vault, saved: false);
        Reopen(backup, () => { });

        Assert.Equal(AccessRule.Block, Read().Answers(FieldType.Url));
        Assert.Equal(kept, File.ReadAllBytes(file.Path));
        Assert.Equal(kept, File.ReadAllBytes(Assert.Single(Directory.GetFiles(OldDirectory))));
    }

    /// <summary>A second move can find the first one's counted rules beside their file.</summary>
    [Fact]
    public void Moving_again_after_a_stop_can_use_the_counted_rules_at_the_intermediate_path()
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
        Assert.True(File.Exists(RulesOf(second).Path + ".next"));
        Assert.True(File.Exists(RulesOf(_first).Path));
        Reopen(_first, () => { });
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
    }

    /// <summary>Only the vault being saved has a change to finish, whatever happened at its earlier path.</summary>
    [Theory]
    [InlineData("edited")]
    [InlineData("damaged")]
    [InlineData("replaced")]
    [InlineData("saved")]
    [InlineData("saved-first")]
    public void A_stopped_move_recovers_even_when_the_earlier_file_changed(string change)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Linked().Vault;
        var second = PathIn("second", "vault.kdbx");
        File.Copy(_first, second);
        var earlier = RulesOf(_first);
        using (var moved = ClaimedVault.Open(second, EnvStoreTests.MasterPassword))
        {
            if (change == "saved")
            {
                Change(rules =>
                {
                    StopMove(moved, saved: true);
                    return rules.Saying(FieldType.Url, AccessRule.Block);
                });
            }
            else if (change == "saved-first")
            {
                StopMove(moved, saved: true, () =>
                {
                    var pending = RulesOf(second).Path + ".next";
                    var away = PathIn("away", "rules.toml");
                    File.Move(pending, away);
                    Change(rules => rules.Saying(FieldType.Url, AccessRule.Block));
                    File.Move(away, pending);
                });
            }
            else
            {
                StopMove(moved, saved: true);
                switch (change)
                {
                    case "edited":
                        Edit(earlier);
                        break;
                    case "damaged":
                        File.WriteAllText(earlier.Path, "[unfinished");
                        break;
                    case "replaced":
                        var other = PathIn("other", "vault.kdbx");
                        using (var replacement = ClaimedVault.Create(other, EnvStoreTests.MasterPassword))
                        {
                            replacement.Save();
                            Assert.True(Over(replacement, other).TryChange(rules => rules.Connecting("cursor"), out var why), why);
                        }

                        Reopen(_first, () =>
                        {
                            File.Move(other, _first, overwrite: true);
                            File.Move(RulesOf(other).Path, earlier.Path, overwrite: true);
                        });
                        break;
                }
            }
        }

        var changed = File.ReadAllBytes(earlier.Path);
        Reopen(second, () => { });
        if (change is "saved" or "saved-first")
        {
            Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
            Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
            Assert.True(_rules.TryMove(out var problem), problem);
            Assert.Equal(AccessRule.Block, Read().Answers(FieldType.Url));
        }

        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        Assert.Equal(id, Linked().Vault);
        Assert.Null(_rules.Ignored);
        Change(rules => rules.Connecting("cursor"));
        Assert.Equal(changed, File.ReadAllBytes(earlier.Path));
        Assert.False(File.Exists(RulesOf(second).Path + ".next"));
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

    /// <summary>No earlier file, lock or folder of kept files is needed to write a move at its destination.</summary>
    [Fact]
    public void Moving_writes_only_at_the_new_path()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        var earlier = RulesOf(_first);
        var before = File.ReadAllBytes(earlier.Path);
        File.WriteAllText(OldDirectory, "a file where the folder goes");
        using var held = earlier.HoldIfFree();
        Assert.NotNull(held);

        Assert.True(_rules.TryMove(out var problem), problem);

        Assert.Equal(AccessRule.Allow, Answers().Use);
        Assert.Equal(before, File.ReadAllBytes(earlier.Path));
    }

    /// <summary>Each path can count the same change number independently while the other file is unreadable.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Equal_counts_with_the_same_id_hold_both_refusals_until_either_answer_at_either_path(bool atFirst, bool isMoved)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Assert.IsType<string>(Linked().Vault);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        Change(rules => rules.Saying(FieldType.File, AccessRule.Block));
        var file = RulesOf(second).Path;
        var kept = File.ReadAllBytes(file);
        Reopen(_first, () => File.WriteAllText(file, "[unfinished"));
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        Change(rules => rules.Saying(FieldType.Url, AccessRule.Block));
        Change(rules => rules);
        File.WriteAllBytes(file, kept);

        var chosen = atFirst ? _first : second;
        var other = atFirst ? second : _first;
        Unsettled();
        Reopen(second, () => { });
        Unsettled();
        Reopen(chosen, () => { });
        var earlier = File.ReadAllBytes(RulesOf(other).Path);
        Assert.True(isMoved ? _rules.TryMove(out problem) : _rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        Assert.Equal(earlier, File.ReadAllBytes(RulesOf(other).Path));
        Assert.Equal((isMoved ? AccessRule.Allow : AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Null(_rules.Ignored);
        Assert.Equal(isMoved, id == Assert.IsType<string>(Linked().Vault));
        BothRefusals();
        Change(rules => rules.Connecting("cursor"));
        Reopen(other, () => { });
        if (isMoved)
        {
            Unsettled();
        }
        else
        {
            Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
            Assert.Null(_rules.Ignored);
            Assert.Equal(id, Linked().Vault);
        }

        void Unsettled()
        {
            var writing = new RulesWrite();
            var here = RulesOf(_vault.Path);
            _rules = new SealedAgentRules(here, () => _vault, writing, edit => Saved(_vault, edit));
            Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
            Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
            Assert.Null(Linked().Vault);
            Assert.Null(writing.KeptAccessId(here.VaultKey));
            BothRefusals();
        }

        void BothRefusals()
        {
            var rules = Read();
            Assert.Equal((AccessRule.Block, AccessRule.Block), (rules.Answers(FieldType.Url), rules.Answers(FieldType.File)));
        }
    }

    /// <summary>A temporarily unreadable peer does not hold here. Its return decides by both counts, in either read order.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Returning_rules_decide_by_the_counts_even_after_saves_while_unreadable(int changes)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a file's mode is set on Unix alone");
            return;
        }

        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Linked().Vault;
        var second = PathIn("second", "vault.kdbx");
        File.Copy(_first, second);
        using var moved = ClaimedVault.Open(second, EnvStoreTests.MasterPassword);
        var there = Over(moved, second);
        Assert.True(there.TryMove(out var problem), problem);
        Assert.True(there.TryChange(rules => rules.Saying(FieldType.Url, AccessRule.Block), out problem), problem);
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Null(Linked().Vault);
        CheckThere(holds: true);

        var path = RulesOf(second).Path;
        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
            Assert.Equal(id, Linked().Vault);
            for (var i = 0; i < changes; i++)
            {
                Change(rules => rules.Saying(FieldType.File, AccessRule.Block));
            }
        }
        finally
        {
            File.SetUnixFileMode(path, mode);
        }

        CheckThere(holds: changes < 2);
        Assert.Equal((changes > 2 ? AccessRule.Allow : AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Equal(changes > 2 ? id : null, Linked().Vault);
        if (changes <= 2)
        {
            Assert.Equal(AccessRule.Block, Read().Answers(FieldType.Url));
        }

        CheckThere(holds: changes < 2);

        void CheckThere(bool holds)
        {
            Assert.True(there.TryRead(out var rules, out var problem), problem);
            Assert.Equal(holds ? null : SealedAgentRules.MayBeCopyText, there.Ignored);
            var linked = LinkedAccess.Read(moved, VaultIdentity.Of(_directory, second), rules.Sentences);
            Assert.Equal(holds ? id : null, linked.Vault);
            if (!holds)
            {
                Assert.DoesNotContain(rules.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);
                Assert.Equal(AccessRule.Block, rules.Answers(FieldType.File));
            }
        }
    }

    /// <summary>A merge can change the rules key without changing this home's count or the files in its folder.</summary>
    [Fact]
    public void A_cached_file_must_still_be_sealed_by_the_open_vaults_key()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.Equal(SealedAgentRules.MayBeCopyText, Held().Ignored);

        var record = new EntryName(ReservedGroups.Keys, SealedAgentRules.KeyTitle);
        Assert.True(_vault.WriteRecord(record, AcafIds.Agent, SealedAgentRules.KeyField, Convert.ToBase64String(new byte[32])));
        _vault.Save();

        Assert.Equal(SealedAgentRules.MissingText, Held().Ignored);
        Assert.False(_rules.TryMove(out _));
        Assert.Equal(AccessRule.Ask, Answers().Use);
    }

    /// <summary>The count is part of the seal, even when changing only it would make the file appear newer.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Changing_the_count_breaks_the_seal_here_and_elsewhere(bool linked)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        var file = RulesOf(second).Path;
        if (linked)
        {
            var target = PathIn("linked", "rules.toml");
            File.Move(file, target);
            VaultSaveTests.Link(file, target);
        }

        var text = File.ReadAllText(file);
        Assert.Contains("[[seal]]", text, StringComparison.Ordinal);
        Assert.Contains("count = \"3\"", text, StringComparison.Ordinal);
        File.WriteAllText(file, text.Replace("count = \"3\"", "count = \"999\"", StringComparison.Ordinal));

        Assert.Equal(AccessRule.Ask, Answers().Use);
        Assert.NotNull(_rules.Ignored);
        Reopen(_first, () => { });
        Assert.Equal(AccessRule.Allow, Answers().Use);
        File.WriteAllText(file, text);
        Assert.Equal(AccessRule.Ask, Answers().Use);
    }

    /// <summary>The format 3 seal has one more field than the released readers accept.</summary>
    [Fact]
    public void An_earlier_keypaste_refuses_a_file_with_the_count()
    {
        var file = RulesOf(_first);
        var text = File.ReadAllText(file.Path);
        Assert.True(Toml.TryParse(text, out var document, out var error), error);
        var seal = Assert.Single(document.Tables, table => table.Name == "seal");

        Assert.Equal(["count", "mac"], seal.Pairs.Select(pair => pair.Key).Order(StringComparer.Ordinal));
        Assert.False(EarlierRulesFile.TryParse(document, TomlLimits.Policy, out _, out _, out _));
        File.WriteAllText(file.Path, text.Replace("format = 3", "format = 2", StringComparison.Ordinal));
        Assert.False(file.TryReadFile(out _, out var problem));
        Assert.Contains("[[seal]] holds one mac", problem, StringComparison.Ordinal);
    }

    /// <summary>A more recent copy can have changed the rules since the last backup, however many times.</summary>
    [Fact]
    public void A_backup_keeps_both_files_refusals_past_two_hundred_changes()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var second = PathIn("second", "vault.kdbx");
        File.Copy(_first, second);
        using var moved = ClaimedVault.Open(second, EnvStoreTests.MasterPassword);
        var there = Over(moved, second);
        Assert.True(there.TryMove(out var problem), problem);

        for (var i = 1; i <= 206; i++)
        {
            Assert.True(there.TryChange(rules => rules.Saying(FieldType.Note, AccessRule.Ask).Saying(FieldType.Url, AccessRule.Block), out problem), problem);
            if (i is 200 or 206)
            {
                Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
                Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
                var rules = Read();
                Assert.Equal((AccessRule.Block, AccessRule.Block), (rules.Answers(FieldType.Note), rules.Answers(FieldType.Url)));
                Assert.Null(Linked().Vault);
            }
        }
    }

    /// <summary>What the person can do at the earlier path does not depend on still having the other vault.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_backup_can_be_settled_after_the_moved_vault_was_deleted(bool isMoved)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Assert.IsType<string>(Linked().Vault);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        Change(rules => rules.Saying(FieldType.Url, AccessRule.Block));
        var elsewhere = File.ReadAllBytes(RulesOf(second).Path);
        Reopen(_first, () => File.Delete(second));

        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
        Assert.True(isMoved ? _rules.TryMove(out problem) : _rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        Reopen(_first, () => { });
        Assert.Equal(AccessRule.Block, Answers().Delete);
        Assert.Null(_rules.Ignored);
        Assert.Equal(isMoved, id == Assert.IsType<string>(Linked().Vault));
        Assert.Equal(AccessRule.Block, Read().Answers(FieldType.Url));
        Assert.Equal(elsewhere, File.ReadAllBytes(RulesOf(second).Path));
        Change(rules => rules.Connecting("cursor"));
    }

    /// <summary>Moving a restored backup to a third path must count past every path that still names that ID.</summary>
    [Fact]
    public void A_move_from_a_backup_counts_past_the_latest_rules_for_that_id()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Linked().Vault;
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        Change(rules => rules.Saying(FieldType.Url, AccessRule.Block));
        var third = PathIn("third", "vault.kdbx");
        Reopen(third, () => File.Copy(_first, third));

        Assert.True(_rules.TryMove(out problem), problem);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        Assert.Equal(id, Linked().Vault);
        Assert.Equal(AccessRule.Block, Read().Answers(FieldType.Url));
        foreach (var old in new[] { _first, second })
        {
            Reopen(old, () => { });
            Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
            Assert.Null(Linked().Vault);
        }
    }

    /// <summary>Other files in the folder cannot hide a move by coming first in the listing.</summary>
    [Fact]
    public void The_latest_rules_still_count_after_many_unrelated_files()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var paths = Enumerable.Range(0, 260).Select(index => Path.Combine(_directory, $"vault-{index}.kdbx"))
            .ToDictionary(path => RulesOf(path).Path, StringComparer.Ordinal);
        foreach (var path in paths.Keys)
        {
            File.WriteAllText(path, string.Empty);
        }

        var folder = Path.GetDirectoryName(RulesOf(_first).Path)!;
        var second = paths[Directory.EnumerateFiles(folder, "*.toml").Last(paths.ContainsKey)];
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        Reopen(_first, () => { });
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Null(Linked().Vault);
    }

    /// <summary>One Never can cover several actions. A change at one path can leave it covering fewer, with the same ID.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Settling_a_copy_keeps_every_action_refused_at_either_path(bool isMoved, bool changeBoth)
    {
        Say(AccessActions.Use | AccessActions.DeleteForever, AccessRule.Block);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        Say(AccessActions.Use, AccessRule.Allow);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());

        Reopen(_first, () => { });
        if (changeBoth)
        {
            var path = RulesOf(second).Path;
            var away = PathIn("away", "rules.toml");
            File.Move(path, away);
            Say(AccessActions.DeleteForever, AccessRule.Allow);
            Change(rules => rules);
            Assert.Equal((AccessRule.Block, AccessRule.Allow), Answers());
            File.Move(away, path);
        }

        Assert.Equal((AccessRule.Block, AccessRule.Block), Answers());
        Assert.True(isMoved ? _rules.TryMove(out problem) : _rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        Assert.Equal((AccessRule.Block, AccessRule.Block), Answers());
    }

    /// <summary>Two settings files that hold can be settled even while an unrelated file in the folder can't be opened.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_unreadable_file_cannot_prevent_settling_two_sealed_files(bool isMoved)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a file's mode is set on Unix alone");
            return;
        }

        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        Reopen(_first, () => { });
        var third = RulesOf(PathIn("third", "vault.kdbx")).Path;
        File.WriteAllText(third, string.Empty);
        File.SetUnixFileMode(third, UnixFileMode.None);

        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.True(isMoved ? _rules.TryMove(out problem) : _rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        Assert.Equal((isMoved ? AccessRule.Allow : AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Null(_rules.Ignored);
    }

    /// <summary>A move back has the same ID and outranks what was left at either path.</summary>
    [Fact]
    public void Moving_back_and_forth_six_times_never_gives_the_id_to_both_paths()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Assert.IsType<string>(Linked().Vault);
        var from = _first;
        var to = PathIn("second", "vault.kdbx");
        for (var move = 0; move < 6; move++)
        {
            var earlier = File.ReadAllBytes(RulesOf(from).Path);
            Reopen(to, () => File.Copy(from, to, overwrite: true));
            Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
            Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
            Assert.True(_rules.TryMove(out var problem), problem);
            Assert.Equal(id, Linked().Vault);
            Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
            Assert.Equal(earlier, File.ReadAllBytes(RulesOf(from).Path));
            Reopen(from, () => { });
            Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
            Assert.Null(Linked().Vault);
            (from, to) = (to, from);
        }
    }

    /// <summary>A read crossing the rename of the next file into place must still see the refusal.</summary>
    [Fact]
    public async Task Reading_at_the_first_path_during_forty_moves_never_misses_a_refusal()
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var second = PathIn("second", "vault.kdbx");
        File.Copy(_first, second);
        using var moved = ClaimedVault.Open(second, EnvStoreTests.MasterPassword);
        var there = Over(moved, second);
        var token = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(token);
        var reader = Task.Run(() =>
        {
            do
            {
                Assert.Equal(AccessRule.Block, Answers().Delete);
                started.TrySetResult();
                Thread.Yield();
            }
            while (!reading.IsCancellationRequested);
        }, token);

        try
        {
            await Task.WhenAny(started.Task, reader);
            for (var move = 0; move < 40; move++)
            {
                var destination = move % 2 == 0 ? there : _rules;
                Assert.True(destination.TryMove(out var problem), problem);
            }
        }
        finally
        {
            await reading.CancelAsync();
            await reader;
        }

        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
    }

    /// <summary>A merge can take the other copy's count and seal. The restrictions from both paths must survive.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Merging_the_moved_vault_into_the_original_keeps_the_refusals_and_a_way_out(int changes)
    {
        Say(AccessActions.Use, AccessRule.Allow);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var id = Linked().Vault;
        var second = PathIn("second", "vault.kdbx");
        File.Copy(_first, second);
        using (var moved = ClaimedVault.Open(second, EnvStoreTests.MasterPassword, new ManualClock(DateTimeOffset.UtcNow.AddHours(1))))
        {
            var there = Over(moved, second);
            Assert.True(there.TryMove(out var failure), failure);
            Assert.True(there.TryChange(rules => rules.Saying(FieldType.Url, AccessRule.Block), out failure), failure);
        }

        var path = RulesOf(second).Path;
        var away = PathIn("away", "rules.toml");
        File.Move(path, away);
        for (var i = 0; i < changes; i++)
        {
            Change(rules => rules.Saying(FieldType.File, AccessRule.Block));
        }

        File.Move(away, path);
        var copy = PathIn("merge", "vault.kdbx");
        Reopen(_first, () => File.Copy(second, copy));
        CheckRefusals();
        var merged = _vault.MergeConflictedCopy(copy, save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
        Reopen(_first, () => { });

        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        CheckRefusals();
        Assert.Equal(SealedAgentRules.MayBeCopyText, _rules.Ignored);
        StopMove(_vault, saved: false);
        Reopen(_first, () => { });
        CheckRefusals();
        Assert.False(File.Exists(RulesOf(_first).Path + ".next"));
        Assert.True(_rules.TryMove(out var problem), problem);
        Assert.Equal(id, Linked().Vault);
        Assert.Equal((AccessRule.Allow, AccessRule.Block), Answers());
        CheckRefusals();
        Reopen(second, () => { });
        Assert.Equal((AccessRule.Ask, AccessRule.Block), Answers());
        Assert.Null(Linked().Vault);
        CheckRefusals();

        void CheckRefusals()
        {
            var rules = Read();
            Assert.Equal(AccessRule.Block, rules.Answers(FieldType.Url));
            if (changes > 0)
            {
                Assert.Equal(AccessRule.Block, rules.Answers(FieldType.File));
            }
        }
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
    [Theory]
    [InlineData(true, AccessRule.Block, SealedAgentRules.NewerText)]
    [InlineData(false, AccessRule.Ask, SealedAgentRules.IgnoredText)]
    public void A_stop_part_way_through_starting_over_can_be_started_over_again(bool sealedFile, AccessRule note, string reason)
    {
        var file = RulesOf(_first);
        if (sealedFile)
        {
            var older = File.ReadAllBytes(_first);
            Change(rules => rules.Connecting("cursor"));
            Reopen(_first, () => File.WriteAllBytes(_first, older));
        }
        else
        {
            Edit(file);
        }

        var kept = File.ReadAllBytes(file.Path);
        Assert.Equal((AccessRule.Ask, note, reason), Held());
        var stops = new SealedAgentRules(file, () => _vault, new RulesWrite(), _ => throw new InvalidOperationException("stopped"));
        Assert.Throws<InvalidOperationException>(() => stops.TryStartOver(reason, out _));

        Assert.Equal((AccessRule.Ask, note, reason), Held());
        Assert.Equal(kept, File.ReadAllBytes(file.Path));
        Assert.Equal(kept, File.ReadAllBytes(Assert.Single(Directory.GetFiles(OldDirectory))));
        Assert.True(_rules.TryStartOver(reason, out var problem), problem);
        Assert.Equal((AccessRule.Ask, note, null), Held());
    }

    /// <summary>A new home identity takes only refusals from all the files this vault sealed, even an older one at another path.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("broken")]
    public void Starting_over_from_a_damaged_home_identity_keeps_every_paths_refusals(string damage)
    {
        var first = RulesOf(_first);
        var home = first.HomeId();
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        Change(rules => rules.Saying(FieldType.Note, null).Saying(FieldType.Url, AccessRule.Block));
        File.WriteAllText(first.HomeIdPath, damage);

        Assert.False(_rules.TryRead(out _, out _));
        Assert.False(_rules.TryChange(rules => rules, out _));
        Assert.True(_rules.TryStartOver(null, out problem), problem);

        Assert.NotNull(first.HomeId());
        Assert.NotEqual(home, first.HomeId());
        Assert.Contains(Directory.GetFiles(OldDirectory), path => File.ReadAllText(path) == damage);
        Reopen(second, () => { });
        Assert.Equal((AccessRule.Ask, AccessRule.Block, null), Held());
        Assert.Equal(AccessRule.Block, Read().Answers(FieldType.Url));
        Change(rules => rules.Connecting("cursor"));
    }

    /// <summary>Repairing the shared identity in one vault leaves every other vault a way to recover its own Nevers.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Starting_over_after_another_vault_repaired_the_home_keeps_this_vaults_nevers(bool pending)
    {
        var second = PathIn("second", "other.kdbx");
        var file = RulesOf(second);
        using (var other = ClaimedVault.Create(second, EnvStoreTests.MasterPassword))
        {
            Assert.True(Over(file, other).TryChange(rules => rules.Saying(FieldType.Url, AccessRule.Block).Letting(FieldType.Secret), out var why), why);
        }

        if (pending)
        {
            File.Move(file.Path, file.Path + ".next");
        }

        File.WriteAllText(file.HomeIdPath, "broken");
        Assert.True(_rules.TryStartOver(null, out var problem), problem);
        var home = file.HomeId();
        Assert.Equal(AccessRule.Block, Held().Note);
        Reopen(second, () => { });

        var original = pending ? file.Path + ".next" : file.Path;
        var before = File.ReadAllBytes(original);
        var refused = new SealedAgentRules(file, () => _vault, new RulesWrite(), _ => new AgentSave(AgentSaveOutcome.Refused, "busy"));
        Assert.False(refused.TryStartOver(Held().Ignored, out problem));
        Assert.Contains("busy", problem, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(original));
        Assert.True(_rules.TryStartOver(Held().Ignored, out problem), problem);

        Assert.Equal(home, file.HomeId());
        Assert.Equal(AccessRule.Block, Read().Answers(FieldType.Url));
        Assert.Equal((AccessRule.Ask, AccessRule.Ask, null), Held());
        Reopen(_first, () => { });
        Assert.Equal(AccessRule.Block, Held().Note);
    }

    /// <summary>A vault moved before another one replaced the home's identity isn't new: its Nevers hold at once, and the person is told and can start over from them.</summary>
    [Theory]
    [InlineData("replaced", true)]
    [InlineData("replaced", false)]
    [InlineData("missing", true)]
    [InlineData("missing", false)]
    public void A_moved_vault_keeps_its_nevers_once_the_homes_identity_was_replaced(string identity, bool isMoved)
    {
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => Bring(_first, second, isMoved));
        ReplaceIdentity(isMissing: identity == "missing");

        Assert.Equal((AccessRule.Ask, AccessRule.Block, SealedAgentRules.MissingText), Held());
        Assert.Equal(AccessRule.Block, Answers().Delete);
        Refuses(SealedAgentRules.MissingText);

        Assert.True(_rules.TryStartOver(SealedAgentRules.MissingText, out var problem), problem);
        Assert.Equal((AccessRule.Ask, AccessRule.Block, null), Held());
        Reopen(second, () => { });
        Assert.Equal(AccessRule.Block, Answers().Delete);
        Assert.Equal((AccessRule.Ask, AccessRule.Block, null), Held());
    }

    /// <summary>A vault that stayed in its place has its Nevers hold too while it waits to be started over.</summary>
    [Fact]
    public void A_vault_in_its_place_keeps_its_nevers_once_the_homes_identity_was_replaced()
    {
        ReplaceIdentity();

        Assert.Equal((AccessRule.Ask, AccessRule.Block, SealedAgentRules.IgnoredText), Held());
    }

    /// <summary>A copy made before the identity was replaced knows the original's file, which was sealed again since.</summary>
    [Fact]
    public void A_copy_keeps_the_nevers_the_original_sealed_under_the_new_identity()
    {
        var second = PathIn("second", "vault.kdbx");
        File.Copy(_first, second);
        ReplaceIdentity();
        Assert.True(_rules.TryStartOver(SealedAgentRules.IgnoredText, out var problem), problem);
        Reopen(second, () => { });

        Assert.Equal((AccessRule.Ask, AccessRule.Block, SealedAgentRules.MayBeCopyText), Held());
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);
        Assert.Equal((AccessRule.Ask, AccessRule.Block, null), Held());
    }

    /// <summary>One fault in the agents folder can take the home's identity and the moved vault's old file. What that file refused may be lost then, so the person is told.</summary>
    [Theory]
    [InlineData("cut short", "replaced")]
    [InlineData("cut short", "missing")]
    [InlineData("unreadable", "replaced")]
    [InlineData("without its seal", "replaced")]
    [InlineData("edited", "replaced")]
    [InlineData("older", "replaced")]
    [InlineData("older", "missing")]
    public void A_moved_vault_whose_old_file_is_damaged_too_is_not_taken_for_new(string file, string identity)
    {
        var path = RulesOf(_first).Path;
        var older = File.ReadAllText(path);
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => Bring(_first, second, isMoved: true));
        var text = File.ReadAllText(path);
        File.WriteAllText(path, file switch
        {
            "cut short" => text[..200],
            "unreadable" => text[..(text.Length / 2)] + "\0",
            "without its seal" => text[..text.IndexOf($"[[{AgentRulesFile.SealTable}]]", StringComparison.Ordinal)],
            "edited" => text.Replace("\"block\"", "\"ask\"", StringComparison.Ordinal),
            _ => older,
        });
        Assert.NotEqual(text, File.ReadAllText(path));
        ReplaceIdentity(isMissing: identity == "missing");

        Assert.Equal(SealedAgentRules.MissingText, Held().Ignored);
        Refuses(SealedAgentRules.MissingText);

        Assert.True(_rules.TryStartOver(SealedAgentRules.MissingText, out var problem), problem);
        Assert.Null(Held().Ignored);
        Reopen(second, () => { });
        Assert.Null(Held().Ignored);
        Change(rules => rules.Connecting("cursor"));
    }

    /// <summary>A vault another computer set rules for is new here, where no file of its own is, whatever other vaults have here.</summary>
    [Fact]
    public void A_vault_with_rules_on_another_computer_starts_at_the_defaults_here()
    {
        var elsewhere = Path.Combine(_directory, "elsewhere");
        var path = PathIn("other", "other.kdbx");
        using (var other = ClaimedVault.Create(path, EnvStoreTests.MasterPassword))
        {
            Assert.True(Over(AgentRulesFile.For(elsewhere, VaultIdentity.Of(elsewhere, path)), other).TryChange(rules => rules.Saying(FieldType.Note, AccessRule.Block), out var problem), problem);
        }

        _rules = Over(AgentRulesFile.For(elsewhere, VaultIdentity.Of(elsewhere, _first)), _vault);

        Assert.Equal((AccessRule.Ask, AccessRule.Ask, null), Held());
        Change(rules => rules.Connecting("cursor"));
    }

    /// <summary>What was refused for an earlier copy's ID still applies to the vault recovering its settings.</summary>
    [Fact]
    public void Starting_over_without_the_identity_keeps_a_never_for_an_earlier_copys_id()
    {
        Say(AccessActions.DeleteForever, AccessRule.Block);
        var second = PathIn("second", "copy.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out var problem), problem);
        Change(rules => rules with { Sentences = rules.Sentences.Shown() });
        Say(AccessActions.DeleteForever, AccessRule.Allow);
        Assert.Equal(AccessRule.Allow, Answers().Delete);
        File.WriteAllText(RulesOf(second).HomeIdPath, "broken");

        Assert.True(_rules.TryStartOver(null, out problem), problem);
        Reopen(second, () => { });

        Assert.Equal(AccessRule.Block, Answers().Delete);
    }

    /// <summary>A stopped repair of the home leaves the counted change available, even if it is the only file holding a Never.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_stopped_repair_keeps_the_only_waiting_refusal(bool counted)
    {
        var file = RulesOf(_first);
        File.Move(file.Path, file.Path + ".next");
        File.WriteAllText(file.HomeIdPath, "broken");
        var stops = new SealedAgentRules(file, () => _vault, new RulesWrite(), edit =>
        {
            if (counted)
            {
                Saved(_vault, edit);
            }

            throw new InvalidOperationException("stopped");
        });

        Assert.Throws<InvalidOperationException>(() => stops.TryStartOver(null, out _));
        Reopen(_first, () => { });
        if (!_rules.TryRead(out _, out _) || _rules.Ignored is not null)
        {
            Assert.True(_rules.TryStartOver(_rules.Ignored, out var problem), problem);
        }

        Assert.Equal((AccessRule.Ask, AccessRule.Block, null), Held());
    }

    /// <summary>If the identity was restored during the save, the repair cannot replace it.</summary>
    [Fact]
    public void An_identity_restored_during_repair_still_holds()
    {
        var file = RulesOf(_first);
        var original = File.ReadAllBytes(file.HomeIdPath);
        File.WriteAllText(file.HomeIdPath, "broken");
        var reset = new SealedAgentRules(file, () => _vault, new RulesWrite(), edit =>
        {
            File.WriteAllBytes(file.HomeIdPath, original);
            return Saved(_vault, edit);
        });

        Assert.False(reset.TryStartOver(null, out var problem));

        Assert.Contains("try again", problem, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(file.HomeIdPath));
        Assert.Equal((AccessRule.Allow, AccessRule.Block, null), Held());
    }

    /// <summary>A counted change that can't be opened refuses requests and stays put until it can be opened.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Starting_over_waits_for_a_counted_file_or_identity_that_cannot_be_opened(bool identity, bool targetMissing)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a file's mode is set on Unix alone");
            return;
        }

        var file = RulesOf(_first);
        var pending = file.Path + ".next";
        File.Move(file.Path, pending);
        var path = identity ? file.HomeIdPath : pending;
        var bytes = File.ReadAllBytes(path);
        var target = PathIn("elsewhere", "original");
        if (targetMissing)
        {
            File.Delete(path);
            File.CreateSymbolicLink(path, target);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
        }

        Assert.False(_rules.TryRead(out _, out _));
        Assert.False(_rules.TryStartOver(null, out var problem));
        Assert.Contains(path, problem, StringComparison.Ordinal);
        Assert.Contains("try again", problem, StringComparison.Ordinal);
        if (targetMissing)
        {
            File.WriteAllBytes(target, bytes);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal((AccessRule.Allow, AccessRule.Block, null), Held());
    }

    /// <summary>Damage to the only file the vault counted cannot make a request ask instead of being refused.</summary>
    [Theory]
    [InlineData("damaged change")]
    [InlineData("")]
    public void Damaged_waiting_rules_refuse_requests_and_are_kept_on_start_over(string damage)
    {
        var file = RulesOf(_first);
        var pending = file.Path + ".next";
        File.Move(file.Path, pending);
        File.WriteAllText(pending, damage);

        Assert.False(_rules.TryRead(out _, out var problem));
        Assert.Contains(pending, problem, StringComparison.Ordinal);
        Assert.True(_rules.TryStartOver(null, out problem), problem);
        Assert.False(File.Exists(pending));
        Assert.Equal(damage, File.ReadAllText(Assert.Single(Directory.GetFiles(OldDirectory))));
        Assert.Null(Held().Ignored);
    }

    /// <summary>Until the new rules are saved, a reader in the same unlock still refuses requests.</summary>
    [Fact]
    public void A_damaged_change_still_refuses_while_starting_over()
    {
        var file = RulesOf(_first);
        File.Delete(file.Path);
        File.WriteAllText(file.Path + ".next", "damaged change");
        var writing = new RulesWrite();
        var reader = new SealedAgentRules(file, () => _vault, writing, edit => Saved(_vault, edit));
        var reset = new SealedAgentRules(file, () => _vault, writing, edit =>
        {
            Assert.False(reader.TryRead(out _, out _));
            return Saved(_vault, edit);
        });

        Assert.True(reset.TryStartOver(null, out var problem), problem);
        Assert.True(reader.TryRead(out _, out problem), problem);
    }

    /// <summary>If the counted change is damaged, the last main file can still vouch for a Never.</summary>
    [Fact]
    public void Starting_over_from_a_damaged_change_keeps_the_last_files_never()
    {
        var file = RulesOf(_first);
        var previous = File.ReadAllBytes(file.Path);
        Change(rules => rules.Connecting("cursor"));
        File.WriteAllText(file.Path + ".next", "damaged change");
        File.WriteAllBytes(file.Path, previous);

        Assert.False(_rules.TryRead(out _, out _));
        Assert.True(_rules.TryStartOver(null, out var problem), problem);

        Assert.Equal((AccessRule.Ask, AccessRule.Block, null), Held());
        var copies = Directory.GetFiles(OldDirectory);
        Assert.Contains(copies, path => File.ReadAllBytes(path).SequenceEqual(previous));
        Assert.Contains(copies, path => File.ReadAllText(path) == "damaged change");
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

    /// <summary>A move back takes the stricter field type from either file, so a Never on that type still refuses the value.</summary>
    [Fact]
    public void Moving_back_keeps_the_type_that_makes_a_never_hold()
    {
        var item = new string('f', 32);
        Say(AccessActions.Use, AccessRule.Allow);
        Change(rules => rules.Confirming(new ConfirmedType(item, "memo", FieldType.Text)).Confirming(new ConfirmedType(item, "key", FieldType.PrivateKey)));
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        Assert.True(_rules.TryMove(out var problem), problem);
        Change(rules => rules.Confirming(new ConfirmedType(item, "memo", FieldType.Note)).Confirming(new ConfirmedType(item, "key", FieldType.Text)));
        Reopen(_first, () => { });
        Assert.Equal(AccessRule.Block, Memo());

        Assert.True(_rules.TryMove(out problem), problem);
        Reopen(_first, () => { });

        Assert.Equal(AccessRule.Block, Memo());
        Assert.Equal(FieldType.PrivateKey, Read().ConfirmedFor(item, "key"));
        Assert.Equal(AccessRule.Allow, Answers().Use);

        AccessRule Memo()
        {
            var rules = Read();
            return rules.Answers(rules.ConfirmedFor(item, "memo") ?? FieldType.Text, _agent);
        }
    }

    /// <summary>A full file treats only an unrecorded field as a Secret, including after a move.</summary>
    [Fact]
    public void Moving_a_full_file_keeps_an_explicitly_confirmed_type()
    {
        var item = new string('d', 32);
        Change(rules => rules.WithRecordsFull().Confirming(new ConfirmedType(item, "label", FieldType.Text)));
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));

        Assert.True(_rules.TryMove(out var problem), problem);

        Assert.Equal(FieldType.Text, Read().ConfirmedFor(item, "label"));
        Assert.Equal(FieldType.Secret, Read().ConfirmedFor(item, "unseen"));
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

    /// <summary>As starting over in another vault does once agents.id is damaged, or as losing the file does.</summary>
    private void ReplaceIdentity(bool isMissing = false)
    {
        var path = PathIn("other", "other.kdbx");
        File.Delete(RulesOf(_first).HomeIdPath);
        if (!isMissing)
        {
            using var other = ClaimedVault.Create(path, EnvStoreTests.MasterPassword);
            Assert.True(Over(other, path).TryChange(rules => rules.Connecting("cursor"), out var problem), problem);
        }
    }

    private void StopMove(Vault vault, bool saved, Action? beforeSave = null)
    {
        var earlier = RulesOf(_first);
        var kept = File.ReadAllBytes(earlier.Path);
        var rules = new SealedAgentRules(RulesOf(vault.Path), () => vault, new RulesWrite(), edit =>
        {
            Assert.Equal(kept, File.ReadAllBytes(earlier.Path));
            beforeSave?.Invoke();
            if (saved)
            {
                Saved(vault, edit);
            }

            throw new InvalidOperationException("stopped");
        });
        Assert.Throws<InvalidOperationException>(() => rules.TryMove(out _));
    }

    private AgentRules Read()
    {
        Assert.True(_rules.TryRead(out var held, out var problem), problem);
        return held;
    }

    private LinkedAccess Linked() => LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, _vault.Path), Read().Sentences);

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
