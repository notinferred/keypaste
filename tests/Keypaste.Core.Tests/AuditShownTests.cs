using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>How the log writes, reads and folds the items a lookup showed, the request a line is about and what settled it.</summary>
[Trait("Level", "Integration")]
public sealed class AuditShownTests : IDisposable
{
    private const string _vault = "0123456789abcdef";
    private static readonly DateTimeOffset _today = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly AuditClient _client = new(AuditActor.Agent, "claude-code", "2.1.0", "billing-bot");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-audit-shown-").FullName;
    private readonly AuditCheckpointKey _key = new(RandomNumberGenerator.GetBytes(32), _vault);

    private string LogPath => Path.Combine(_directory, "audit.jsonl");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_long_list_repeated_the_same_day_names_the_line_that_holds_it_and_reads_as_the_same_items()
    {
        var names = Names(AuditShown.LongList);
        Write(_today, Listing(names), Listing(names), Listing(Names(AuditShown.LongList - 1)), Listing(Names(AuditShown.LongList - 1)), Listing(names));

        var lines = Lines();
        var first = JsonElement.Parse(lines[0]).GetProperty("request").GetString();
        foreach (var repeated in new[] { lines[1], lines[4] })
        {
            var shown = JsonElement.Parse(repeated).GetProperty("shown");
            Assert.Equal(first, shown.GetProperty("same_as").GetString());
            Assert.Equal(AuditShown.LongList, shown.GetProperty("count").GetInt32());
            Assert.False(shown.TryGetProperty("items", out _));
        }

        Assert.DoesNotContain("same_as", lines[2] + lines[3], StringComparison.Ordinal);

        var entries = Read();
        Assert.All([entries[0], entries[1], entries[4]], entry => Assert.Equal(names.Select(name => name.Name.Uuid), entry.Shown!.Items));
        Assert.Equal(5, entries.Select(entry => entry.Request).Distinct().Count());
    }

    [Fact]
    public void A_long_list_is_written_again_for_another_vault_another_day_and_after_a_refused_write()
    {
        var names = Names(30);
        var clock = new ManualClock(_today);
        Assert.True(AuditLog.TryOpen(LogPath, clock, out var log, out var error), error);
        using (log)
        {
            using (new FileStream(LogPath + ".lock", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Assert.False(log.TryAppend(Listing(names), out _));
            }

            Assert.True(log.TryAppend(Listing(names), out error), error);
            Assert.True(log.TryAppend(Listing(names) with { Vault = "fedcba9876543210" }, out error), error);
            clock.Advance(TimeSpan.FromHours(12));
            Assert.True(log.TryAppend(Listing(names), out error), error);
        }

        Assert.All(Lines(), line => Assert.Contains("\"items\":[", line, StringComparison.Ordinal));
        Assert.Equal(3, Lines().Length);
    }

    /// <summary>The kept lines of a compacted file are other lines than those before it, so a list is written whole before one names it.</summary>
    [Fact]
    public void A_long_list_is_written_again_once_the_file_was_compacted()
    {
        var names = Names(30);
        Write(_today.AddDays(-40), Listing(names));
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var log, out var error), error);
        using (log)
        {
            Assert.True(log.TryAppend(Listing(names), out error), error);
            Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);
            Assert.True(log.TryAppend(Listing(names), out error), error);
            Assert.True(log.TryAppend(Listing(names), out error), error);
        }

        Assert.DoesNotContain("same_as", Lines()[^2], StringComparison.Ordinal);
        Assert.Contains("same_as", Lines()[^1], StringComparison.Ordinal);
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath, checkpoints: _key).Verdict);
        Assert.Equal(30, Read()[^1].Shown!.Items.Count);
    }

    [Fact]
    public void A_line_read_on_its_own_keeps_its_count_until_the_reads_are_joined()
    {
        var names = Names(25);
        Write(_today, Listing(names));
        Assert.True(AuditReader.TryReadFrom(LogPath, AuditPosition.Start, out var first, out var next, out _, out var error), error);
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var log, out error), error);
        using (log)
        {
            Assert.True(log.TryAppend(Listing(names), out error), error);
            Assert.True(log.TryAppend(Listing(names) with { Shown = new AuditShown(25) { SameAs = first[0].Request } }, out error), error);
        }

        Assert.True(AuditReader.TryReadFrom(LogPath, next, out var second, out _, out _, out error), error);

        Assert.Equal((25, 0), (second[1].Shown!.Count, second[1].Shown!.Items.Count));
        Assert.Equal(25, AuditReader.WithEarlierLists([.. first, .. second])[2].Shown!.Items.Count);
    }

    [Fact]
    public void A_fold_cut_off_before_it_is_put_in_place_leaves_the_log_whole_and_the_next_one_finishes_it()
    {
        Write(_today.AddDays(-40), Listing(Names(30)), Listing(Names(30)), Listing(Names(3)), Release());
        Write(_today, Listing(Names(2)));
        var before = File.ReadAllBytes(LogPath);

        Assert.Throws<InvalidOperationException>(() => AuditCompaction.Compact(LogPath, _key, 365, _today, "session", () => throw new InvalidOperationException("cut off")));

        Assert.Equal(before, File.ReadAllBytes(LogPath));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
        Assert.Equal(30, Read()[1].Shown!.Items.Count);

        var result = Compact();
        Assert.Equal((AuditCompactionOutcome.Compacted, 3), (result.Outcome, result.Folded));
        var summary = Assert.Single(Read(), entry => entry.Summary is not null).Summary!;
        Assert.Equal([new AuditFoldCount(AuditTools.List, AuditDecision.Granted, 3, 63)], summary.Counts);

        var report = AuditChainVerifier.Verify(LogPath, checkpoints: _key);
        Assert.Equal((AuditChainVerdict.Intact, AuditCompactionCheck.Verified, 0), (report.Verdict, report.Compaction, report.UnsignedRecords));
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void A_checkpoint_after_a_fold_still_signs_what_a_lookup_showed()
    {
        Write(_today.AddDays(-40), Listing(Names(3)), Release());
        Write(_today, Listing(Names(4)));
        Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var log, out var error), error);
        using (log)
        {
            Assert.True(log.TryAppend(Listing(Names(5)), out error), error);
        }

        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath, checkpoints: _key).Verdict);
        var text = File.ReadAllText(LogPath);
        var item = Names(4)[3].Name.Uuid!;
        File.WriteAllText(LogPath, text.Replace(item, Names(9)[8].Name.Uuid, StringComparison.Ordinal));

        Assert.NotEqual(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath, checkpoints: _key).Verdict);
    }

    /// <summary>The line is one an earlier keypaste wrote, in its own bytes.</summary>
    [Fact]
    public void A_line_written_before_lines_said_what_they_showed_reads_with_nothing_said()
    {
        File.WriteAllText(LogPath, """{"v":2,"ts":"2026-11-14T10:00:00.000Z","seq":1,"tool":"list_entry_names","actor":"agent","client":{"name":"claude-code"},"args":{},"decision":"granted","method":"exposure","reason":"listed 3 item names","vault":"0123456789abcdef"}""" + "\n");

        var entry = Assert.Single(Read());

        Assert.Equal((AuditTools.List, true, "listed 3 item names", string.Empty), (entry.Tool, entry.Granted, entry.Reason, entry.Request));
        Assert.Null(entry.Shown);
        Assert.Null(entry.Decided);
        Assert.Empty(entry.Items);
    }

    [Fact]
    public void A_rule_with_an_ID_is_named_by_it_and_a_rules_words_stay_in_their_member()
    {
        var hostile = "secrets\"},\"shown\":{\"count\":9}\n" + new string('x', 400);
        Write(_today, Release() with { Decided = AuditDecider.OfRule("rule-7f3a") }, Release() with { Decided = AuditDecider.OfNamedRule(hostile) }, Release());

        var entries = Read();
        Assert.Equal(new AuditDecider(AuditDeciderKind.Rule, "rule-7f3a"), entries[0].Decided);
        Assert.Equal(AuditDeciderKind.Rule, entries[1].Decided!.By);
        Assert.InRange(entries[1].Decided!.Name!.Length, 1, AuditDecider.TextLength);
        Assert.DoesNotContain('\n', entries[1].Decided!.Name!);
        Assert.Equal(AuditDecider.Person, entries[2].Decided);
        Assert.All(entries, entry => Assert.Null(entry.Shown));
        Assert.Equal(3, Lines().Length);
    }

    /// <summary>What the owner sends is cut to what this says, so a line with the longest exposure still holds every item it names.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    public void As_many_items_as_are_said_to_fit_are_written_whole(int globs)
    {
        var bare = RequestRecords.Listed(_client, 0, [.. Enumerable.Range(0, globs).Select(glob => new string('g', 150) + glob)], "session", _vault);
        var most = AuditLog.ItemsThatFit(bare);
        var names = Names(most);

        Assert.InRange(most, 1000, 1900);
        Write(_today, bare with { Shown = AuditShown.Of([.. names.Select(name => name.Name)]) });

        Assert.Equal(most, Assert.Single(Read()).Shown!.Items.Count);
        Assert.InRange(Lines()[0].Length, 60_000, AuditLog.MaximumRecordBytes);
    }

    /// <summary>A person's 200 searches a day of five items each, for the 30 days they are kept, stay a few megabytes.</summary>
    [Fact]
    public void A_searchs_line_stays_small()
    {
        var names = Names(AccessIndex.MaximumResults);
        FoundAccess Item(ListedEntry entry) => new(new IndexedEntry(entry, ItemKind.Login, null, null), []);
        Write(
            _today,
            RequestRecords.Found(_client, new AccessQuery("stripe"), [.. names.Take(5).Select(Item)], ["**"], "0123456789abcdef", _vault),
            RequestRecords.Found(_client, new AccessQuery("stripe"), [.. names.Select(Item)], ["**"], "0123456789abcdef", _vault));

        Assert.InRange(Lines()[0].Length, 1, 1_000);
        Assert.InRange(Lines()[1].Length, 1, 1_700);
    }

    private static ListedEntry[] Names(int count) =>
        [.. Enumerable.Range(1, count).Select(each => new ListedEntry(new EntryName("work", $"item {each}") { Uuid = each.ToString("X32", CultureInfo.InvariantCulture) }, ["password"], []))];

    private static AuditRecord Listing(IReadOnlyList<ListedEntry> names) => RequestRecords.Listed(_client, names, ["**"], "session", _vault);

    private static AuditRecord Release() => new()
    {
        Tool = AuditTools.Credential,
        Client = _client,
        Args = new AuditArgs { Entry = "env/app/KEY", Field = "password" },
        Decision = AuditDecision.Granted,
        Method = AuditMethod.Prompt,
        Reason = "approved",
        Vault = _vault,
    };

    private AuditCompactionResult Compact() => AuditCompaction.Compact(LogPath, _key, 365, _today, "session");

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

    private IReadOnlyList<AuditEntry> Read()
    {
        Assert.True(AuditReader.TryRead(LogPath, out var entries, out var unreadable, out var error), error);
        Assert.Equal(0, unreadable);
        return entries;
    }
}
