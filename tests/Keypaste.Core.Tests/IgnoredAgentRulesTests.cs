using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A moved vault keeps its agent rules, one that may be a copy keeps only what they block, and rules keypaste isn't using change only once
/// the person starts them over, with the old file kept.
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

    /// <summary>A vault moved to another path takes its rules along, and they change there as before.</summary>
    [Fact]
    public void A_moved_vault_keeps_its_rules()
    {
        Remember(_first);
        var kept = File.ReadAllText(RulesOf(_first).Path);
        var second = PathIn("second", "renamed.kdbx");
        Reopen(second, () => File.Move(_first, second));

        Assert.Equal((true, AccessRule.Allow, AccessRule.Block, null), Held());
        Assert.False(File.Exists(RulesOf(_first).Path));
        Assert.Equal(kept, File.ReadAllText(RulesOf(second).Path));

        Change(rules => rules.WithRun("cursor", run: true));
        Assert.Equal((true, AccessRule.Allow, AccessRule.Block, null), Held());
    }

    /// <summary>
    /// A vault whose rules are another path's follows only what they block unless that path is certainly empty: not while its file is there,
    /// its folder is not, as with a drive that isn't connected, the folder is there with nothing in it, as such a drive can leave it, or
    /// this computer doesn't know which path it was.
    /// </summary>
    [Theory]
    [InlineData("original there")]
    [InlineData("folder gone")]
    [InlineData("folder empty")]
    [InlineData("path not known")]
    public void A_vault_that_may_be_a_copy_keeps_only_what_the_rules_block(string original)
    {
        if (original != "path not known")
        {
            Remember(_first);
        }

        var kept = File.ReadAllText(RulesOf(_first).Path);
        var copy = PathIn("second", "vault.kdbx");
        Reopen(copy, () =>
        {
            File.Copy(_first, copy);

            if (original == "path not known")
            {
                File.Delete(_first);
            }
            else if (original != "original there")
            {
                Directory.Delete(Path.GetDirectoryName(_first)!, recursive: true);
            }

            if (original == "folder empty")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_first)!);
            }
        });

        Assert.Equal((false, AccessRule.Ask, AccessRule.Block, SealedAgentRules.MayBeCopyText), Held());
        Refuses(SealedAgentRules.MayBeCopyText);
        Assert.False(File.Exists(RulesOf(copy).Path));

        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out var problem), problem);
        Assert.Equal((false, AccessRule.Ask, AccessRule.Block, null), Held());
        Assert.Equal(kept, File.ReadAllText(RulesOf(_first).Path));
    }

    /// <summary>With two files that fit, neither is chosen, even for a vault that certainly moved.</summary>
    [Fact]
    public void Two_files_that_fit_are_neither_chosen()
    {
        Remember(_first);
        File.Copy(RulesOf(_first).Path, RulesOf(PathIn("third", "vault.kdbx")).Path);
        var second = PathIn("second", "vault.kdbx");
        Reopen(second, () => File.Move(_first, second));

        Assert.Equal((false, AccessRule.Ask, AccessRule.Ask, SealedAgentRules.MissingText), Held());
        Refuses(SealedAgentRules.MissingText);
        Assert.False(File.Exists(RulesOf(second).Path));
    }

    /// <summary>A file another program put where a moved vault's rules were, unsealed or edited, is never taken.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_another_program_put_there_is_never_taken(bool keepsTheSeal)
    {
        Remember(_first);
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
        Assert.Equal(reason, Held().Ignored);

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

    /// <summary>A terminal with no app never writes over sealed rules, which would end them all.</summary>
    [Fact]
    public void Sealed_rules_are_never_written_over_unsealed()
    {
        var file = RulesOf(_first);
        var before = File.ReadAllText(file.Path);

        Assert.False(file.TryChangeUnsealed(rules => rules.WithRun(_agent, run: false), out var problem));

        Assert.Contains("unlock the vault", problem, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(file.Path));
        Assert.True(Held().Runs);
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

    private void Remember(string path) =>
        Assert.True(RecentVaults.Save(KeypasteHome.RecentPath(_directory), RecentVaults.Remember([], path, DateTimeOffset.UnixEpoch)));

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
