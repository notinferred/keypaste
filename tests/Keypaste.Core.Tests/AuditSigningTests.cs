using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Check signatures and the last verified checkpoint because someone who can edit the log can also recompute its chain.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AuditSigningTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-signing-tests-").FullName;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");

    public AuditSigningTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        Assert.True(AuditCheckpoint.WriteNewKey(_vault));
        _vault.Save();
        _log = new OwnerLog(_directory);
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private VaultIdentity Identity => VaultIdentity.Of(_directory, VaultPath);

    public void Dispose()
    {
        _lifetime.Dispose();
        _log.Dispose();
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>A proposed ID, even one the person tried to save, names no line until the rules keep it.</summary>
    [Fact]
    public async Task Only_lines_after_the_rules_are_kept_gain_the_vault_id()
    {
        var file = AgentRulesFile.For(_directory, Identity);
        var rules = new SealedAgentRules(file, () => _vault, _lifetime.RulesWrite, edit => OwnersWrite.To(_vault, edit));
        Assert.True(rules.TryRead(out var defaults, out var problem), problem);
        var proposed = LinkedAccess.Read(_vault, Identity, defaults.Sentences);
        Assert.Equal(_vault.NewAccessId, proposed.Vault);
        var before = File.ReadAllBytes(VaultPath);
        var signing = Signing();
        await signing.Checked;
        Append(signing, 1);
        Assert.False(File.Exists(file.Path));
        Assert.False(File.Exists(file.HomeIdPath));
        Assert.Equal(before, File.ReadAllBytes(VaultPath));

        Assert.True(rules.TryChange(held => held, out problem), problem);
        var refused = new SealedAgentRules(file, () => _vault, _lifetime.RulesWrite, edit => OwnersWrite.To(_vault, saving =>
        {
            var applied = edit(saving);
            Assert.True(file.TryReadNext(out var pending));
            Assert.Equal(proposed.Vault, Assert.Single(pending.Rules.Sentences.Vaults).Id);
            Assert.True(rules.TryRead(out _, out var failure), failure);
            Assert.Null(_lifetime.RulesWrite.KeptAccessId(Identity.Key));
            return applied;
        }, new AgentSave(AgentSaveOutcome.Failed, "not saved")));
        Assert.False(refused.TryChange(Keep, out _));
        Append(signing, 1);
        var earlier = _log.Text();
        Assert.DoesNotContain("vault_id", earlier, StringComparison.Ordinal);

        Assert.True(rules.TryChange(Keep, out problem), problem);
        Append(signing, 1);
        signing.Seal();
        Assert.StartsWith(earlier, _log.Text(), StringComparison.Ordinal);
        Assert.All(_log.Lines().TakeLast(2), line =>
        {
            Assert.Equal(Identity.Key, line.GetProperty("vault").GetString());
            Assert.Equal(proposed.Vault, line.GetProperty("vault_id").GetString());
        });
        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()], AuditAnchor.Read(_vault, _directory));
        Assert.Equal((AuditChainVerdict.Intact, AuditAnchorCheck.Holds, 5), (report.Verdict, report.AnchorCheck, report.SignedRecords));

        var edited = Lines();
        edited[^2] = edited[^2].Replace(_vault.NewAccessId, AccessStatement.NewId(), StringComparison.Ordinal);
        Rewrite(Rechained(edited));
        var changed = AuditChainVerifier.Verify(_log.Path, checkpoints: Key());
        Assert.Equal(AuditChainVerdict.Broken, changed.Verdict);
        Assert.Contains(changed.Findings, finding => finding.Line == 4 && finding.Fault == AuditChainFault.Forged);

        AgentRules Keep(AgentRules held) => held with { Sentences = proposed.Sentences };
    }

    /// <summary>A line between a change to the local rules file and the next read cannot name the vault by the old ID.</summary>
    [Fact]
    public async Task A_line_checks_the_local_rules_file_before_using_the_id()
    {
        var file = AgentRulesFile.For(_directory, Identity);
        var rules = new SealedAgentRules(file, () => _vault, _lifetime.RulesWrite, edit => OwnersWrite.To(_vault, edit));
        Assert.True(rules.TryChange(held => held with { Sentences = LinkedAccess.Read(_vault, Identity, held.Sentences).Sentences }, out var problem), problem);
        var kept = File.ReadAllBytes(file.Path);
        var signing = Signing();
        await signing.Checked;
        File.WriteAllText(file.Path, "[unfinished");
        Append(signing, 1);
        Assert.False(_log.Lines().Last().TryGetProperty("vault_id", out _));
        Assert.Equal(_vault.NewAccessId, _lifetime.RulesWrite.KeptAccessId(Identity.Key));

        File.WriteAllBytes(file.Path, kept);
        Assert.True(rules.TryRead(out _, out problem), problem);
        Append(signing, 1);
        signing.Seal();
        Assert.All(_log.Lines().TakeLast(2), line => Assert.Equal(_vault.NewAccessId, line.GetProperty("vault_id").GetString()));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(_log.Path, checkpoints: Key()).Verdict);
    }

    /// <summary>Two homes keep independent IDs for the same file. A command in each reads only its home's, even after reopening.</summary>
    [Fact]
    public void A_command_names_the_vault_by_the_id_its_own_home_kept()
    {
        var other = Directory.CreateDirectory(Path.Combine(_directory, "other")).FullName;
        var first = Keep(_vault, _directory);
        using var second = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        var there = Keep(second, other);
        Assert.NotEqual(first, there);
        using var again = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        using var log = new OwnerLog(other);
        var here = new RulesWrite();
        var away = new RulesWrite();
        FieldRelease.ReadRecordedTypes(again, _directory, Identity, here);
        FieldRelease.ReadRecordedTypes(again, other, VaultIdentity.Of(other, VaultPath), away);
        Assert.Null(away.KeptAccessId(Identity.Key));
        Assert.Null(here.KeptAccessId(VaultIdentity.Of(other, VaultPath).Key));
        Write(_directory, _log, here, first);
        Write(other, log, away, there);

        string Keep(Vault vault, string home)
        {
            var identity = VaultIdentity.Of(home, VaultPath);
            var writing = new RulesWrite();
            var rules = new SealedAgentRules(AgentRulesFile.For(home, identity), () => vault, writing, edit => OwnersWrite.To(vault, edit));
            Assert.True(rules.TryChange(held => held with { Sentences = LinkedAccess.Read(vault, identity, held.Sentences).Sentences }, out var problem), problem);
            return Assert.IsType<string>(writing.KeptAccessId(identity.Key));
        }

        void Write(string home, OwnerLog owner, RulesWrite writing, string expected)
        {
            var identity = VaultIdentity.Of(home, VaultPath);
            using var signing = VaultAuditSigning.WhileOpen(owner.Path, again, identity, writing);
            Assert.True(owner.Log.TryAppend(Request(0) with { Vault = identity.Key }, out var failure), failure);
            var line = Assert.Single(owner.Lines());
            Assert.Equal(identity.Key, line.GetProperty("vault").GetString());
            Assert.Equal(expected, line.GetProperty("vault_id").GetString());
            var key = Assert.IsType<AuditCheckpointKey>(AuditCheckpointKey.Read(again, identity));
            Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(owner.Path, checkpoints: key).Verdict);
        }
    }

    [Fact]
    public void Each_line_about_the_unlocked_vault_carries_its_own_signature()
    {
        var signing = Signing();

        Append(signing, 3);

        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()]);
        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(4, report.SignedRecords);
        Assert.Contains($"\"tool\":\"{AuditLineSignature.UnlockedTool}\"", Lines()[0], StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"keypaste\"", Lines()[0], StringComparison.Ordinal);
        Assert.Equal(0, report.UnsignedRecords);
        Assert.All(Lines(), line => Assert.Equal(AuditLineSigning.Signed, AuditLineSignature.Read(Encoding.UTF8.GetBytes(line), out _, out _, out _)));
    }

    [Fact]
    public void A_line_written_while_locked_says_it_is_unsigned_and_verifies_as_unsigned()
    {
        var signing = Signing();
        Append(signing, 1);
        signing.Seal();

        Assert.True(_log.Log.TryAppend(Request(1) with { Vault = Identity.Key }, out var error), error);
        Assert.True(_log.Log.TryAppend(Request(2), out error), error);

        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()]);
        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(3, report.SignedRecords);
        Assert.Equal(new HashSet<int> { 4, 5 }, report.UnsignedLines);
        Assert.Contains($"\"tool\":\"{AuditLineSignature.LockedTool}\"", Lines()[2], StringComparison.Ordinal);
        Assert.Contains("\"sig\":\"unsigned\"", Lines()[3], StringComparison.Ordinal);
    }

    /// <summary>A same-user attacker without the vault rehashes and relinks every line; each change still fails at the line it made.</summary>
    [Theory]
    [InlineData("edited")]
    [InlineData("inserted")]
    [InlineData("removed")]
    [InlineData("reordered")]
    public void A_changed_line_fails_at_its_place_even_with_the_chain_recomputed(string change)
    {
        Append(Signing(), 5);
        var lines = Lines().ToList();

        switch (change)
        {
            case "edited":
                lines[2] = lines[2].Replace("\"reason\":\"record 1\"", "\"reason\":\"record X\"", StringComparison.Ordinal);
                break;
            case "inserted":
                lines.Insert(2, lines[0]);
                break;
            case "removed":
                lines.RemoveAt(2);
                break;
            default:
                (lines[2], lines[3]) = (lines[3], lines[2]);
                break;
        }

        Rewrite(Rechained(lines));

        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()]);

        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(_log.Path).Verdict);
        Assert.Equal(AuditChainVerdict.Broken, report.Verdict);
        Assert.Equal(3, report.Findings.First(f => f.IsBreak).Line);
        Assert.Equal(AuditChainFault.Forged, report.Findings.First(f => f.IsBreak).Fault);
    }

    [Fact]
    public void Another_key_for_the_same_vault_does_not_verify()
    {
        Append(Signing(), 2);

        var report = AuditChainVerifier.Verify(_log.Path, null, [new AuditCheckpointKey(RandomNumberGenerator.GetBytes(32), Identity.Key)]);

        Assert.Equal(AuditChainVerdict.Broken, report.Verdict);
        Assert.Equal(3, report.Findings.Count(f => f.Fault == AuditChainFault.Forged));
    }

    /// <summary>A log keypaste 1.0.0 wrote, with checkpoints only, still verifies, and a rewrite before its checkpoint still fails there.</summary>
    [Fact]
    public void A_released_log_with_checkpoints_still_verifies()
    {
        _log.Dispose();
        ReleasedAuditLog.Append(_log.Path, Request(0), Request(1), Request(2));
        ReleasedAuditLog.Checkpoint(_log.Path, Key());
        ReleasedAuditLog.Append(_log.Path, Request(3));

        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()]);

        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(1, report.SignedCheckpoints);
        Assert.Equal(new HashSet<int> { 5 }, report.UnsignedLines);

        var lines = Lines();
        lines[1] = lines[1].Replace("\"reason\":\"record 1\"", "\"reason\":\"record X\"", StringComparison.Ordinal);
        Rewrite(Rechained(lines));

        var rewritten = AuditChainVerifier.Verify(_log.Path, null, [Key()]);
        Assert.Equal(AuditChainVerdict.Broken, rewritten.Verdict);
        Assert.Equal(4, Assert.Single(rewritten.Findings, f => f.Fault == AuditChainFault.Forged).Line);
    }

    [Fact]
    public async Task Two_vaults_writing_one_log_each_verify_their_own_lines_and_their_own_anchor()
    {
        var otherPath = Path.Combine(_directory, "other.kdbx");
        var otherIdentity = VaultIdentity.Of(_directory, otherPath);
        using var other = ClaimedVault.Create(otherPath, EnvStoreTests.MasterPassword);
        Assert.True(AuditCheckpoint.WriteNewKey(other));
        other.Save();
        var mine = Signing();
        using var otherLifetime = new SessionLifetime("session-two");
        var theirs = new AuditSigning(() => _log.Log, () => other, otherIdentity, _log.Path, otherLifetime);
        theirs.Start();
        await Task.WhenAll(mine.Checked, theirs.Checked);

        Append(mine, 2);
        _vault.Save();
        Assert.True(Assert.IsType<AuditLog>(theirs.Watched()).TryAppend(Request(9) with { Vault = otherIdentity.Key }, out var error), error);
        other.Save();
        Append(mine, 1);

        var myKey = Key();
        var theirKey = Assert.IsType<AuditCheckpointKey>(AuditCheckpointKey.Read(other, otherIdentity));
        var mineOnly = AuditChainVerifier.Verify(_log.Path, null, [myKey], AuditAnchor.Read(_vault, _directory));
        var theirsOnly = AuditChainVerifier.Verify(_log.Path, null, [theirKey], AuditAnchor.Read(other, _directory));

        Assert.Equal(AuditChainVerdict.Intact, mineOnly.Verdict);
        Assert.Equal((4, 2), (mineOnly.SignedRecords!.Value, mineOnly.OtherVaultRecords));
        Assert.Equal(AuditAnchorCheck.Holds, mineOnly.AnchorCheck);
        Assert.Equal(AuditChainVerdict.Intact, theirsOnly.Verdict);
        Assert.Equal((2, 4), (theirsOnly.SignedRecords!.Value, theirsOnly.OtherVaultRecords));
        Assert.Equal(AuditAnchorCheck.Holds, theirsOnly.AnchorCheck);
        theirs.Seal();
    }

    [Fact]
    public void A_line_that_cannot_be_signed_is_refused_as_an_unwritable_line_is()
    {
        Append(Signing(), 1);
        var before = _log.Text();
        using var broken = AuditSigners.Register(_log.Path, Identity.Key, () => throw new ObjectDisposedException("the session"));

        var written = _log.Log.TryAppend(Request(1) with { Vault = Identity.Key }, out var error);

        Assert.False(written);
        Assert.Contains("could not be signed", error, StringComparison.Ordinal);
        Assert.Equal(before, _log.Text());
    }

    /// <summary>The log can find the writer just before lock and ask it for a key just after.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_line_caught_by_lock_can_still_be_written_when_the_vault_never_had_a_key(bool hasKey)
    {
        var path = Path.Combine(_directory, "locking.kdbx");
        var identity = VaultIdentity.Of(_directory, path);
        using var vault = ClaimedVault.Create(path, EnvStoreTests.MasterPassword);
        if (hasKey)
        {
            Assert.True(AuditCheckpoint.WriteNewKey(vault));
        }

        vault.Save();
        var signing = new AuditSigning(() => _log.Log, () => vault, identity, _log.Path, _lifetime);
        signing.Start();
        await signing.Checked;
        var writer = Assert.IsType<AuditSigners.Registration>(AuditSigners.For(_log.Path, identity.Key));
        signing.Seal();

        using var caught = AuditSigners.Register(_log.Path, identity.Key, writer.Key);
        var written = _log.Log.TryAppend(Request(1) with { Vault = identity.Key }, out var error);
        if (hasKey)
        {
            Assert.False(written);
            Assert.Contains("could not be signed", error, StringComparison.Ordinal);
        }
        else
        {
            Assert.True(written, error);
            Assert.Equal("unsigned", Assert.Single(_log.Lines()).GetProperty("sig").GetString());
        }
    }

    [Fact]
    public async Task A_vault_without_a_key_is_never_saved_for_one_its_lines_say_unsigned_and_its_next_save_writes_the_key_and_anchor()
    {
        var path = Path.Combine(_directory, "fresh.kdbx");
        var identity = VaultIdentity.Of(_directory, path);
        using var fresh = ClaimedVault.Create(path, EnvStoreTests.MasterPassword);
        fresh.Save();
        var written = File.ReadAllBytes(path);
        var signing = new AuditSigning(() => _log.Log, () => fresh, identity, _log.Path, _lifetime);
        signing.Start();
        await signing.Checked;

        Append(signing, 2, identity);

        Assert.Equal(written, File.ReadAllBytes(path));
        Assert.All(Lines(), line => Assert.Contains("\"sig\":\"unsigned\"", line, StringComparison.Ordinal));

        fresh.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "MINE", Password = "secret-mine" });
        fresh.Save();
        Assert.True(AuditLog.TryReadLatest(_log.Path, out var latest));
        Append(signing, 1, identity);
        signing.Seal();

        using var reopened = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
        var key = Assert.IsType<AuditCheckpointKey>(AuditCheckpointKey.Read(reopened, identity));
        var report = AuditChainVerifier.Verify(_log.Path, null, [key], AuditAnchor.Read(reopened, _directory));

        Assert.Equal(latest, AuditAnchor.Read(reopened, _directory));
        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(3, report.SignedRecords);
        Assert.Equal(2, report.UnsignedRecords);
        Assert.Equal(AuditAnchorCheck.Holds, report.AnchorCheck);
    }

    [Fact]
    public void A_merge_of_another_programs_save_with_the_owners_change_writes_the_key_and_a_merge_alone_saves_nothing()
    {
        var path = Path.Combine(_directory, "fresh.kdbx");
        var identity = VaultIdentity.Of(_directory, path);
        using var fresh = ClaimedVault.Create(path, EnvStoreTests.MasterPassword);
        fresh.Save();
        new AuditSigning(() => _log.Log, () => fresh, identity, _log.Path, _lifetime).Start();

        SaveElsewhere(path, "THEIRS");
        var theirs = File.ReadAllBytes(path);
        var updated = fresh.MergeAnotherSave();
        using var copy = updated.Copy;

        Assert.Equal(VaultMergeSaveOutcome.Updated, updated.Outcome);
        Assert.Equal(theirs, File.ReadAllBytes(path));

        copy!.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "MINE", Password = "secret-mine" });
        SaveElsewhere(path, "LATER");
        Assert.Throws<VaultChangedOnDiskException>(copy.Save);
        var merged = copy.MergeAnotherSave();
        using var saved = merged.Copy;

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        using var file = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
        Assert.NotNull(AuditCheckpointKey.Read(file, identity));
    }

    /// <summary>Each save keeps the log's latest line, so a log cut below it, emptied or replaced fails against it.</summary>
    [Fact]
    public async Task A_log_cut_below_the_vaults_anchor_emptied_or_replaced_fails_against_it()
    {
        var signing = Signing();
        await signing.Checked;
        Append(signing, 4);
        _vault.Save();
        var kept = Assert.IsType<AuditAnchor>(AuditAnchor.Read(_vault, _directory));
        Append(signing, 2);
        var lines = Lines();

        AuditAnchorCheck Check() => AuditChainVerifier.Verify(_log.Path, null, [Key()], kept).AnchorCheck;

        Assert.Equal(5, kept.Sequence);
        Assert.Equal(AuditAnchorCheck.Holds, Check());

        Rewrite(lines[..6]);
        Assert.Equal(AuditAnchorCheck.Holds, Check());

        Rewrite(lines[..4]);
        Assert.Equal(AuditAnchorCheck.Shortened, Check());

        Rewrite([]);
        Assert.Equal(AuditAnchorCheck.Emptied, Check());

        Rewrite(Rechained([.. lines[..4], lines[4].Replace("\"reason\":\"record 3\"", "\"reason\":\"record X\"", StringComparison.Ordinal), .. lines[5..]]));
        Assert.Equal(AuditAnchorCheck.Gone, Check());
    }

    /// <summary>A log moved aside to archive it still verifies with the anchor the vault kept for it.</summary>
    [Fact]
    public async Task An_archived_log_verifies_with_its_anchor()
    {
        var signing = Signing();
        await signing.Checked;
        Append(signing, 3);
        _vault.Save();
        var kept = AuditAnchor.Read(_vault, _directory);
        _log.Dispose();
        var archive = Path.Combine(_directory, "audit-2026-12.jsonl");
        File.Move(_log.Path, archive);

        var report = AuditChainVerifier.Verify(archive, null, [Key()], kept);

        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(AuditAnchorCheck.Holds, report.AnchorCheck);
    }

    /// <summary>
    /// A line before the vault's anchor whose signature or vault was taken off, with the chain recomputed, no longer reaches
    /// the anchor; one naming this vault signed by another fails at its place too.
    /// </summary>
    [Theory]
    [InlineData("unsigned")]
    [InlineData("another vault")]
    [InlineData("1.0.0's form")]
    [InlineData("no vault")]
    public async Task A_line_downgraded_before_the_anchor_no_longer_reaches_it(string downgrade)
    {
        var signing = Signing();
        await signing.Checked;
        Append(signing, 3);
        _vault.Save();
        var kept = AuditAnchor.Read(_vault, _directory);
        var lines = Lines();
        var line = lines[1];
        var field = line[line.IndexOf(",\"sig\":", StringComparison.Ordinal)..line.IndexOf(",\"prev\":", StringComparison.Ordinal)];

        lines[1] = downgrade switch
        {
            "unsigned" => line.Replace(field, ",\"sig\":\"unsigned\"", StringComparison.Ordinal),
            "another vault" => line.Replace(field, $",\"sig\":\"fedcba9876543210.{new string('a', 64)}\"", StringComparison.Ordinal),
            "1.0.0's form" => line.Replace(field, string.Empty, StringComparison.Ordinal),
            _ => line.Replace($",\"vault\":\"{Identity.Key}\"", string.Empty, StringComparison.Ordinal).Replace(field, ",\"sig\":\"unsigned\"", StringComparison.Ordinal),
        };
        Assert.NotEqual(line, lines[1]);
        Rewrite(Rechained(lines));

        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()], kept);

        Assert.Equal(AuditAnchorCheck.Gone, report.AnchorCheck);
        Assert.Equal(downgrade == "another vault", report.Findings.Any(f => f is { Line: 2, Fault: AuditChainFault.Downgraded }));
    }

    /// <summary>After the vault's last save a line's signature can be taken off without trace: the stated limit.</summary>
    [Fact]
    public async Task A_line_downgraded_after_the_anchor_reads_as_unsigned()
    {
        var signing = Signing();
        await signing.Checked;
        Append(signing, 2);
        _vault.Save();
        var kept = AuditAnchor.Read(_vault, _directory);
        Append(signing, 1);
        var lines = Lines();
        var field = lines[^1][lines[^1].IndexOf(",\"sig\":", StringComparison.Ordinal)..lines[^1].IndexOf(",\"prev\":", StringComparison.Ordinal)];
        lines[^1] = lines[^1].Replace(field, ",\"sig\":\"unsigned\"", StringComparison.Ordinal);
        Rewrite(Rechained(lines));

        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()], kept);

        Assert.Equal((AuditChainVerdict.Intact, AuditAnchorCheck.Holds), (report.Verdict, report.AnchorCheck));
        Assert.Contains(lines.Length, report.UnsignedLines);
    }

    /// <summary>A marker dropped before the anchor, forged without the key, or moved fails like any signed line.</summary>
    [Theory]
    [InlineData("dropped")]
    [InlineData("forged")]
    [InlineData("reordered")]
    public async Task A_marker_dropped_forged_or_reordered_fails(string change)
    {
        var signing = Signing();
        await signing.Checked;
        Append(signing, 2);
        signing.Seal();
        var next = Signing();
        await next.Checked;
        _vault.Save();
        next.Seal();
        var kept = AuditAnchor.Read(_vault, _directory);
        var lines = Lines().ToList();
        Assert.Contains($"\"tool\":\"{AuditLineSignature.LockedTool}\"", lines[3], StringComparison.Ordinal);

        switch (change)
        {
            case "dropped":
                lines.RemoveAt(3);
                break;
            case "forged":
                var marker = lines[3];
                var mac = marker[(marker.IndexOf($"\"sig\":\"{Identity.Key}.", StringComparison.Ordinal) + 7 + Identity.Key.Length + 1)..][..64];
                lines[3] = marker.Replace(mac, new string('b', 64), StringComparison.Ordinal);
                break;
            default:
                (lines[2], lines[3]) = (lines[3], lines[2]);
                break;
        }

        Rewrite(Rechained(lines));
        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()], kept);

        if (change == "dropped")
        {
            Assert.Equal(AuditAnchorCheck.Gone, report.AnchorCheck);
        }
        else
        {
            Assert.Equal(AuditChainVerdict.Broken, report.Verdict);
            Assert.Equal((change == "forged" ? 4 : 3, AuditChainFault.Forged), (report.Findings.First(f => f.IsBreak).Line, report.Findings.First(f => f.IsBreak).Fault));
        }
    }

    /// <summary>A log cut while the vault is unlocked is caught at its next save, which leaves the anchor where it was and raises the warning.</summary>
    [Fact]
    public async Task A_log_cut_during_an_unlocked_session_is_caught_at_the_next_save()
    {
        var signing = Signing();
        await signing.Checked;
        Append(signing, 3);
        _vault.Save();
        var kept = AuditAnchor.Read(_vault, _directory);
        Append(signing, 2);
        Rewrite(Lines()[..2]);

        _vault.Save();

        Assert.Equal(kept, AuditAnchor.Read(_vault, _directory));
        Assert.Equal(AuditAnchorCheck.Shortened, signing.AnchorCheck);
        signing.Seal();
    }

    /// <summary>
    /// After keypaste stops without locking, the next unlock's signed marker closes that session, so the unsigned lines
    /// written in between read as after an unclean stop rather than as a break, and nothing needs keeping.
    /// </summary>
    [Fact]
    public async Task Lines_after_a_stop_without_locking_read_as_after_an_unclean_stop()
    {
        var stopped = Signing();
        await stopped.Checked;
        Append(stopped, 1);
        _vault.Save();
        AppendFromAnotherProcess(Request(7) with { Vault = Identity.Key });
        AppendFromAnotherProcess(Request(8) with { Vault = Identity.Key });

        var next = Signing();
        await next.Checked;

        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()], AuditAnchor.Read(_vault, _directory));

        Assert.Equal((AuditChainVerdict.Intact, AuditAnchorCheck.Holds), (report.Verdict, report.AnchorCheck));
        Assert.Equal(new HashSet<int> { 3, 4 }, report.AfterUncleanStop);
        Assert.False(AuditText.Fails(next.AnchorCheck!.Value));
        Assert.Contains("After an unclean stop: 2 records", string.Join(' ', AuditText.CheckedSignatures(report)), StringComparison.Ordinal);
        next.Seal();
    }

    /// <summary>
    /// The bridge's own line about a vault the app holds unlocked, written when the app did not answer, and a 1.0.0 writer's
    /// line after newer ones are unsigned by design: neither holds the vault's key.
    /// </summary>
    [Fact]
    public void The_bridges_fallback_line_and_a_released_writers_line_are_unsigned_by_design()
    {
        var signing = Signing();
        Append(signing, 1);
        AppendFromAnotherProcess(Request(5) with { Vault = Identity.Key });
        ReleasedAuditLog.Append(_log.Path, Request(6) with { Vault = Identity.Key });
        Append(signing, 1);

        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()]);

        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Empty(report.Findings);
        Assert.Equal(new HashSet<int> { 3, 4 }, report.UnsignedLines);
        Assert.Empty(report.AfterUncleanStop);
        signing.Seal();
    }

    /// <summary>A check at unlock that fails keeps the vault's old anchor through its saves until the person acknowledges it.</summary>
    [Fact]
    public async Task A_failed_check_at_unlock_keeps_the_old_anchor_until_it_is_acknowledged()
    {
        var first = Signing();
        await first.Checked;
        Append(first, 3);
        _vault.Save();
        first.Seal();
        var kept = AuditAnchor.Read(_vault, _directory);
        Rewrite(Lines()[..2]);

        var second = Signing();
        await second.Checked;
        _vault.Save();

        Assert.Equal(AuditAnchorCheck.Shortened, second.AnchorCheck);
        Assert.Equal(kept, AuditAnchor.Read(_vault, _directory));

        second.Acknowledge();
        _vault.Save();

        Assert.True(AuditLog.TryReadLatest(_log.Path, out var latest));
        Assert.Equal(latest, AuditAnchor.Read(_vault, _directory));
        second.Seal();
    }

    /// <summary>The owner's edit before each save sits beside any other's, and leaves it in place when the session ends.</summary>
    [Fact]
    public void The_owners_edit_before_each_save_composes_with_others()
    {
        var others = 0;
        Func<Vault, bool> other = _ => { others++; return false; };
        _vault.AddBeforeEachSave(other);
        var signing = Signing();
        signing.Watched();

        _vault.Save();
        signing.Seal();
        _vault.Save();

        Assert.Equal(2, others);
        Assert.Equal(new[] { other }, _vault.BeforeEachSave!.GetInvocationList());
    }

    /// <summary>A command that unlocks the vault itself signs the lines about it while it holds it open.</summary>
    [Fact]
    public void A_command_holding_the_vault_open_signs_its_lines_about_it()
    {
        using (VaultAuditSigning.WhileOpen(_log.Path, _vault, Identity))
        {
            Assert.True(_log.Log.TryAppend(Request(0) with { Vault = Identity.Key }, out var error), error);
        }

        Assert.True(_log.Log.TryAppend(Request(1) with { Vault = Identity.Key }, out var after), after);

        var report = AuditChainVerifier.Verify(_log.Path, null, [Key()]);
        Assert.Equal((AuditChainVerdict.Intact, 1, 1), (report.Verdict, report.SignedRecords!.Value, report.UnsignedRecords));
    }

    private AuditSigning Signing()
    {
        var signing = new AuditSigning(() => _log.Log, () => _vault, Identity, _log.Path, _lifetime);
        signing.Start();
        return signing;
    }

    private static void SaveElsewhere(string path, string title)
    {
        using var other = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
        other.AddEntry(new VaultEntry { GroupPath = "env/app", Title = title, Password = "secret-theirs" });
        other.Save();
    }

    private AuditCheckpointKey Key() => Assert.IsType<AuditCheckpointKey>(AuditCheckpointKey.Read(_vault, Identity));

    private void Append(AuditSigning signing, int count, VaultIdentity? about = null)
    {
        var log = Assert.IsType<AuditLog>(signing.Watched());

        for (var i = 0; i < count; i++)
        {
            Assert.True(log.TryAppend(Request(i) with { Vault = (about ?? Identity).Key }, out var error), error);
        }
    }

    private static AuditRecord Request(int i) => new()
    {
        Tool = "list_entry_names",
        Client = new AuditClient(AuditActor.Agent, "claude-code", "1.0", null),
        Decision = AuditDecision.Denied,
        Method = AuditMethod.VaultLocked,
        Reason = $"record {i}",
    };

    /// <summary>Appends an unsigned line as a process without the vault's key writes one, such as the bridge.</summary>
    private void AppendFromAnotherProcess(AuditRecord record)
    {
        var (sequence, previous) = AuditLog.TryReadLatest(_log.Path, out var latest) ? (latest.Sequence + 1, latest.Hash) : (1L, AuditChain.Genesis);
        File.AppendAllBytes(_log.Path, AuditLog.Compose(record, null, "2026-12-04T10:00:00.000Z", sequence, previous, withReasonExcerpt: true, out _));
    }

    private string[] Lines() => _log.Text().Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private void Rewrite(IEnumerable<string> lines)
    {
        var text = string.Join('\n', lines);
        File.WriteAllText(_log.Path, text.Length == 0 ? string.Empty : text + "\n");
    }

    /// <summary>What a same-user attacker can do without the vault: rehash every line and relink it.</summary>
    private static IEnumerable<string> Rechained(IEnumerable<string> lines)
    {
        var previous = AuditChain.Genesis;

        foreach (var line in lines)
        {
            var committed = $"{line[..^AuditChain.ChainFooterBytes]},\"prev\":\"{previous}\"";
            previous = AuditChain.HashOf(Encoding.UTF8.GetBytes(committed));
            yield return $"{committed},\"hash\":\"{previous}\"}}";
        }
    }
}
