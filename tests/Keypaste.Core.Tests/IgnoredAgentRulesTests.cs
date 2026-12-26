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
        Change(rules => rules.WithRun(_agent, run: true).Allowing(FieldType.Secret).Ruling(FieldType.Note, AccessRule.Block));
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

        Assert.Equal((false, AccessRule.Ask, AccessRule.Block, SealedAgentRules.MayBeCopyText), Held());
        Refuses(SealedAgentRules.MayBeCopyText);
        Assert.False(File.Exists(RulesOf(second).Path));

        if (isMoved)
        {
            Reopen(_first, () => File.Move(second, _first));
            Assert.Equal((true, AccessRule.Allow, AccessRule.Block, null), Held());
            Reopen(second, () => File.Move(_first, second));
        }

        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out var problem), problem);
        Assert.Equal((false, AccessRule.Ask, AccessRule.Block, null), Held());
        Assert.Equal(kept, File.ReadAllText(RulesOf(_first).Path));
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

    /// <summary>
    /// While the rules can't be followed, a type an agent gets unasked by default is asked about, and once they start over it is back at its
    /// default; a block over every type stays over all of them.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_type_given_by_default_is_asked_about_while_the_rules_are_ignored(bool blocksEvery)
    {
        if (blocksEvery)
        {
            Change(rules => rules.Setting(new TypeRule(Type: null, Agent: null, ThisVault: false, Project: null, AccessRule.Block), AccessRule.Block, confirmed: true));
        }

        Assert.Equal(blocksEvery ? AccessRule.Block : AccessRule.Allow, Url());
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));

        Assert.Equal(blocksEvery ? AccessRule.Block : AccessRule.Ask, Url());

        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out var problem), problem);
        Assert.Equal(blocksEvery ? AccessRule.Block : AccessRule.Allow, Url());

        AccessRule Url()
        {
            Assert.True(_rules.TryRead(out var held, out var why), why);
            return held.ForTarget(new RuledType(FieldType.Url)).Rule;
        }
    }

    /// <summary>While the rules can't be followed, a value marked "not secret" is asked about as every other is, and a block on its type holds.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_value_marked_not_secret_is_asked_about_while_the_rules_are_ignored(bool blocksText)
    {
        if (blocksText)
        {
            Change(rules => rules.Ruling(FieldType.Text, AccessRule.Block));
        }

        Assert.Equal(blocksText ? AccessRule.Block : AccessRule.Allow, Port());
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));

        Assert.Equal(blocksText ? AccessRule.Block : AccessRule.Ask, Port());

        AccessRule Port()
        {
            Assert.True(_rules.TryRead(out var held, out var why), why);
            return held.DecideHeld(_agent, "00112233445566778899aabbccddeeff", "PORT", FieldType.Text, []).ForNotSecret().Rule;
        }
    }

    /// <summary>With several files that fit, what each of them blocks holds, and nothing either allows.</summary>
    [Fact]
    public void Several_files_that_fit_each_keep_their_blocks()
    {
        var older = File.ReadAllBytes(_first);
        File.Copy(RulesOf(_first).Path, RulesOf(PathIn("third", "vault.kdbx")).Path);
        Change(rules => rules.Ruling(FieldType.Note, AccessRule.Ask).Ruling(FieldType.Url, AccessRule.Block).WithRun("cursor", run: false));
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.WriteAllBytes(second, older));

        Assert.Equal((false, AccessRule.Ask, AccessRule.Block, SealedAgentRules.MayBeCopyText), Held());
        Assert.True(_rules.TryRead(out var held, out var problem), problem);
        Assert.Equal((AccessRule.Block, false), (held.ForTarget(new RuledType(FieldType.Url)).Rule, held.RunFor("cursor")));
    }

    /// <summary>A file another program put where a moved vault's rules were, unsealed or edited, decides nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_another_program_put_there_is_never_taken(bool keepsTheSeal)
    {
        var file = RulesOf(_first);
        Assert.True(file.TryReadFile(out var read, out var problem), problem);
        Assert.True(file.TryWrite(read.Rules.Allowing(FieldType.Note), keepsTheSeal ? read.Seal : null, out problem), problem);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Move(_first, second));

        Assert.Equal((false, AccessRule.Ask, AccessRule.Ask, SealedAgentRules.MissingText), Held());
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
                Change(rules => rules.WithRun("cursor", run: true));
                Change(rules => rules.WithRun("gemini-cli", run: true));
                Reopen(_first, () => File.WriteAllBytes(_first, older));
                break;
        }

        var before = File.Exists(file.Path) ? File.ReadAllText(file.Path) : null;
        var vault = File.ReadAllBytes(_first);
        Assert.Equal((false, AccessRule.Ask, how == "older vault" ? AccessRule.Block : AccessRule.Ask, reason), Held());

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

        Assert.Equal((false, AccessRule.Ask, AccessRule.Ask, null), Held());
        Assert.Equal(edited, File.ReadAllText(Assert.Single(Directory.GetFiles(OldDirectory))));
        Change(rules => rules.WithRun(_agent, run: true));
        Assert.True(Held().Runs);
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
            Change(rules => rules.WithRun($"agent-{time}", run: true));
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

        var refused = new SealedAgentRules(file, () => _vault, keepsTheOld ? _ => new AgentSave(AgentSaveOutcome.Refused, "the vault is busy") : edit => Saved(_vault, edit));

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
        Assert.Equal((false, AccessRule.Ask, AccessRule.Ask, null), Held());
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

        Assert.Equal((true, AccessRule.Allow, AccessRule.Block, null), Held());
    }

    /// <summary>What the first vault's rules block for one agent holds in a second one before and after it starts its own.</summary>
    [Fact]
    public void One_agents_block_holds_in_a_second_vault_that_starts_its_own()
    {
        Change(rules => rules.Ruling(FieldType.Url, AccessRule.Block, _agent).WithRun("cursor", run: false));
        var copy = PathIn("second", "vault.kdbx");
        Reopen(copy, () => File.Copy(_first, copy));
        Assert.True(_rules.TryRead(out var before, out var problem), problem);
        Assert.Equal(AccessRule.Block, before.ForTarget(new RuledType(FieldType.Url), _agent).Rule);

        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);

        Assert.True(_rules.TryRead(out var after, out problem), $"after starting over: {problem}");
        Assert.Equal(AccessRule.Block, after.ForTarget(new RuledType(FieldType.Url), _agent).Rule);
    }

    /// <summary>An agent whose run is off stays off in a second vault that starts its own.</summary>
    [Fact]
    public void One_agents_run_off_holds_in_a_second_vault_that_starts_its_own()
    {
        Change(rules => rules.WithRun("cursor", run: false));
        var copy = PathIn("second", "vault.kdbx");
        Reopen(copy, () => File.Copy(_first, copy));
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out var problem), problem);
        Change(rules => rules with { EveryAgentRuns = true });
        Assert.True(_rules.TryRead(out var after, out problem), problem);
        Assert.False(after.Runs("cursor"));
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

        Assert.Equal((false, AccessRule.Ask, AccessRule.Block, SealedAgentRules.MayBeCopyText), inCopy);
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
        Change(rules => rules.WithRun("cursor", run: true));
        var copy = PathIn("second", "vault.kdbx");
        Reopen(copy, () => File.WriteAllBytes(copy, older));

        var held = Held();

        Assert.Equal((false, AccessRule.Ask, AccessRule.Block), (held.Runs, held.Secret, held.Note));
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
        Assert.Equal((false, AccessRule.Ask, note, SealedAgentRules.UncountedText), Held());
        Refuses(SealedAgentRules.UncountedText);

        Assert.True(_rules.TryStartOver(SealedAgentRules.UncountedText, out var problem), problem);
        Assert.Equal((note, null), (Held().Note, Held().Ignored));
        Change(rules => rules.WithRun("cursor", run: true));

        File.WriteAllText(file.Path, earlier);
        Assert.Equal((false, SealedAgentRules.IgnoredText), (Held().Runs, Held().Ignored));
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

        Assert.Equal((false, AccessRule.Ask, AccessRule.Block, null), Held());
        Assert.Single(Directory.GetFiles(OldDirectory));
    }

    /// <summary>A stop between keeping the old file and saving the new rules leaves nothing allowed and lets the person start over again.</summary>
    [Fact]
    public void A_stop_part_way_through_starting_over_can_be_started_over_again()
    {
        var file = RulesOf(_first);
        Edit(file);
        var stops = new SealedAgentRules(file, () => _vault, _ => throw new InvalidOperationException("stopped"));
        Assert.Throws<InvalidOperationException>(() => stops.TryStartOver(SealedAgentRules.IgnoredText, out _));

        var held = Held();
        Assert.Equal((false, AccessRule.Ask, SealedAgentRules.MissingText), (held.Runs, held.Secret, held.Ignored));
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

        Assert.Equal((false, AccessRule.Ask, AccessRule.Block), (Held().Runs, Held().Secret, Held().Note));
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
            return held.Decide(_agent, item, RequestSubject.OfField("PEM"), FieldType.Text, []).Rule;
        }
    }

    /// <summary>Where files record different types for one field, the strictest holds, and of two as strict the one that is blocked; a type looser than a Secret is not kept.</summary>
    [Fact]
    public void Types_recorded_at_other_paths_hold_as_the_strictest()
    {
        var item = new string('b', 32);
        AgentRules Recording(params (string Field, FieldType Type)[] types) =>
            types.Aggregate(AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Block), (rules, each) => rules.Confirming(new ConfirmedType(item, each.Field, each.Type)));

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
        Change(rules => rules.Remembering(new RememberedAnswer(_agent, id, "Region", AccessRule.Block), confirmed: true));
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Copy(_first, second));
        var first = RulesOf(_first).Path;
        File.SetUnixFileMode(first, UnixFileMode.None);
        _vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit("Region", "Zone")] });
        Assert.False(_rules.TryStartOver(Held().Ignored, out _));

        File.SetUnixFileMode(first, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.True(_rules.TryStartOver(Held().Ignored, out var problem), problem);

        Assert.True(_rules.TryRead(out var held, out problem), problem);
        Assert.Equal(AccessRule.Block, held.Decide(_agent, id, "Zone", FieldType.Text, []).Rule);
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
        _rules = new SealedAgentRules(RulesOf(second), () => _vault, edit => Saved(_vault, edit), shared);

        Assert.Equal((false, AccessRule.Ask, AccessRule.Block), (Held().Runs, Held().Secret, Held().Note));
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
        Assert.True(file.TryWrite(read.Rules.Allowing(FieldType.Note), read.Seal, out problem), problem);
    }

    private static SealedAgentRules Over(AgentRulesFile file, Vault vault) => new(file, () => vault, edit => Saved(vault, edit));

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
        Assert.False(_rules.TryChange(rules => rules.WithRun("cursor", run: true), out var problem));
        Assert.Contains(reason, problem, StringComparison.Ordinal);
        Assert.Contains(_wayOut, problem, StringComparison.Ordinal);
    }

    private (bool Runs, AccessRule Secret, AccessRule Note, string? Ignored) Held()
    {
        Assert.True(_rules.TryRead(out var held, out var problem), problem);
        return (held.Runs(_agent), held.ForTarget(new RuledType(FieldType.Secret)).Rule, held.ForTarget(new RuledType(FieldType.Note)).Rule, _rules.Ignored);
    }
}
