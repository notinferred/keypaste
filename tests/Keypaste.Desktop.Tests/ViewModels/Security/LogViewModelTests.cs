using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>
/// What the activity view promises: its rows are the records the core's reader parsed, the sentences about the file
/// are the core's, it needs no vault, and a file the chain cannot vouch for says so.
/// </summary>
/// <remarks>
/// Not one of these unlocks a vault: the audit log is machine state, and every record below was written by a
/// fixture through the real writer with no vault anywhere near it.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class LogViewModelTests : IDisposable
{
    private const string _vault = "0123456789abcdef";
    private static readonly byte[] _vaultKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly TempAuditHome _home = new();

    public void Dispose() => _home.Dispose();

    /// <summary>
    /// The rows are <see cref="AuditReader"/>'s records, newest first, and the status counts the file's records, so
    /// the table cannot drift from what <c>keypaste log</c> reads.
    /// </summary>
    [Fact]
    public void A_log_read_off_the_screens_thread_shows_loading_rows_until_the_read_comes_back()
    {
        Action? posted = null;
        var model = new LogViewModel(_home.Home, post: run => posted = run);

        Assert.True(model.IsReading);
        Assert.False(model.IsEmpty);

        SpinWait.SpinUntil(() => posted is not null, TimeSpan.FromSeconds(10));
        posted!();

        Assert.False(model.IsReading);
    }

    /// <summary>A command that failed to give what it logged writes one more line, and the values are shown once each.</summary>
    [Fact]
    public void Values_a_command_failed_to_give_are_one_row_each()
    {
        AuditRecord Given(string field) => new()
        {
            Tool = AuditTools.Credential,
            Request = "0000000000000001",
            Client = AuditClient.Of(AuditActor.Terminal, "keypaste show", "1.0.0", null),
            Args = new AuditArgs { Entry = "work/GitHub", EntryKind = EntryAddressKind.Path, Field = field },
            Decision = AuditDecision.Granted,
            Method = AuditMethod.MasterPassword,
            Reason = "giving to standard output",
            Vault = _vault,
        };

        var given = new[] { Given("Token"), Given("username") };
        _home.Write([.. given, RequestRecords.TerminalReadsFailed(given)]);

        var model = new LogViewModel(_home.Home);

        Assert.Equal(["Asked for username from GitHub · Failed, may have been given", "Asked for Token from GitHub · Failed, may have been given"], model.Rows.Select(row => row.Sentence));
        Assert.All(model.Rows, row => Assert.Contains("may have been given in part or whole", row.Source.Reason, StringComparison.Ordinal));
    }

    /// <summary>Activity shows the whole home, with today's item names only where the open vault can answer for them.</summary>
    [Fact]
    public void Activity_uses_the_open_vaults_names_across_a_move_and_leaves_the_rest_as_written()
    {
        const string old = "fedcba9876543210";
        var line = new AuditRecord
        {
            Tool = AuditTools.Credential,
            Client = AuditClient.UnnamedAgent,
            Args = new AuditArgs { Entry = "env/dev/OLD", EntryKind = EntryAddressKind.Path, Item = "00112233445566778899AABBCCDDEEFF" },
            Decision = AuditDecision.Granted,
            Method = AuditMethod.Prompt,
            Reason = TempAuditHome.Reason,
            Vault = _vault,
        };
        ReleasedAuditLog.Append(_home.LogPath, line with { Vault = old }, line);
        _home.Checkpoint(Key(_vaultKey, _vault));
        var before = File.ReadAllBytes(_home.LogPath);
        using var moved = AuditSigners.Register(_home.LogPath, old, () => Key(_vaultKey, old), () => "kept");
        using var other = AuditSigners.Register(_home.LogPath, _vault, () => Key(_vaultKey, _vault), () => "other");
        _home.Write(line with { Vault = old }, line);

        var model = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault),
            names: lines => AuditNames.Read(lines, _vault, _ => "env/dev/NOW", _ => null, "kept"));

        Assert.False(model.IsBroken);
        Assert.Equal(["OLD", "NOW", "NOW", "OLD"], model.Rows.OrderBy(row => row.Source.Line).Select(row => row.Secrets));
        Assert.All(model.Rows, row => Assert.Equal("env/dev/OLD", row.Source.Entry));
        Assert.Equal(before, File.ReadAllBytes(_home.LogPath)[..before.Length]);
    }

    [Fact]
    public void The_rows_are_the_core_readers_records_newest_first()
    {
        _home.Append("env/dev/STRIPE_KEY", "env/prod/GITHUB_TOKEN");

        var model = new LogViewModel(_home.Home);

        Assert.True(AuditReader.TryRead(_home.LogPath, out var entries, out _, out var error), error);

        Assert.Equal(entries.Reverse().Select(entry => (entry.Line, entry.Entry, entry.Method)), model.Rows.Select(row => (row.Source.Line, row.Source.Entry, row.Source.Method)));
        Assert.Equal("GITHUB_TOKEN", model.Rows[0].Secrets);
        Assert.Equal("env/prod", model.Rows[0].WhereInFull);
        Assert.All(model.Rows, row => Assert.True(row.Verified));
        Assert.StartsWith("History intact · 2 entries since ", model.Status, StringComparison.Ordinal);
        Assert.Equal(_home.LogPath, model.LogPath);
        Assert.False(model.HasUnreadableNote);
    }

    /// <summary>Rows run newest first by their full time, whatever order the file has them in, each saying its day.</summary>
    [Fact]
    public void Rows_run_newest_first_by_time_and_each_says_its_day()
    {
        _home.AppendAt(AppClock.Start.AddDays(-1).AddHours(5), "env/dev/YESTERDAY_LATE");
        _home.AppendAt(AppClock.Start.AddHours(-5), "env/dev/TODAY_EARLY");
        _home.AppendAt(AppClock.Start.AddDays(-1), "env/dev/YESTERDAY_EARLY");
        _home.AppendAt(AppClock.Start, "env/dev/TODAY_LATE");

        var model = new LogViewModel(_home.Home, new FixedClock(AppClock.Start.AddHours(1)));

        Assert.Equal(["TODAY_LATE", "TODAY_EARLY", "YESTERDAY_LATE", "YESTERDAY_EARLY"], model.Rows.Select(row => row.Secrets));
        Assert.Equal(["Today", "Today", "Yesterday", "Yesterday"], model.Rows.Select(row => row.Time.Split(' ')[0]));
    }

    /// <summary>A record whose time does not parse goes below every dated one, a later line first, wherever the file has it.</summary>
    [Fact]
    public void Undated_rows_run_last_and_newest_line_first()
    {
        _home.AppendAt(AppClock.Start.AddHours(-2), "env/dev/FIRST");
        _home.AppendAt(AppClock.Start.AddHours(-1), "env/dev/SECOND");
        _home.AppendAt(AppClock.Start, "env/dev/THIRD");
        _home.AppendAt(AppClock.Start.AddHours(1), "env/dev/FOURTH");
        Undate(1, 3);

        var model = new LogViewModel(_home.Home, new FixedClock(AppClock.Start.AddHours(2)));

        Assert.Equal(["FOURTH", "SECOND", "THIRD", "FIRST"], model.Rows.Select(row => row.Secrets));
        Assert.Equal([false, false, true, true], model.Rows.Select(row => row.Source.At is null));
    }

    /// <summary>The status counts every entry and says since when, with nothing narrowed.</summary>
    [Fact]
    public void The_status_says_how_many_entries_and_since_when()
    {
        _home.Append("env/dev/A", "env/dev/B");

        var model = new LogViewModel(_home.Home, new FixedClock(new DateTimeOffset(2026, 7, 29, 10, 0, 0, TimeSpan.Zero)));

        Assert.Equal("History intact · 2 entries since 28 Jul 2026", model.Status);
    }

    /// <summary>All items' menu lists each item the log names, and choosing one keeps that item's entries alone.</summary>
    [Fact]
    public void All_items_lists_each_item_and_narrows_the_log_to_it()
    {
        _home.Append("env/dev/A", "env/dev/B");
        var model = new LogViewModel(_home.Home);

        Assert.Equal([Strings.AllItems, "A", "B"], model.ItemChoices.Select(choice => choice.Label));

        model.Item = model.ItemChoices.Single(choice => choice.Item == "B");

        Assert.Equal("B", Assert.Single(model.Rows).Secrets);
        Assert.Equal("History intact · 1 of 2 entries · B only", model.Status);
    }

    [Fact]
    public void An_absent_log_is_a_sentence_rather_than_an_error()
    {
        var model = new LogViewModel(_home.Home);

        Assert.False(File.Exists(_home.LogPath));
        Assert.Empty(model.Rows);
        Assert.False(model.HasTable);
        Assert.True(model.IsEmpty);
        Assert.False(model.HasNotice);
        Assert.Equal(LogViewModel.NothingYet, model.Message);
        Assert.Null(model.Verdict);
        Assert.False(model.VerifyCommand.CanExecute(null));
    }

    [Fact]
    public void An_empty_log_offers_to_connect_an_AI_tool_where_something_can_take_it_there()
    {
        var opened = false;
        var model = new LogViewModel(_home.Home, connect: () => opened = true);
        var alone = new LogViewModel(_home.Home);

        Assert.True(model.OffersConnect);
        Assert.False(alone.OffersConnect);

        model.ConnectCommand.Press();

        Assert.True(opened);
    }

    /// <summary>A log with records produces the table, and says nothing alarming about an intact one.</summary>
    [Fact]
    public void A_log_with_records_produces_rows()
    {
        _home.Append("env/dev/STRIPE_KEY");

        var model = new LogViewModel(_home.Home);

        Assert.True(model.HasTable);
        Assert.True(model.HasRows);
        Assert.False(model.HasMessage);
        Assert.Equal("STRIPE_KEY", Assert.Single(model.Rows).Secrets);
        Assert.StartsWith("History intact · 1 entry since ", model.Status, StringComparison.Ordinal);
    }

    /// <summary>A record the bridge appends while the window is open shows up on a refresh.</summary>
    [Fact]
    public void Refresh_picks_up_an_appended_record()
    {
        _home.Append("env/dev/STRIPE_KEY");

        var model = new LogViewModel(_home.Home);

        _home.Append("env/prod/GITHUB_TOKEN");
        Assert.Single(model.Rows);

        model.Refresh();

        Assert.Equal(2, model.Rows.Count);
        Assert.Equal("GITHUB_TOKEN", model.Rows[0].Secrets);
    }

    /// <summary>The same, when a person presses the button rather than the code calling the method.</summary>
    [Fact]
    public void The_refresh_command_re_reads_the_file()
    {
        _home.Append("env/dev/STRIPE_KEY");

        var model = new LogViewModel(_home.Home);
        _home.Append("env/prod/GITHUB_TOKEN");

        Assert.True(model.RefreshCommand.CanExecute(null));
        model.RefreshCommand.Press();

        Assert.Equal(2, model.Rows.Count);
    }

    /// <summary>The verdict is on hand from the load, and on screen only when it was asked for.</summary>
    [Fact]
    public void The_verdict_waits_to_be_asked_for()
    {
        _home.Append("env/dev/STRIPE_KEY");

        var model = new LogViewModel(_home.Home);

        Assert.False(model.VerdictShown);
        Assert.NotNull(model.Verdict);
        Assert.True(model.VerifyCommand.CanExecute(null));

        model.VerifyCommand.Press();

        var report = AuditChainVerifier.Verify(_home.LogPath);
        Assert.True(model.VerdictShown);
        Assert.Equal("Activity checked: no edits found in 1 record", model.Verdict!.Headline);
        Assert.False(model.Verdict.HasSentence);
        Assert.Equal(report.LatestHash, model.Verdict.Hash);
        Assert.Equal(LogTone.Ok, model.Verdict.Tone);
        Assert.Equal(_home.LogPath, model.Verdict.Path);
        Assert.DoesNotContain(model.Verdict.Paragraphs, paragraph => paragraph.Contains('\n', StringComparison.Ordinal));

        // The limits wait behind Learn more, and Hide folds the verdict away.
        Assert.False(model.LimitsShown);
        model.LearnMoreCommand.Press();
        Assert.True(model.LimitsShown);
        model.HideVerdictCommand.Press();
        Assert.False(model.VerdictShown);
        Assert.False(model.LimitsShown);
        model.VerifyCommand.Press();

        // It described the file as it was read a moment ago, so a fresh read folds it away.
        model.Refresh();
        Assert.False(model.VerdictShown);
    }

    /// <summary>A file with nothing in it reads as no activity yet, not as a history that holds or a filter that hides.</summary>
    [Fact]
    public void An_empty_file_reads_as_no_activity_yet()
    {
        File.WriteAllText(_home.LogPath, string.Empty);

        var model = new LogViewModel(_home.Home, connect: () => { });

        Assert.True(model.IsEmpty);
        Assert.True(model.OffersConnect);
        Assert.False(model.HasTable);
        Assert.False(model.FilterEmpty);
        Assert.Empty(model.Status);
        Assert.False(model.VerifyCommand.CanExecute(null));
    }

    [Fact]
    public void Verify_checks_the_lines_this_vaults_key_signed_and_shows_an_unsigned_line_as_unsigned()
    {
        _home.AppendSigned(Key(_vaultKey, _vault), "env/dev/STRIPE_KEY");
        _home.Append("env/prod/GITHUB_TOKEN");

        var model = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault));

        Assert.Equal(LogTone.Ok, model.Verdict!.Tone);
        Assert.Contains("Signed: 1 record by this vault's key. Unsigned: 1 record no vault's key signs, written while their vault was locked, before it held a key, by the bridge when the app did not answer, or by keypaste 1.0.0.", model.Verdict.Paragraphs);
        Assert.True(model.Rows[0].Unsigned);
        Assert.Contains(LogRow.UnsignedWords, model.Rows[0].RowName, StringComparison.Ordinal);
        Assert.Contains(LogRow.UnsignedWords, model.Rows[0].Detail, StringComparison.Ordinal);
        Assert.False(model.Rows[1].Unsigned);
    }

    /// <summary>A log keypaste 1.0.0 wrote, with checkpoints only, still verifies: the checkpoint signs the lines before it.</summary>
    [Fact]
    public void A_released_log_with_checkpoints_still_verifies_and_counts_what_follows_its_last_checkpoint_as_unsigned()
    {
        _home.AppendReleased("env/dev/STRIPE_KEY");
        _home.Checkpoint(Key(_vaultKey, _vault));
        _home.AppendReleased("env/prod/GITHUB_TOKEN");

        var model = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault));

        Assert.Equal(LogTone.Ok, model.Verdict!.Tone);
        Assert.Contains("Signed: 0 records by this vault's key. 1 checkpoint from keypaste 1.0.0 found, 1 signed by this vault's key. Unsigned: 1 record no vault's key signs, written while their vault was locked, before it held a key, by the bridge when the app did not answer, or by keypaste 1.0.0.", model.Verdict.Paragraphs);
        Assert.True(model.Rows[0].Unsigned);
        Assert.False(model.Rows[^1].Unsigned);
    }

    [Fact]
    public void A_line_signed_by_another_vault_is_counted_and_not_checked()
    {
        _home.AppendSigned(Key(_vaultKey, "fedcba9876543210"), "env/dev/STRIPE_KEY");

        var model = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault));

        Assert.Equal(LogTone.Ok, model.Verdict!.Tone);
        Assert.Contains("Signed: 0 records by this vault's key. Not checked: 1 record signed by another vault.", model.Verdict.Paragraphs);
        Assert.False(model.Rows[0].Unsigned);
    }

    [Fact]
    public void A_line_this_vaults_key_did_not_sign_breaks_the_chain()
    {
        _home.AppendSigned(Key(new byte[32], _vault), "env/dev/STRIPE_KEY");

        var model = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault));

        Assert.True(model.IsBroken);
        Assert.Equal(LogTone.Danger, model.Verdict!.Tone);
        Assert.Equal("Activity checked: one record was edited", model.Verdict.Headline);
        Assert.Contains(AuditText.Describe(AuditChainFault.Forged), Assert.Single(model.Verdict.Breaks), StringComparison.Ordinal);
    }

    /// <summary>
    /// A cleanup accepts a seal only from the vault that wrote it, unlocked in the same process, so a log another vault sealed is
    /// not cleaned up while that vault is locked, and Activity names the vault to unlock.
    /// </summary>
    [Fact]
    public void A_cleanup_refused_for_another_vaults_seal_names_the_vault_to_unlock()
    {
        const string sealer = "fedcba9876543210";
        SealedBy(sealer);
        string? asked = null;

        var model = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault), cleanupWaitsOn: vault => Task.FromResult((asked = vault) == sealer ? "work.kdbx" : null));

        Assert.Equal(sealer, asked);
        Assert.True(model.HasNotice);
        Assert.Equal(
            "Old lines aren't being cleaned up. The log was last cleaned up by work.kdbx, and only its key can vouch for what it removed. Unlock work.kdbx in the keypaste app to clean the log up.",
            model.Message);
    }

    [Fact]
    public void A_cleanup_waiting_on_a_vault_this_app_does_not_list_says_so()
    {
        SealedBy("fedcba9876543210");

        var model = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault), cleanupWaitsOn: _ => Task.FromResult<string?>(string.Empty));

        Assert.StartsWith("Old lines aren't being cleaned up. The log was last cleaned up by a vault keypaste doesn't list here", model.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_seal_whose_vault_is_unlocked_here_or_this_vaults_own_seal_says_nothing()
    {
        SealedBy("fedcba9876543210");
        var otherUnlocked = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault), cleanupWaitsOn: _ => Task.FromResult<string?>(null));

        Assert.False(otherUnlocked.HasMessage);

        var own = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, "fedcba9876543210"), cleanupWaitsOn: _ => Task.FromResult<string?>("work.kdbx"));

        Assert.False(own.HasMessage);
    }

    /// <summary>An answer that comes after the screen read the log again describes the earlier read, so it is not shown.</summary>
    [Fact]
    public async Task A_late_answer_about_an_earlier_read_is_not_shown()
    {
        SealedBy("fedcba9876543210");
        var first = new TaskCompletionSource<string?>();
        var answers = new Queue<Task<string?>>([first.Task, Task.FromResult<string?>(null)]);

        var model = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault), cleanupWaitsOn: _ => answers.Dequeue());
        model.Refresh();
        first.SetResult("work.kdbx");
        await Task.Yield();

        Assert.False(model.HasMessage);
    }

    /// <summary>The sealing vault is named by the file of whichever known path this home identifies it by.</summary>
    [Fact]
    public void The_sealing_vault_is_named_by_its_file_among_the_paths_known_here()
    {
        var work = Path.Combine(_home.Home, "work.kdbx");
        var sealedBy = VaultIdentity.Of(_home.Home, work).Key;

        Assert.Equal("work.kdbx", LogViewModel.SealerName(_home.Home, [Path.Combine(_home.Home, "personal.kdbx"), work], sealedBy));
        Assert.Equal(string.Empty, LogViewModel.SealerName(_home.Home, [Path.Combine(_home.Home, "personal.kdbx")], sealedBy));
    }

    [Fact]
    public void Without_an_audit_key_no_signature_is_checked_and_Verify_says_so()
    {
        _home.AppendSigned(Key(_vaultKey, _vault), "env/dev/STRIPE_KEY");

        var model = new LogViewModel(_home.Home, checkpointKey: () => null);

        Assert.Equal(LogTone.Ok, model.Verdict!.Tone);
        Assert.Contains("This vault holds no audit key yet, so no signature was checked, its records stay unsigned and the log is not compacted until a save gives it one.", model.Verdict.Paragraphs);
        Assert.Contains(model.Verdict.Paragraphs, paragraph => paragraph.Contains("because no signature was checked", StringComparison.Ordinal));
    }

    /// <summary>Activity warns when a missing or truncated log no longer reaches the vault's last verified checkpoint.</summary>
    [Fact]
    public void A_log_cut_below_the_vaults_anchor_emptied_or_deleted_warns_naming_what_failed()
    {
        _home.AppendSigned(Key(_vaultKey, _vault), "env/dev/STRIPE_KEY", "env/prod/GITHUB_TOKEN", "env/prod/AWS_KEY");
        Assert.True(AuditLog.TryReadLatest(_home.LogPath, out var kept));
        var lines = File.ReadAllText(_home.LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        LogViewModel Unlocked() => new(_home.Home, checkpointKey: () => Key(_vaultKey, _vault), anchor: () => kept);

        var whole = Unlocked();
        Assert.False(whole.IsBroken);
        Assert.Contains(AuditText.Kept(AuditAnchorCheck.Holds), whole.Verdict!.Paragraphs);

        File.WriteAllText(_home.LogPath, string.Join('\n', lines[..2]) + "\n");
        var cut = Unlocked();
        Assert.True(cut.IsBroken);
        Assert.Equal(AuditText.Kept(AuditAnchorCheck.Shortened), cut.Message);
        Assert.Equal("Activity checked: records are missing", cut.Verdict!.Headline);
        Assert.Equal(LogTone.Danger, cut.Verdict.Tone);
        Assert.StartsWith("History missing entries · ", cut.Status, StringComparison.Ordinal);

        File.WriteAllText(_home.LogPath, string.Empty);
        var emptied = Unlocked();
        Assert.True(emptied.IsBroken);
        Assert.Equal(AuditText.Kept(AuditAnchorCheck.Emptied), emptied.Message);

        var acknowledged = 0;
        var keeping = new LogViewModel(_home.Home, checkpointKey: () => Key(_vaultKey, _vault), anchor: () => kept, acknowledge: () => acknowledged++);
        Assert.True(keeping.OffersKeepLog);
        Assert.True(keeping.HasNotice);
        keeping.DismissNoticeCommand.Press();
        Assert.False(keeping.HasNotice);
        Assert.True(keeping.OffersKeepLog);
        Assert.True(keeping.IsBroken);
        Assert.Equal(0, acknowledged);
        keeping.Refresh();
        Assert.True(keeping.HasNotice);
        keeping.KeepThisLogCommand.Press();
        Assert.Equal(1, acknowledged);
        Assert.False(keeping.OffersKeepLog);
        Assert.Equal("The vault's next save keeps this log's latest record as its anchor.", keeping.Message);

        File.Delete(_home.LogPath);
        var deleted = Unlocked();
        Assert.True(deleted.IsBroken);
        Assert.False(deleted.IsEmpty);
        Assert.True(deleted.HasNotice);
        Assert.Equal(AuditText.Kept(AuditAnchorCheck.Missing), deleted.Message);
    }

    /// <summary>
    /// An edited file says so on load in the status, still shows its records, and marks the one where the chain breaks.
    /// </summary>
    /// <remarks>
    /// Saying nothing until somebody pressed a button would let a tampered log look like an untouched one, and
    /// hiding the records would let an attacker make the log unreadable by editing one byte of it.
    /// </remarks>
    /// <summary>An edit in an earlier year names its year, as the log's rows name an earlier year's day.</summary>
    [Fact]
    public void An_edit_in_an_earlier_year_names_its_year()
    {
        _home.Append("env/dev/STRIPE_KEY", "env/prod/GITHUB_TOKEN");
        _home.Alter();
        var written = DateTimeOffset.Now;

        var thisYear = new LogViewModel(_home.Home, new ManualClock(DateTimeOffset.UtcNow) { Zone = TimeZoneInfo.Local });
        var nextYear = new LogViewModel(_home.Home, new ManualClock(DateTimeOffset.UtcNow.AddYears(1)) { Zone = TimeZoneInfo.Local });

        Assert.DoesNotContain(written.Year.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ", thisYear.Status.Split(" · ")[0], StringComparison.Ordinal);
        Assert.Contains(written.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), nextYear.Status.Split(" · ")[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_broken_chain_is_said_without_hiding_the_records()
    {
        _home.Append("env/dev/STRIPE_KEY", "env/prod/GITHUB_TOKEN");
        _home.Alter();

        var model = new LogViewModel(_home.Home);

        Assert.False(model.HasNotice);
        Assert.True(model.IsBroken);
        Assert.True(model.StatusIsEdited);
        Assert.StartsWith("History edited at ", model.Status, StringComparison.Ordinal);
        Assert.Contains(" · 2 entries", model.Status, StringComparison.Ordinal);
        Assert.Equal(2, model.Rows.Count);
        Assert.True(model.Rows[^1].Edited);
        Assert.False(model.Rows[^1].Unchecked);
        Assert.Contains("Edited", model.Rows[^1].RowName, StringComparison.Ordinal);
        Assert.False(model.Rows[0].Edited);
        Assert.Equal(LogTone.Danger, model.Verdict!.Tone);
        Assert.Equal("Activity checked: one record was edited", model.Verdict.Headline);
        Assert.EndsWith("doesn't match what keypaste wrote. The records before it are intact.", model.Verdict.Sentence, StringComparison.Ordinal);
        Assert.Contains(AuditText.Describe(AuditChainFault.Altered), Assert.Single(model.Verdict.Breaks), StringComparison.Ordinal);
        Assert.Contains(model.Verdict.Paragraphs, paragraph => paragraph.Contains("keypaste log verify --expect", StringComparison.Ordinal));
        Assert.True(model.VerifyCommand.CanExecute(null));
    }

    /// <summary>
    /// Agents keeps what agents and tokens asked for, approvals included, You keeps only what the person did
    /// themselves, so the two never share a row; Denied keeps every refusal, and the status says which, with its counts.
    /// </summary>
    [Fact]
    public void Each_filter_keeps_its_records_and_says_so()
    {
        _home.Write(
            Bridge(AuditDecision.Granted, AuditMethod.Prompt, "env/acme-api/dev/DATABASE_URL"),
            Bridge(AuditDecision.Granted, AuditMethod.Automatic, "env/acme-api/dev/REDIS_URL"),
            Bridge(AuditDecision.Denied, AuditMethod.TimedOut, "env/infra/prod/AWS_SECRET_ACCESS_KEY"),
            Bridge(AuditDecision.Denied, AuditMethod.Prompt, "Work/github"),
            new AuditRecord
            {
                Tool = "share",
                Client = new AuditClient(AuditActor.Person, "keypaste share", "1.0.0", null),
                Args = new AuditArgs { Entry = "Work/github", Field = "password" },
                Decision = AuditDecision.Granted,
                Method = AuditMethod.ShareCreated,
                Reason = "share abc: 1 view, expires 2026-07-29T09:12:44Z, to maya@acme.dev",
            });

        var model = new LogViewModel(_home.Home);

        Assert.Equal(5, model.Rows.Count);

        model.Show(LogFilter.Agents);
        Assert.Equal(["github", "AWS_SECRET_ACCESS_KEY", "REDIS_URL", "DATABASE_URL"], model.Rows.Select(row => row.Secrets));
        Assert.DoesNotContain(model.Rows, row => row.Actor == LogRow.You);

        model.Show(LogFilter.You);
        Assert.Equal("github", Assert.Single(model.Rows).Secrets);
        Assert.Equal(LogRow.You, model.Rows[0].Actor);
        Assert.Equal("maya@acme.dev", model.Rows[0].WhereInFull);

        model.Show(LogFilter.Denied);
        Assert.All(model.Rows, row => Assert.True(row.Denied));
        Assert.Equal(["Denied", "No answer"], model.Rows.Select(row => row.Result));
        Assert.Equal("History intact · 2 of 5 entries · refused calls only", model.Status);
        Assert.False(model.FilterEmpty);
    }

    /// <summary>
    /// Agents keeps an agent that calls itself by one of keypaste's names, and leaves out what a terminal, the shell hook and
    /// keypaste itself did, which All keeps; You keeps the rule the person changed.
    /// </summary>
    [Fact]
    public void Each_filter_goes_by_who_acted_and_never_by_a_name()
    {
        _home.Write(
            Bridge(AuditDecision.Granted, AuditMethod.Prompt, "env/acme-api/dev/DATABASE_URL") with { Client = new AuditClient(AuditActor.Agent, "keypaste app", null, null) },
            RequestRecords.AccessChange(new AuditClient(AuditActor.Person, "keypaste app", null, null), "claude-code", string.Empty, AuditDecision.Granted, AuditMethod.RulesChanged, "changed", null, null),
            RequestRecords.AccessChange(new AuditClient(AuditActor.Terminal, RequestRecords.RulesClient, null, null), "claude-code", string.Empty, AuditDecision.Granted, AuditMethod.RulesChanged, "changed", null, null),
            RequestRecords.AccessChange(new AuditClient(AuditActor.Keypaste, "keypaste", null, null), null, string.Empty, AuditDecision.Granted, AuditMethod.RulesChanged, "written again", null, null));
        var model = new LogViewModel(_home.Home);

        Assert.Equal(["keypaste", "keypaste agents", LogRow.You, "keypaste app"], model.Rows.Select(row => row.Actor));
        model.Show(LogFilter.Agents);
        Assert.Equal("DATABASE_URL", Assert.Single(model.Rows).Secrets);
        model.Show(LogFilter.You);
        Assert.Equal("Changed settings for Claude Code", Assert.Single(model.Rows).Action);
    }

    /// <summary>Lines from before lines said who acted, where they can't tell, stay under the filter that listed them: a share and a bundle under You, a pick under Agents, with no mark on any.</summary>
    [Fact]
    public void Earlier_lines_that_cannot_tell_stay_under_the_filter_that_listed_them()
    {
        static string Line(int seq, string client, string tool, string method) =>
            $$"""{"v":2,"ts":"2026-07-26T09:0{{seq}}:00.000Z","seq":{{seq}},"pid":1,"client":{"name":"{{client}}"},"tool":"{{tool}}","args":{"entry":"work/github"},"decision":"granted","method":"{{method}}"}""";

        File.WriteAllLines(
            KeypasteHome.AuditPath(_home.Home),
            [Line(1, "keypaste share", "share", "share-created"), Line(2, "keypaste token bundle", "token bundle", "token"), Line(3, "keypaste run", "pick_variable_item", "prompt")]);
        var model = new LogViewModel(_home.Home);

        Assert.Equal(["keypaste run", "keypaste token bundle", "keypaste share"], model.Rows.Select(row => row.Actor));
        Assert.DoesNotContain(model.Rows, row => row.ByAgent);
        model.Show(LogFilter.You);
        Assert.Equal(["keypaste token bundle", "keypaste share"], model.Rows.Select(row => row.Actor));
        model.Show(LogFilter.Agents);
        Assert.Equal("keypaste run", Assert.Single(model.Rows).Actor);
    }

    /// <summary>
    /// The browser's requests are the person's, in their browser: Your browser keeps them alone, You keeps them with the
    /// person's shares, and Agents never holds one, so an agent's requests are never mixed with the person's autofill.
    /// </summary>
    [Fact]
    public void Your_browser_keeps_the_browsers_requests_and_agents_never_holds_one()
    {
        _home.Write(
            Bridge(AuditDecision.Granted, AuditMethod.Prompt, "env/acme-api/dev/DATABASE_URL"),
            BrowserFill(AuditMethod.Prompt),
            BrowserFill(AuditMethod.Picked),
            new AuditRecord
            {
                Tool = "share",
                Client = new AuditClient(AuditActor.Person, "keypaste share", "1.0.0", null),
                Args = new AuditArgs { Entry = "Work/github", Field = "password" },
                Decision = AuditDecision.Granted,
                Method = AuditMethod.ShareCreated,
                Reason = "share abc: 1 view, expires 2026-07-29T09:12:44Z, to maya@acme.dev",
            });

        var model = new LogViewModel(_home.Home);

        model.Show(LogFilter.Browser);
        Assert.Equal(["Chrome on studio", "Chrome on studio"], model.Rows.Select(row => row.Actor));
        Assert.Equal(["You picked it in the page", Strings.AllowedOnce], model.Rows.Select(row => row.Result));
        Assert.Equal("History intact · 2 of 4 entries · your browser only", model.Status);

        model.Show(LogFilter.Agents);
        Assert.Equal("DATABASE_URL", Assert.Single(model.Rows).Secrets);

        model.Show(LogFilter.You);
        Assert.Equal(3, model.Rows.Count);
        Assert.DoesNotContain(model.Rows, row => row.Actor == "claude-code");
    }

    /// <summary>
    /// A page's lookup is listed under Your browser alone: every other filter hides it and the status says where it is, and a
    /// fill is never hidden.
    /// </summary>
    [Fact]
    public void The_browsers_lookups_are_listed_under_your_browser_alone_and_the_status_says_so()
    {
        _home.Write(
            BrowserLookup("listed 2 login(s) by name, no password, on https://github.com"),
            BrowserFill(AuditMethod.Prompt),
            BrowserLookup("listed 1 login(s) by name, no password, on https://linear.app"),
            Bridge(AuditDecision.Granted, AuditMethod.Prompt, "env/acme-api/dev/DATABASE_URL"));

        var model = new LogViewModel(_home.Home);

        Assert.DoesNotContain(model.Rows, row => row.IsLookup);
        Assert.Equal(["DATABASE_URL", "GitHub · fill"], model.Rows.Select(row => row.Secrets));
        Assert.Equal("History intact · 2 of 4 entries · browser lookups under Your browser", model.Status);

        model.Show(LogFilter.Browser);
        Assert.Equal(["Listed logins by name", "Filled a login", "Listed logins by name"], model.Rows.Select(row => row.Action));
        Assert.Equal("History intact · 3 of 4 entries · your browser only", model.Status);

        model.Show(LogFilter.All);
        Assert.Equal(2, model.Rows.Count);

        model.Show(LogFilter.Agents);
        Assert.Equal("History intact · 1 of 4 entries · agent requests only", model.Status);
    }

    /// <summary>A day of the browser's lookups folded into one line is the browser's and a lookup: listed under Your browser alone.</summary>
    [Fact]
    public void A_folded_browser_day_is_under_your_browser_and_hidden_with_the_lookups()
    {
        _home.Write(
            new AuditRecord
            {
                Tool = AuditTools.Summary,
                Client = new AuditClient(AuditActor.Browser, BrowserIdentity.ChromeWebStore.Id, null, "Chrome on studio"),
                Decision = AuditDecision.Granted,
                Method = AuditMethod.Folded,
                Reason = "the vault's owner folded 14 lookups of one day into this line",
                Vault = _vault,
                Summary = new AuditSummary("2026-06-01", "2026-06-01T09:00:00.000Z", "2026-06-01T17:00:00.000Z", [new AuditFoldCount(AuditTools.Browser, AuditDecision.Granted, 14)], new string('a', 64)),
            },
            BrowserFill(AuditMethod.Picked));

        var model = new LogViewModel(_home.Home);
        Assert.Equal("Filled a login", Assert.Single(model.Rows).Action);

        model.Show(LogFilter.Browser);
        var folded = model.Rows.Single(row => row.Source.Summary is not null);
        Assert.Equal(("Chrome on studio", "14 lookups on 2026-06-01"), (folded.Actor, folded.Subject));

        model.Show(LogFilter.Agents);
        Assert.Empty(model.Rows);
    }

    /// <summary>A log of nothing but lookups offers Show browser lookups, which lists them under Your browser.</summary>
    [Fact]
    public void A_log_of_lookups_alone_offers_them_under_your_browser()
    {
        _home.Write(BrowserLookup("listed 2 login(s) by name, no password, on https://github.com"));

        var model = new LogViewModel(_home.Home);

        Assert.True(model.FilterEmpty);
        Assert.True(model.OffersShowAll);

        Assert.Equal("Show browser lookups", model.ShowWholeLogLabel);
        model.ShowWholeLogCommand.Execute(null);

        Assert.Equal(LogFilter.Browser, model.Who.Filter);
        Assert.True(Assert.Single(model.Rows).IsLookup);
        Assert.False(model.OffersShowAll);
    }

    /// <summary>A lookup the chain cannot vouch for is never hidden, or a line somebody wrote into the log could pass as one unseen.</summary>
    [Fact]
    public void An_edited_lookup_is_listed_while_lookups_are_hidden()
    {
        _home.Write(
            BrowserLookup(TempAuditHome.Reason),
            BrowserLookup("listed 1 login(s) by name, no password, on https://linear.app"));
        _home.Alter();

        var model = new LogViewModel(_home.Home);

        var shown = Assert.Single(model.Rows);
        Assert.True(shown.IsLookup);
        Assert.True(shown.Edited);
    }

    /// <summary>A filter that keeps nothing says so in the table rather than drawing an empty one.</summary>
    [Fact]
    public void A_filter_that_keeps_nothing_says_so()
    {
        _home.Append("env/dev/STRIPE_KEY");

        var model = new LogViewModel(_home.Home);
        model.Show(LogFilter.You);

        Assert.True(model.FilterEmpty);
        Assert.Equal("History intact · 0 of 1 entry · your own actions only", model.Status);
    }

    /// <summary>Gives the records on the 1-based <paramref name="lines"/> a time that does not parse, as a hand edit could.</summary>
    private void Undate(params int[] lines)
    {
        var records = File.ReadAllText(_home.LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        foreach (var line in lines)
        {
            const string Key = "\"ts\":\"";
            var written = records[line - 1];
            var start = written.IndexOf(Key, StringComparison.Ordinal);

            Assert.True(start >= 0, written);
            start += Key.Length;
            records[line - 1] = string.Concat(written.AsSpan(0, start), "sometime", written.AsSpan(written.IndexOf('"', start)));
        }

        File.WriteAllText(_home.LogPath, string.Join('\n', records) + '\n');
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static AuditRecord Bridge(AuditDecision decision, AuditMethod method, string entry) => new()
    {
        Tool = "request_credential",
        Client = new AuditClient(AuditActor.Agent, "claude-code", "1.2.3", null),
        Args = AuditArgs.ForCredentialRequest(entry, "password", "run the migration"),
        Decision = decision,
        Method = method,
        Reason = TempAuditHome.Reason,
    };

    private static AuditRecord BrowserFill(AuditMethod method) =>
        RequestRecords.BrowserFill(BrowserIdentity.ChromeWebStore, "Chrome on studio", new EntryName("Work", "GitHub"), "https://github.com", AuditDecision.Granted, method, "filled", "session-one", _vault);

    private static AuditRecord BrowserLookup(string reason) =>
        RequestRecords.Browser(BrowserIdentity.ChromeWebStore, "Chrome on studio", BrowserAct.List, AuditDecision.Granted, AuditMethod.Exposure, reason, "session-one", _vault);

    /// <summary>Writes a day old enough to remove and one today, and compacts the log under <paramref name="vault"/>'s key, which seals it.</summary>
    private void SealedBy(string vault)
    {
        _home.AppendAt(AppClock.Start.AddDays(-40), "env/dev/OLD_KEY");
        _home.AppendAt(AppClock.Start, "env/dev/STRIPE_KEY");
        var result = AuditCompaction.Compact(_home.LogPath, Key(_vaultKey, vault), AuditRetention.MinimumDays, AppClock.Start, "session");
        Assert.Equal(AuditCompactionOutcome.Compacted, result.Outcome);
    }

    /// <summary>A fresh copy each time, since the screen zeroes the key it was handed once it has checked.</summary>
    private static AuditCheckpointKey Key(byte[] key, string vault) => new([.. key], vault);
}
