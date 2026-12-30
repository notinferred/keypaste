using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Activity;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The vault's owner folds old lookups, removes whole expired days and seals what it kept.</summary>
[Trait("Level", "Integration")]
public sealed class AuditCompactionTests : IDisposable
{
    private const string _vault = "0123456789abcdef";
    private const string _chrome = "Chrome on studio";
    private const string _firefox = "Firefox on laptop";

    private static readonly DateTimeOffset _today = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-compaction-tests-").FullName;
    private readonly AuditCheckpointKey _key = new(RandomNumberGenerator.GetBytes(32), _vault);

    private string LogPath => Path.Combine(_directory, "audit.jsonl");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>Reusing a path never folds another vault's lookups into this one's, or gives an older line an ID.</summary>
    [Fact]
    public void Lookups_that_differ_only_in_vault_id_keep_separate_counts_and_the_seal_still_verifies()
    {
        var first = AccessStatement.NewId();
        var second = AccessStatement.NewId();
        string? kept = first;
        using var owner = AuditSigners.Register(LogPath, _vault, () => _key with { Key = [.. _key.Key] }, () => kept);
        var old = _today.AddDays(-40);
        var lookup = Lookup("tool", AuditTools.List, granted: true);
        Write(old, lookup);
        kept = null;
        Write(old, lookup, Release("tool"));
        kept = first;
        Write(old, lookup);
        kept = second;
        Write(old, lookup);
        Write(_today, Release("tool"));
        var before = Lines();

        var result = Compact();

        Assert.Equal((AuditCompactionOutcome.Compacted, 4), (result.Outcome, result.Folded));
        var after = Lines();
        Assert.Contains($"\"vault_id\":\"{second}\",\"vault\":\"{_vault}\",\"compaction\":", after[0], StringComparison.Ordinal);
        Assert.Equal(before.Where(line => !IsOldLookup(line)), after.Where(line => line.Contains(AuditTools.Credential, StringComparison.Ordinal)));
        Assert.True(AuditReader.TryRead(LogPath, out var entries, out var unreadable, out var error), error);
        Assert.Equal(0, unreadable);
        Assert.Equal([(null, 1), (first, 2), (second, 1)], entries.Where(line => line.Summary is not null).Select(line => (line.VaultId, line.Requests)));
        var report = AuditChainVerifier.Verify(LogPath, checkpoints: _key);
        Assert.Equal((AuditChainVerdict.Intact, AuditCompactionCheck.Verified), (report.Verdict, report.Compaction));
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Lookups_older_than_30_days_fold_into_one_line_per_agent_per_day_and_every_other_line_keeps_its_bytes()
    {
        Write(_today.AddDays(-40), Lookup("claude-code", AuditTools.List, granted: true), Lookup("claude-code", AuditTools.List, granted: true), Lookup("claude-code", AuditTools.Find, granted: false), Lookup("cursor", AuditTools.List, granted: true), Release("claude-code"));
        Write(_today.AddDays(-39), Lookup("claude-code", AuditTools.List, granted: true));
        Write(_today.AddDays(-29), Lookup("claude-code", AuditTools.List, granted: true));
        Write(_today, Release("claude-code"));
        var before = Lines();

        var result = Compact();

        Assert.Equal((AuditCompactionOutcome.Compacted, 5, 0), (result.Outcome, result.Folded, result.Removed));
        var after = Lines();
        Assert.Contains("\"tool\":\"log_compaction\"", after[0], StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"keypaste\"", after[0], StringComparison.Ordinal);
        Assert.Equal(before.Where(line => !IsOldLookup(line)), after.Where(line => !line.Contains("\"tool\":\"log_", StringComparison.Ordinal)));
        Assert.Equal(3, after.Count(line => line.Contains("\"tool\":\"log_summary\"", StringComparison.Ordinal)));

        Assert.True(AuditReader.TryRead(LogPath, out var entries, out var unreadable, out _));
        Assert.Equal(0, unreadable);
        var summaries = entries.Where(entry => entry.Summary is not null).ToList();
        Assert.Equal(["claude-code", "cursor", "claude-code"], summaries.Select(entry => entry.Client));
        Assert.Equal(["2026-10-06", "2026-10-06", "2026-10-07"], summaries.Select(entry => entry.Summary!.Day));
        Assert.Equal(
            [new AuditFoldCount(AuditTools.Find, AuditDecision.Denied, 1), new AuditFoldCount(AuditTools.List, AuditDecision.Granted, 2)],
            summaries[0].Summary!.Counts);
        Assert.Equal(3, summaries[0].Requests);
        Assert.Equal("3 lookups on 2026-10-06: 2 listings, 1 search, 1 refused", AuditText.Folded(summaries[0]));
        Assert.DoesNotContain(entries, entry => entry.IsCompaction);

        var report = AuditChainVerifier.Verify(LogPath, checkpoints: _key);
        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(AuditCompactionCheck.Verified, report.Compaction);
        Assert.Equal(before.Length, report.CompactedFrom);
        Assert.Empty(report.Findings);
        Assert.Equal(0, report.UnsignedRecords);
    }

    /// <summary>
    /// The browser's lookups of a page's logins fold as an agent's do, into one line per pairing per day that reads as the
    /// person's; its fills and pairings keep their bytes, and an agent of the pairing's name and label keeps its own line.
    /// </summary>
    [Fact]
    public void Browser_lookups_older_than_30_days_fold_into_one_line_per_pairing_per_day_and_fills_keep_their_bytes()
    {
        var impostor = Lookup(BrowserIdentity.ChromeWebStore.Id, AuditTools.List, granted: true) with { Client = new AuditClient(AuditActor.Agent, BrowserIdentity.ChromeWebStore.Id, null, _chrome) };
        Write(
            _today.AddDays(-40),
            BrowserLookup(_chrome, granted: true),
            BrowserFill(_chrome),
            BrowserLookup(_chrome, granted: false),
            BrowserLookup(_firefox, granted: true),
            RequestRecords.Browser(BrowserIdentity.ChromeWebStore, _chrome, BrowserAct.Pair, AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it", "session", _vault),
            impostor);
        Write(_today.AddDays(-39), BrowserLookup(_chrome, granted: true));
        Write(_today.AddDays(-29), BrowserLookup(_chrome, granted: true), BrowserFill(_chrome));
        Write(_today, Release("claude-code"));
        var before = Lines();

        var result = Compact();

        Assert.Equal((AuditCompactionOutcome.Compacted, 5, 0), (result.Outcome, result.Folded, result.Removed));
        var after = Lines();
        var kept = before.Where(line => !IsOldLookup(line) && !(IsBrowserLookup(line) && IsOld(line)));
        Assert.Equal(kept, after.Where(line => !line.Contains("\"tool\":\"log_", StringComparison.Ordinal)));
        Assert.Equal(3, after.Count(line => !line.Contains("\"tool\":\"log_", StringComparison.Ordinal) && line.Contains("\"tool\":\"browser\"", StringComparison.Ordinal) && !IsBrowserLookup(line)));

        Assert.True(AuditReader.TryRead(LogPath, out var entries, out var unreadable, out _));
        Assert.Equal(0, unreadable);
        var summaries = entries.Where(entry => entry.Summary is not null).ToList();
        Assert.Equal([_chrome, _firefox, _chrome, _chrome], summaries.Select(entry => entry.Client));
        Assert.Equal(["2026-10-06", "2026-10-06", "2026-10-06", "2026-10-07"], summaries.Select(entry => entry.Summary!.Day));
        Assert.Equal([true, true, false, true], summaries.Select(entry => entry.ByBrowser));
        Assert.Equal([AuditActor.Browser, AuditActor.Browser, AuditActor.Agent, AuditActor.Browser], summaries.Select(entry => entry.RecordedActor));
        Assert.Equal([true, true, false, true], summaries.Select(entry => entry.IsBrowserLookup));
        Assert.Equal(
            [new AuditFoldCount(AuditTools.Browser, AuditDecision.Denied, 1), new AuditFoldCount(AuditTools.Browser, AuditDecision.Granted, 1)],
            summaries[0].Summary!.Counts);
        Assert.Equal("2 lookups on 2026-10-06: 1 refused", AuditText.Folded(summaries[0]));
        Assert.Equal("1 lookup on 2026-10-07", AuditText.Folded(summaries[3]));
        Assert.Equal(BrowserIdentity.ChromeWebStore.Id, summaries[0].Name);
        Assert.Equal(2, entries.Count(entry => entry.ByBrowser && entry.Field == "fill"));

        var report = AuditChainVerifier.Verify(LogPath, checkpoints: _key);
        Assert.Equal((AuditChainVerdict.Intact, AuditCompactionCheck.Verified), (report.Verdict, report.Compaction));
        Assert.Empty(report.Findings);
        Assert.Equal(0, report.UnsignedRecords);
    }

    /// <summary>A log whose browser lookup was edited does not verify, so nothing in it is folded and the edited line stays as it is.</summary>
    [Fact]
    public void An_edited_browser_lookup_is_not_folded()
    {
        Write(_today.AddDays(-40), BrowserLookup(_chrome, granted: true), BrowserLookup(_chrome, granted: true));
        Write(_today, Release("claude-code"));
        var lines = Lines();
        lines[0] = lines[0].Replace("github.com", "gitlab.com", StringComparison.Ordinal);
        File.WriteAllText(LogPath, string.Join('\n', lines) + "\n");
        var edited = File.ReadAllBytes(LogPath);

        Assert.Equal(AuditCompactionOutcome.Refused, Compact().Outcome);
        Assert.Equal(edited, File.ReadAllBytes(LogPath));
        Assert.Contains("gitlab.com", Lines()[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Retention_removes_only_whole_days_behind_one_line_that_a_later_removal_carries_forward()
    {
        Write(_today.AddDays(-400), Release("claude-code"), Lookup("claude-code", AuditTools.List, granted: true));
        Write(_today.AddDays(-366), Release("claude-code"));
        Write(_today.AddDays(-365), Release("claude-code"));
        Write(_today.AddDays(-10), Release("claude-code"));

        var first = Compact();

        Assert.Equal((AuditCompactionOutcome.Compacted, 3), (first.Outcome, first.Removed));
        Assert.True(AuditReader.TryRead(LogPath, out var entries, out _, out _));
        var removal = Assert.Single(entries, entry => entry.Removal is not null).Removal!;
        Assert.Equal(("2025-10-11", "2025-11-14", 3), (removal.From, removal.To, removal.Count));
        Assert.Equal(["2025-11-15", "2026-11-05"], entries.Where(entry => entry.Removal is null).Select(entry => entry.Timestamp[..10]));

        Write(_today.AddDays(30), Release("claude-code"));
        var second = Compact(_today.AddDays(30));

        Assert.Equal(AuditCompactionOutcome.Compacted, second.Outcome);
        Assert.True(AuditReader.TryRead(LogPath, out var later, out _, out _));
        var carried = Assert.Single(later, entry => entry.Removal is not null).Removal!;
        Assert.Equal(("2025-10-11", "2025-11-15", 4), (carried.From, carried.To, carried.Count));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath, checkpoints: _key).Verdict);
    }

    [Fact]
    public void Nothing_old_enough_and_forever_leave_the_file_untouched()
    {
        Write(_today.AddDays(-500), Release("claude-code"));
        Write(_today.AddDays(-5), Lookup("claude-code", AuditTools.List, granted: true));
        var before = File.ReadAllBytes(LogPath);

        Assert.Equal(AuditCompactionOutcome.Unchanged, Compact(keepDays: AuditRetention.Forever).Outcome);
        Assert.Equal(before, File.ReadAllBytes(LogPath));
    }

    [Fact]
    public void The_last_lines_day_is_kept_whole_so_the_next_append_still_links()
    {
        Write(_today.AddDays(-400), Lookup("claude-code", AuditTools.List, granted: true), Lookup("claude-code", AuditTools.List, granted: true));

        Assert.Equal(AuditCompactionOutcome.Unchanged, Compact().Outcome);

        Write(_today, Release("claude-code"));
        Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath, checkpoints: _key).Verdict);
    }

    [Fact]
    public void Without_the_key_a_compacted_log_verifies_with_its_seal_reported_not_checked()
    {
        CompactedLog();

        var report = AuditChainVerifier.Verify(LogPath);

        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(AuditCompactionCheck.NotChecked, report.Compaction);
        Assert.Contains("not checked", AuditText.Compacted(report), StringComparison.Ordinal);
        Assert.Contains(AuditText.Compacted(report), AuditText.Verdict(report));
    }

    [Fact]
    public void A_seal_recomputed_without_the_vaults_key_is_forged_under_it()
    {
        CompactedLog();
        var lines = Lines();
        var record = lines[0];
        var mac = record[..record.IndexOf(",\"sig\":", StringComparison.Ordinal)][^65..^1];
        lines[0] = Resealed(record.Replace(mac, new string('a', 64), StringComparison.Ordinal));
        File.WriteAllText(LogPath, string.Join('\n', lines) + "\n");

        var report = AuditChainVerifier.Verify(LogPath, checkpoints: _key);

        Assert.Equal(AuditChainVerdict.Broken, report.Verdict);
        Assert.Equal(AuditCompactionCheck.Failed, report.Compaction);
        Assert.Contains(report.Findings, finding => finding is { Line: 1, Fault: AuditChainFault.Forged });
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
    }

    [Fact]
    public void A_kept_line_removed_from_the_sealed_lines_breaks_the_seal_with_or_without_the_key()
    {
        CompactedLog();
        var lines = Lines().ToList();
        var kept = lines.FindIndex(line => line.Contains("\"tool\":\"request_credential\"", StringComparison.Ordinal));
        lines.RemoveAt(kept);
        File.WriteAllText(LogPath, string.Join('\n', lines) + "\n");

        foreach (var key in new[] { _key, null })
        {
            var report = AuditChainVerifier.Verify(LogPath, checkpoints: key);

            Assert.Equal(AuditChainVerdict.Broken, report.Verdict);
            Assert.Contains(report.Findings, finding => finding is { Line: 1, Fault: AuditChainFault.Unsealed });
        }
    }

    [Fact]
    public void A_log_that_does_not_verify_or_was_sealed_under_another_vault_is_not_compacted()
    {
        CompactedLog();
        Write(_today.AddDays(40), Release("claude-code"));
        var before = File.ReadAllBytes(LogPath);

        var other = AuditCompaction.Compact(LogPath, new AuditCheckpointKey(RandomNumberGenerator.GetBytes(32), "fedcba9876543210"), 365, _today.AddDays(40), "session");
        Assert.Equal(AuditCompactionOutcome.Refused, other.Outcome);

        var lines = Lines();
        lines[^1] = lines[^1].Replace("claude-code", "claude-c0de", StringComparison.Ordinal);
        File.WriteAllText(LogPath, string.Join('\n', lines) + "\n");
        var edited = File.ReadAllBytes(LogPath);

        Assert.Equal(AuditCompactionOutcome.Refused, Compact(_today.AddDays(40)).Outcome);
        Assert.Equal(edited, File.ReadAllBytes(LogPath));
        Assert.NotEqual(before, edited);
    }

    [Fact]
    public void A_compaction_that_stops_before_its_rename_leaves_the_old_file_and_nothing_beside_it()
    {
        OldLog();
        var before = File.ReadAllBytes(LogPath);

        Assert.Throws<InvalidOperationException>(() => AuditCompaction.Compact(LogPath, _key, 365, _today, "session", () => throw new InvalidOperationException("crash")));

        Assert.Equal(before, File.ReadAllBytes(LogPath));
        Assert.DoesNotContain(Directory.GetFiles(_directory), file => file.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void A_line_another_writer_appends_during_compaction_is_kept_and_later_lines_link_to_it()
    {
        OldLog();
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var other, out var error), error);
        using var bridge = other;

        var result = AuditCompaction.Compact(LogPath, _key, 365, _today, "session", () => Assert.True(bridge.TryAppend(Release("bridge"), out var failure), failure));

        Assert.Equal(AuditCompactionOutcome.Compacted, result.Outcome);
        Assert.Contains(Lines(), line => line.Contains("\"name\":\"bridge\"", StringComparison.Ordinal));
        Assert.True(bridge.TryAppend(Release("bridge-after"), out var later), later);

        var report = AuditChainVerifier.Verify(LogPath, checkpoints: _key);
        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public async Task Appends_racing_compactions_are_all_kept()
    {
        OldLog();
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var other, out var error), error);
        using var bridge = other;
        const int count = 200;

        var appending = Task.Run(() =>
        {
            for (var i = 0; i < count; i++)
            {
                Assert.True(bridge.TryAppend(Release($"racer-{i}"), out var failure), failure);
            }
        }, TestContext.Current.CancellationToken);

        for (var day = 0; !appending.IsCompleted; day++)
        {
            Compact(_today.AddDays(day % 3));
        }

        await appending;

        var lines = Lines();
        Assert.Equal(count, lines.Count(line => line.Contains("\"name\":\"racer-", StringComparison.Ordinal)));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath, checkpoints: _key).Verdict);
    }

    [Fact]
    public void An_incremental_reader_starts_again_on_a_compacted_file_even_when_it_is_no_shorter()
    {
        OldLog();
        Assert.True(AuditReader.TryReadFrom(LogPath, AuditPosition.Start, out _, out var position, out _, out _));

        Compact();
        Write(_today, Enumerable.Range(0, 20).Select(i => Release($"after-{i}")).ToArray());
        Assert.True(new FileInfo(LogPath).Length >= position.Offset);

        Assert.True(AuditReader.TryReadFrom(LogPath, position, out var read, out var next, out var unreadable, out _));

        Assert.Equal(0, unreadable);
        Assert.Equal(2, read[0].Line);
        Assert.Contains(read, entry => entry.Summary is not null);
        Assert.Equal(Lines().Length, next.Line);
    }

    [Fact]
    public void Cards_and_item_activity_pass_over_summary_and_removal_lines()
    {
        Write(_today.AddDays(-400), Release("claude-code"));
        Write(_today.AddDays(-40), Lookup("claude-code", AuditTools.List, granted: true));
        Write(_today, Release("claude-code"));
        Compact();
        Assert.True(AuditReader.TryRead(LogPath, out var entries, out _, out _));
        Assert.Contains(entries, entry => entry.Summary is not null);
        Assert.Contains(entries, entry => entry.Removal is not null);

        var cards = McpClientCards.Build([], entries, _vault, AgentRules.Defaults, [], _today);
        var activity = EntryActivity.Build(entries, _vault, ApproverActivity.None, [], _today);

        Assert.Contains(cards, card => card.Key == "name:claude-code");
        Assert.NotNull(activity);
        Assert.Contains(AuditText.Table(entries), line => line.Contains("from 2025-10-11 to 2025-10-11 removed", StringComparison.Ordinal));
    }

    [Fact]
    public void The_owner_compacts_nothing_while_its_vault_holds_no_key_and_compacts_once_it_does()
    {
        OldLog();
        var before = File.ReadAllBytes(LogPath);
        var vaultPath = Path.Combine(_directory, "vault.kdbx");
        using var vault = ClaimedVault.Create(vaultPath, EnvStoreTests.MasterPassword);
        vault.Save();
        using var compactions = new AuditCompactions(LogPath, () => vault, VaultIdentity.Of(_directory, vaultPath), "session", () => 365, new ManualClock(_today));

        Assert.Null(compactions.Run());
        Assert.Equal(before, File.ReadAllBytes(LogPath));

        Assert.True(AuditCheckpoint.WriteNewKey(vault));
        vault.Save();

        Assert.Equal(AuditCompactionOutcome.Compacted, compactions.Run()?.Outcome);
        Assert.Equal(AuditCompactionCheck.Verified, AuditChainVerifier.Verify(LogPath, checkpoints: AuditCheckpointKey.Read(vault, VaultIdentity.Of(_directory, vaultPath))).Compaction);
    }

    [Fact]
    public void An_unlock_whose_vault_holds_a_key_creates_no_log_when_there_is_none()
    {
        var vaultPath = Path.Combine(_directory, "vault.kdbx");
        using var vault = ClaimedVault.Create(vaultPath, EnvStoreTests.MasterPassword);
        Assert.True(AuditCheckpoint.WriteNewKey(vault));
        vault.Save();
        using var compactions = new AuditCompactions(LogPath, () => vault, VaultIdentity.Of(_directory, vaultPath), "session", () => 365, new ManualClock(_today));

        Assert.Equal(AuditCompactionOutcome.Refused, compactions.Run()?.Outcome);
        Assert.False(File.Exists(LogPath));
    }

    /// <summary>Two vaults' owners in one process write and sign one log, and it verifies under both keys, each line under its own vault's.</summary>
    [Fact]
    public void Two_owners_in_one_process_sign_one_log_that_verifies_under_both_keys()
    {
        var acme = new AuditCheckpointKey(RandomNumberGenerator.GetBytes(32), "fedcba9876543210");
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var personal, out var error), error);
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var work, out error), error);

        using (AuditSigners.Register(LogPath, _key.Vault, () => _key with { Key = (byte[])_key.Key.Clone() }))
        using (AuditSigners.Register(LogPath, acme.Vault, () => acme with { Key = (byte[])acme.Key.Clone() }))
        using (personal)
        using (work)
        {
            Assert.True(personal.TryAppend(Release("claude-code"), out error), error);
            Assert.True(work.TryAppend(Release("claude-code") with { Vault = acme.Vault }, out error), error);
            Assert.True(work.TryAppend(Release("cursor") with { Vault = acme.Vault }, out error), error);
        }

        var both = AuditChainVerifier.Verify(LogPath, null, [_key, acme]);
        var one = AuditChainVerifier.Verify(LogPath, checkpoints: _key);

        Assert.Equal((AuditChainVerdict.Intact, 3, 0, 0), (both.Verdict, both.SignedRecords, both.OtherVaultRecords, both.UnsignedRecords));
        Assert.Equal((AuditChainVerdict.Intact, 1, 2), (one.Verdict, one.SignedRecords, one.OtherVaultRecords));
        Assert.Empty(both.Findings);
    }

    /// <summary>A line the vault's anchor names that compaction folds away is vouched for by the seal its key signed, so the log still verifies with its anchor.</summary>
    [Fact]
    public void A_compacted_log_still_verifies_with_the_anchor_of_a_line_it_folded()
    {
        Write(_today.AddDays(-40), Lookup("claude-code", AuditTools.List, granted: true));
        Assert.True(AuditLog.TryReadLatest(LogPath, out var kept));
        Write(_today, Release("claude-code"));

        Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);

        var report = AuditChainVerifier.Verify(LogPath, null, [_key], kept);
        Assert.Contains("\"tool\":\"log_summary\"", File.ReadAllText(LogPath), StringComparison.Ordinal);
        Assert.Equal((AuditChainVerdict.Intact, AuditCompactionCheck.Verified, AuditAnchorCheck.Holds), (report.Verdict, report.Compaction, report.AnchorCheck));
    }

    /// <summary>A folded line about another vault is not signed with the compacting vault's key: it says it is unsigned, and the seal answers for it.</summary>
    [Fact]
    public void Compaction_never_signs_another_vaults_folded_lines_with_its_own_key()
    {
        var acme = new AuditCheckpointKey(RandomNumberGenerator.GetBytes(32), "fedcba9876543210");
        Write(_today.AddDays(-40), Lookup("cursor", AuditTools.List, granted: true) with { Vault = acme.Vault });
        Write(_today, Release("claude-code"));

        Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);

        var summary = Assert.Single(Lines(), line => line.Contains("\"tool\":\"log_summary\"", StringComparison.Ordinal));
        Assert.Contains("\"sig\":\"unsigned\"", summary, StringComparison.Ordinal);
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath, null, [_key, acme]).Verdict);
    }

    /// <summary>A vault whose anchored line another vault's compaction folded away reads it as sealed elsewhere, not as missing records.</summary>
    [Fact]
    public void An_anchor_another_vaults_compaction_folded_away_reads_as_sealed_elsewhere()
    {
        var acme = new AuditCheckpointKey(RandomNumberGenerator.GetBytes(32), "fedcba9876543210");
        Write(_today.AddDays(-40), Lookup("cursor", AuditTools.List, granted: true) with { Vault = acme.Vault });
        Assert.True(AuditLog.TryReadLatest(LogPath, out var kept));
        Write(_today, Release("claude-code"));

        Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);

        var report = AuditChainVerifier.Verify(LogPath, null, [acme], kept);
        Assert.Equal(AuditAnchorCheck.SealedElsewhere, report.AnchorCheck);
        Assert.False(AuditText.Fails(report.AnchorCheck));
    }

    /// <summary>
    /// A log another open vault's owner sealed is compacted over once that vault's key checks its seal, and refused
    /// while the key is not given or did not sign the seal that names it.
    /// </summary>
    [Fact]
    public void A_seal_another_open_vaults_owner_wrote_is_checked_under_its_key_before_it_is_sealed_over()
    {
        var acme = new AuditCheckpointKey(RandomNumberGenerator.GetBytes(32), "fedcba9876543210");
        CompactedLog();
        Write(_today.AddDays(1), Lookup("cursor", AuditTools.List, granted: true) with { Vault = acme.Vault });
        Write(_today.AddDays(40), Release("claude-code"));

        Assert.Equal(AuditCompactionOutcome.Refused, AuditCompaction.Compact(LogPath, acme, 365, _today.AddDays(40), "acme-session").Outcome);

        var forged = new AuditCheckpointKey(RandomNumberGenerator.GetBytes(32), _vault);
        Assert.Equal(AuditCompactionOutcome.Refused, AuditCompaction.Compact(LogPath, acme, 365, _today.AddDays(40), "acme-session", [forged]).Outcome);

        var result = AuditCompaction.Compact(LogPath, acme, 365, _today.AddDays(40), "acme-session", [_key]);

        Assert.Equal(AuditCompactionOutcome.Compacted, result.Outcome);
        var report = AuditChainVerifier.Verify(LogPath, null, [_key, acme]);
        Assert.Equal((AuditChainVerdict.Intact, AuditCompactionCheck.Verified), (report.Verdict, report.Compaction));
        Assert.Equal(
            (AuditCompactionCheck.OtherVault, acme.Vault),
            (AuditChainVerifier.Verify(LogPath, checkpoints: _key).Compaction, AuditChainVerifier.Verify(LogPath, checkpoints: _key).SealedBy));
    }

    private void OldLog()
    {
        Write(_today.AddDays(-40), Lookup("claude-code", AuditTools.List, granted: true), Release("claude-code"), Lookup("claude-code", AuditTools.Find, granted: true));
        Write(_today, Release("claude-code"));
    }

    private void CompactedLog()
    {
        OldLog();
        Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);
    }

    private AuditCompactionResult Compact(DateTimeOffset? now = null, int keepDays = 365) =>
        AuditCompaction.Compact(LogPath, _key, keepDays, now ?? _today, "session");

    private void Write(DateTimeOffset at, params AuditRecord[] records)
    {
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(at), out var log, out var error), error);
        using (log)
        {
            foreach (var record in records)
            {
                Assert.True(log.TryAppend(record, out var failure), failure);
            }
        }
    }

    private string[] Lines() => File.ReadAllText(LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsOldLookup(string line) =>
        (line.Contains("\"tool\":\"list_entry_names\"", StringComparison.Ordinal) || line.Contains("\"tool\":\"find_access\"", StringComparison.Ordinal))
        && IsOld(line);

    /// <summary>The line with its hash recomputed, as anyone can without the vault.</summary>
    private static string Resealed(string line)
    {
        var committed = line[..^AuditChain.ChainSuffixBytes];
        return committed + ",\"hash\":\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(committed))) + "\"}";
    }

    private static bool IsOld(string line) => string.CompareOrdinal(line[13..23], "2026-10-16") < 0;

    private static bool IsBrowserLookup(string line) =>
        line.Contains("\"tool\":\"browser\"", StringComparison.Ordinal) && line.Contains("\"field\":\"list\"", StringComparison.Ordinal);

    private static AuditRecord BrowserLookup(string pairing, bool granted) =>
        RequestRecords.Browser(BrowserIdentity.ChromeWebStore, pairing, BrowserAct.List, granted ? AuditDecision.Granted : AuditDecision.Denied, granted ? AuditMethod.Exposure : AuditMethod.OutOfScope, "listed 2 login(s) by name, no password, on https://github.com", "session", _vault);

    private static AuditRecord BrowserFill(string pairing) =>
        RequestRecords.BrowserFill(BrowserIdentity.ChromeWebStore, pairing, new EntryName("Work", "GitHub"), "https://github.com", AuditDecision.Granted, AuditMethod.Picked, "filled", "session", _vault);

    private static AuditRecord Lookup(string agent, string tool, bool granted) => new()
    {
        Tool = tool,
        Client = new AuditClient(AuditActor.Agent, agent, "1.0", null),
        Decision = granted ? AuditDecision.Granted : AuditDecision.Denied,
        Method = granted ? AuditMethod.Exposure : AuditMethod.OutOfScope,
        Reason = "a lookup",
        Vault = _vault,
    };

    private static AuditRecord Release(string agent) => new()
    {
        Tool = AuditTools.Credential,
        Client = new AuditClient(AuditActor.Agent, agent, "1.0", null),
        Args = new AuditArgs { Entry = "env/app/KEY", Field = "password" },
        Decision = AuditDecision.Granted,
        Method = AuditMethod.Prompt,
        Reason = "approved",
        Vault = _vault,
    };
}
