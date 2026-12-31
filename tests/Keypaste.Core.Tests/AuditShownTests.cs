using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
        var names = Names(AuditShown.LongList);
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

    [Fact]
    public void A_list_never_refers_to_a_line_with_a_different_vault_id_at_the_same_path()
    {
        var names = Names(AuditShown.LongList);
        Write(_today, Listing(names), Listing(names) with { VaultId = "first" }, Listing(names) with { VaultId = "second" });

        Assert.All(Lines(), line => Assert.Contains("\"items\":[", line, StringComparison.Ordinal));
    }

    /// <summary>The kept lines of a compacted file are other lines than those before it, so a list is written whole before one names it.</summary>
    [Fact]
    public void A_long_list_is_written_again_once_the_file_was_compacted()
    {
        var names = Names(AuditShown.LongList);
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
        Assert.Equal(AuditShown.LongList, Read()[^1].Shown!.Items.Count);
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
        Write(_today.AddDays(-40), Listing(Names(AuditShown.LongList)), Listing(Names(AuditShown.LongList)), Listing(Names(3)), Release());
        Write(_today, Listing(Names(2)));
        var before = File.ReadAllBytes(LogPath);

        Assert.Throws<InvalidOperationException>(() => AuditCompaction.Compact(LogPath, _key, 365, _today, "session", () => throw new InvalidOperationException("cut off")));

        Assert.Equal(before, File.ReadAllBytes(LogPath));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
        Assert.Equal(AuditShown.LongList, Read()[1].Shown!.Items.Count);

        var result = Compact();
        Assert.Equal((AuditCompactionOutcome.Compacted, 3), (result.Outcome, result.Folded));
        var summary = Assert.Single(Read(), entry => entry.Summary is not null).Summary!;
        Assert.Equal([new AuditFoldCount(AuditTools.List, AuditDecision.Granted, 3, (2 * AuditShown.LongList) + 3)], summary.Counts);

        var report = AuditChainVerifier.Verify(LogPath, checkpoints: _key);
        Assert.Equal((AuditChainVerdict.Intact, AuditCompactionCheck.Verified, 0), (report.Verdict, report.Compaction, report.UnsignedRecords));
        Assert.Empty(report.Findings);
    }

    /// <summary>Whoever can write the file can recompute the line's hash, so only the signature shows that a listed item was swapped.</summary>
    [Fact]
    public void An_item_swapped_in_what_a_lookup_showed_after_a_fold_fails_the_lines_signature()
    {
        using var signing = AuditSigners.Register(LogPath, _vault, () => _key with { Key = [.. _key.Key] });
        Write(_today.AddDays(-40), Listing(Names(3)), Release());
        Write(_today, Release());
        Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);
        Write(_today, Listing(Names(4)));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath, checkpoints: _key).Verdict);

        var lines = Lines();
        var swapped = lines[^1].Replace(Names(4)[3].Name.Uuid!, Names(9)[8].Name.Uuid, StringComparison.Ordinal);
        Assert.NotEqual(lines[^1], swapped);
        var committed = swapped[..^AuditChain.ChainSuffixBytes];
        lines[^1] = committed + ",\"hash\":\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(committed))) + "\"}";
        File.WriteAllText(LogPath, string.Join('\n', lines) + "\n");

        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
        var report = AuditChainVerifier.Verify(LogPath, checkpoints: _key);
        Assert.Equal(AuditChainVerdict.Broken, report.Verdict);
        Assert.Contains(report.Findings, finding => finding.Line == lines.Length && finding.Fault == AuditChainFault.Forged);
    }

    /// <summary>A log remembers 64 long lists; a list it repeats past them must still name a line that holds one.</summary>
    [Fact]
    public void Past_the_lists_a_log_remembers_every_repeated_list_still_names_a_line_that_holds_it()
    {
        Write(_today, [.. Enumerable.Range(0, 64).Select(each => Listing(Names(AuditShown.LongList + each))), Listing(Names(AuditShown.LongList)), Listing(Names(AuditShown.LongList)), Listing(Names(AuditShown.LongList + 64)), Listing(Names(AuditShown.LongList)), Listing(Names(AuditShown.LongList))]);

        var entries = Read();
        Assert.All(entries, entry => Assert.Equal(entry.Shown!.Count, entry.Shown.Items.Count));
        Assert.Equal([64, 65, 68], Enumerable.Range(0, entries.Count).Where(each => entries[each].Shown!.SameAs is not null));
        Assert.Equal((entries[0].Request, entries[0].Request, entries[67].Request), (entries[64].Shown!.SameAs, entries[65].Shown!.SameAs, entries[68].Shown!.SameAs));
    }

    /// <summary>Two processes write one log, each naming only lists it wrote itself.</summary>
    [Fact]
    public void Two_logs_open_on_one_file_each_write_a_long_list_whole_before_naming_it()
    {
        var names = Names(AuditShown.LongList);
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var one, out var error), error);
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var other, out error), error);
        using (one)
        using (other)
        {
            foreach (var log in new[] { one, other, one, other })
            {
                Assert.True(log.TryAppend(Listing(names), out error), error);
            }
        }

        var entries = Read();
        Assert.Equal([null, null, entries[0].Request, entries[1].Request], entries.Select(entry => entry.Shown!.SameAs));
        Assert.All(entries, entry => Assert.Equal(AuditShown.LongList, entry.Shown!.Items.Count));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
    }

    [Fact]
    public void A_clock_moved_back_a_day_and_forward_again_names_only_a_line_of_its_own_day()
    {
        var names = Names(AuditShown.LongList);
        var clock = new ManualClock(_today);
        Assert.True(AuditLog.TryOpen(LogPath, clock, out var log, out var error), error);
        using (log)
        {
            void Twice()
            {
                Assert.True(log.TryAppend(Listing(names), out var failure), failure);
                Assert.True(log.TryAppend(Listing(names), out failure), failure);
            }

            Twice();
            clock.RewindWallOnly(TimeSpan.FromDays(1));
            Twice();
            clock.AdvanceWallOnly(TimeSpan.FromDays(1));
            Twice();
        }

        var entries = Read();
        Assert.Equal([null, entries[0].Request, null, entries[2].Request, null, entries[4].Request], entries.Select(entry => entry.Shown!.SameAs));
        Assert.All(entries, entry => Assert.Equal(AuditShown.LongList, entry.Shown!.Items.Count));
    }

    /// <summary>The lines are written by then, so a failed read must not turn a recorded release into a refusal.</summary>
    [Fact]
    public void A_file_unreadable_after_the_write_forgets_the_long_lists_and_fails_nothing()
    {
        var names = Names(AuditShown.LongList);
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(_today), out var log, out var error), error);
        using (log)
        using (var unreadable = new UnreadableStream())
        {
            Assert.True(log.TryAppend(Listing(names), out error), error);
            log.RememberLongLists([Listing(names)], "2026-11-15T12:00:00.000Z", unreadable);
            Assert.True(log.TryAppend(Listing(names), out error), error);
        }

        Assert.All(Read(), entry => Assert.Null(entry.Shown!.SameAs));
    }

    [Fact]
    public void A_listing_that_only_locates_an_item_is_no_showing_and_folds_without_a_total()
    {
        var names = Names(AuditShown.LongList);
        AuditRecord Locating() => RequestRecords.Listed(_client, names, ["**"], "session", _vault, locates: true);
        Write(_today.AddDays(-40), Locating(), Locating());
        Write(_today, Release());

        var entries = Read();
        Assert.All(entries.Take(2), entry =>
        {
            Assert.Null(entry.Shown);
            Assert.Equal((AuditShown.LongList, AuditShown.LongList), (entry.Located!.Count, entry.Located.Items.Count));
        });
        Assert.Equal(entries[0].Request, entries[1].Located!.SameAs);

        Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);
        Assert.Equal([new AuditFoldCount(AuditTools.List, AuditDecision.Granted, 2)], Assert.Single(Read(), entry => entry.Summary is not null).Summary!.Counts);
    }

    /// <summary>A search of several vaults has two lines, and is one search that showed what the second says.</summary>
    [Fact]
    public void A_search_and_what_its_answer_named_fold_to_one_search_and_those_items()
    {
        var search = Listing(Names(5)) with { Tool = AuditTools.Find };
        var alone = Listing(Names(4)) with { Tool = AuditTools.Find };
        Write(_today.AddDays(-40), search, RequestRecords.Answered(search, [Names(2)[1].Name.Uuid!]), alone);
        Write(_today, Release());

        var answered = Read()[1];
        Assert.Equal((search.Request, null, 1), (answered.Request, answered.Shown, answered.Answered!.Count));
        Assert.Equal([Names(2)[1].Name.Uuid!], answered.Answered.Items);

        Assert.Equal(AuditCompactionOutcome.Compacted, Compact().Outcome);
        Assert.Equal([new AuditFoldCount(AuditTools.Find, AuditDecision.Granted, 2, 5)], Assert.Single(Read(), entry => entry.Summary is not null).Summary!.Counts);
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath, checkpoints: _key).Verdict);
    }

    /// <summary>An item too large for a message is sent as its handle alone, so its links reach nobody.</summary>
    [Fact]
    public void An_item_too_large_to_send_records_no_link()
    {
        var names = Names(2);
        var found = new FoundAccess(new IndexedEntry(names[0], ItemKind.None, null, null), [new AccessLink(names[1].Name, "example.com", [])]);

        Assert.Equal(2, RequestRecords.Found(_client, new AccessQuery("a"), [found], ["**"], null, _vault).Shown!.Count);
        Assert.Equal([names[0].Name.Uuid!], RequestRecords.Found(_client, new AccessQuery("a"), [found with { IsTooLarge = true }], ["**"], null, _vault).Shown!.Items);
    }

    [Theory]
    [InlineData(AuditMethod.Picked, AuditDeciderKind.Person)]
    [InlineData(AuditMethod.Continued, AuditDeciderKind.Person)]
    [InlineData(AuditMethod.NameDenied, AuditDeciderKind.Rule)]
    public void A_click_in_the_page_and_an_earlier_denial_are_named_as_what_settled_a_request(AuditMethod method, AuditDeciderKind by)
    {
        Write(_today, Release() with { Method = method });

        Assert.Equal(by, Assert.Single(Read()).Decided!.By);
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
    public void A_rule_is_named_by_its_ID_which_stays_in_its_member()
    {
        var hostile = "secrets\"},\"shown\":{\"count\":9}\n" + new string('x', 400);
        Write(_today, Release() with { Decided = AuditDecider.OfRule("rule-7f3a") }, Release() with { Decided = AuditDecider.OfRule(hostile) }, Release());

        var entries = Read();
        Assert.Equal(new AuditDecider(AuditDeciderKind.Rule, "rule-7f3a"), entries[0].Decided);
        Assert.Equal(AuditDeciderKind.Rule, entries[1].Decided!.By);
        Assert.InRange(entries[1].Decided!.Rule!.Length, 1, AuditDecider.TextLength);
        Assert.DoesNotContain('\n', entries[1].Decided!.Rule!);
        Assert.Equal(AuditDecider.Person, entries[2].Decided);
        Assert.All(entries, entry => Assert.Null(entry.Shown));
        Assert.Equal(3, Lines().Length);
    }

    /// <summary>A person's 200 searches a day of five items each, for the 30 days they are kept, stay a few megabytes.</summary>
    [Fact]
    public void A_searchs_line_stays_small()
    {
        var names = Names(AccessQuery.MaximumResults);
        FoundAccess Item(ListedEntry entry) => new(new IndexedEntry(entry, ItemKind.Login, null, null), []);
        Write(
            _today,
            RequestRecords.Found(_client, new AccessQuery("stripe"), [.. names.Take(5).Select(Item)], ["**"], "0123456789abcdef", _vault),
            RequestRecords.Found(_client, new AccessQuery("stripe"), [.. names.Select(Item)], ["**"], "0123456789abcdef", _vault));

        Assert.InRange(Lines()[0].Length, 1, 1_000);
        Assert.InRange(Lines()[1].Length, 1, 1_700);
        Assert.InRange(AccessQuery.MaximumResults * (1 + AccessQuery.MaximumLinks), 1, AuditShown.LongList - 1);
    }

    private static ListedEntry[] Names(int count) =>
        [.. Enumerable.Range(1, count).Select(each => new ListedEntry(new EntryName("work", $"item {each}") { Uuid = each.ToString("X32", CultureInfo.InvariantCulture) }, ["password"], []) { Item = each.ToString("X32", CultureInfo.InvariantCulture) })];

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

    private sealed class UnreadableStream : MemoryStream
    {
        public override long Length => throw new IOException("the disk went away");
    }
}
