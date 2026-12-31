using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Cli.Styling;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste log</c> is the command an operator reaches for when something already looks wrong, so
/// what it does when the log is missing, filtered, or edited matters more than what it does when
/// everything is fine.
/// </summary>
/// <remarks>
/// Records are written through the real <see cref="AuditLog"/> rather than by writing lines by hand:
/// a table built from a file this suite composed itself would prove nothing about the file the
/// bridge actually writes, and the chain assertions would be checking their own arithmetic.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class LogVerbTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly string _escape = "\u001b[31mred";

    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    private string LogPath => Path.Combine(_cli.Directory, ".keypaste", "audit.jsonl");

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static AuditRecord Record(
        string client,
        string entry,
        AuditDecision decision,
        AuditMethod method) => new()
        {
            Tool = "request_credential",
            Client = new AuditClient(AuditActor.Agent, client, "1.0", client),
            Args = AuditArgs.ForCredentialRequest(entry, "password", "deploy the billing service"),
            Decision = decision,
            Method = method,
            Reason = decision == AuditDecision.Granted ? "a person approved this request" : "nobody was asked",
            Exposure = ["env/**"],
        };

    /// <summary>Writes records at a chosen moment, through the real writer.</summary>
    private void Write(DateTimeOffset at, params AuditRecord[] records)
    {
        _cli.Environment[KeypasteHome.EnvironmentVariable] = Path.Combine(_cli.Directory, ".keypaste");

        Assert.True(AuditLog.TryOpen(LogPath, new FixedClock(at), out var log, out var error), error);

        using (log)
        {
            foreach (var record in records)
            {
                Assert.True(log.TryAppend(record, out var appendError), appendError);
            }
        }
    }

    private void Seed() => Write(
        new DateTimeOffset(2026, 7, 26, 14, 0, 0, TimeSpan.Zero),
        Record("claude-code", "env/dev/STRIPE_KEY", AuditDecision.Granted, AuditMethod.Prompt),
        Record("claude-desktop", "env/dev/DB_URL", AuditDecision.Denied, AuditMethod.OutOfScope));

    private void Tamper()
    {
        var text = File.ReadAllText(LogPath);
        File.WriteAllText(
            LogPath,
            text.Replace("\"decision\":\"denied\"", "\"decision\":\"granted\"", StringComparison.Ordinal));
    }

    /// <summary>
    /// A machine no agent has used has an empty answer, not an error. The same absence is an error
    /// for <c>verify</c>, and the difference is deliberate.
    /// </summary>
    [Fact]
    public void WithNoLogYet_ItSaysSoAndSucceeds()
    {
        _cli.Environment[KeypasteHome.EnvironmentVariable] = Path.Combine(_cli.Directory, ".keypaste");

        _cli.AssertExit(ExitCode.Success, _cli.Run("log"));
        Assert.Contains("No audit log at", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTableNamesTheClientTheEntryTheDecisionAndTheMethod()
    {
        Seed();

        _cli.AssertExit(ExitCode.Success, _cli.Run("log"));

        Assert.Contains("2026-07-26 14:00:00", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("claude-code", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("env/dev/STRIPE_KEY", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("granted", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("prompt", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("2 records", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void DeniedShowsOnlyTheRefusals_AndSaysThatItIsFiltered()
    {
        Seed();

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--denied"));

        Assert.Contains("env/dev/DB_URL", _cli.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("STRIPE_KEY", _cli.Out, StringComparison.Ordinal);

        // A filtered view that looked like the whole log would be a view that can prove anything.
        Assert.Contains("1 record of 2", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("refused calls only", _cli.Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// A substring, and case-insensitive. Exact matching would let somebody type <c>claude</c>, see
    /// an empty table, and conclude nothing happened.
    /// </summary>
    [Fact]
    public void ClientMatchesPartOfTheName()
    {
        Seed();

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--agent", "DESKTOP"));

        Assert.Contains("env/dev/DB_URL", _cli.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("STRIPE_KEY", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void SinceTakesASpanAndCutsAtIt()
    {
        _cli.Clock.Now = new DateTimeOffset(2026, 7, 26, 15, 0, 0, TimeSpan.Zero);

        Write(
            new DateTimeOffset(2026, 7, 20, 9, 0, 0, TimeSpan.Zero),
            Record("claude-code", "env/dev/OLD_KEY", AuditDecision.Granted, AuditMethod.Prompt));

        Write(
            new DateTimeOffset(2026, 7, 26, 14, 30, 0, TimeSpan.Zero),
            Record("claude-code", "env/dev/NEW_KEY", AuditDecision.Granted, AuditMethod.Prompt));

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--since", "2h"));

        Assert.Contains("NEW_KEY", _cli.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("OLD_KEY", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void SinceAlsoTakesADate()
    {
        _cli.Clock.Now = new DateTimeOffset(2026, 7, 26, 15, 0, 0, TimeSpan.Zero);

        Write(
            new DateTimeOffset(2026, 7, 20, 9, 0, 0, TimeSpan.Zero),
            Record("claude-code", "env/dev/OLD_KEY", AuditDecision.Granted, AuditMethod.Prompt));

        Write(
            new DateTimeOffset(2026, 7, 26, 14, 30, 0, TimeSpan.Zero),
            Record("claude-code", "env/dev/NEW_KEY", AuditDecision.Granted, AuditMethod.Prompt));

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--since", "2026-07-25"));

        Assert.Contains("NEW_KEY", _cli.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("OLD_KEY", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void ASinceThatIsNotAMoment_IsAUsageError()
    {
        Seed();

        _cli.AssertExit(ExitCode.UsageError, _cli.Run("log", "--since", "last tuesday"));
        Assert.Contains("is not a moment", _cli.Err, StringComparison.Ordinal);
    }

    /// <summary><c>--client</c>, the 1.0.0 spelling of <c>--agent</c>, still filters through 1.x, saying once what replaced it.</summary>
    [Fact]
    public void TheOldClientSpelling_StillFilters_WithANotice()
    {
        Seed();

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--client", "DESKTOP"));

        Assert.Contains("env/dev/DB_URL", _cli.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("STRIPE_KEY", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("keypaste log: --client is now --agent; --client keeps working until keypaste 2.0", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void AFilterThatMatchesNothing_SaysSoRatherThanPrintingNothing()
    {
        Seed();

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--agent", "nobody"));
        Assert.Contains("No records matched", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownOption_IsAUsageError()
    {
        Seed();

        _cli.AssertExit(ExitCode.UsageError, _cli.Run("log", "--everything"));
        Assert.Contains("keypaste log:", _cli.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// Text an agent or a vault chose reaches a terminal here, so it arrives with its mechanism
    /// removed (THREATS.md T-1 and T-2).
    /// </summary>
    /// <remarks>
    /// The escape is planted in the two fields that reach the reader intact — the name a client
    /// asserts, which nothing sanitizes on the way in, and an <c>entry</c> built directly rather
    /// than through <see cref="AuditArgs.ForCredentialRequest"/>. Planting it somewhere the writer
    /// already scrubs would test the writer twice and the reader not at all.
    /// </remarks>
    [Fact]
    public void AnEscapeSequenceInARecord_ReachesTheTerminalInert()
    {
        Write(
            new DateTimeOffset(2026, 7, 26, 14, 0, 0, TimeSpan.Zero),
            new AuditRecord
            {
                Tool = "request_credential",
                Client = new AuditClient(AuditActor.Agent, _escape, "1.0", null),
                Args = new AuditArgs { Entry = _escape, Field = "password" },
                Decision = AuditDecision.Denied,
                Method = AuditMethod.OutOfScope,
                Reason = "outside the exposure",
                Exposure = ["env/**"],
            });

        _cli.AssertExit(ExitCode.Success, _cli.Run("log"));

        Assert.DoesNotContain("\u001b", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("31mred", _cli.Out, StringComparison.Ordinal);
    }

    /// <summary>A browser fill the person picked in the page lists as <c>picked</c>, beside a line an earlier keypaste wrote, and both verify.</summary>
    [Fact]
    public void A_picked_fill_and_an_earlier_unallow_line_list_and_verify()
    {
        var browser = Keypaste.Core.Browser.BrowserIdentity.ChromeWebStore;
        var removal = RequestRecords.Browser(browser, "laptop", BrowserAct.Remove, AuditDecision.Granted, AuditMethod.Removed, "the person asked to be asked again before filling an item on https://github.com:443", "session-one", null);
        Write(
            new DateTimeOffset(2026, 7, 26, 14, 0, 0, TimeSpan.Zero),
            removal with { Args = removal.Args with { Field = "unallow" } },
            RequestRecords.BrowserFill(browser, "laptop", new EntryName("web", "GitHub"), "https://github.com:443", AuditDecision.Granted, AuditMethod.Picked, "the person picked it in the page's list", "session-one", null));

        _cli.AssertExit(ExitCode.Success, _cli.Run("log"));
        Assert.Contains("picked", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("removed", _cli.Out, StringComparison.Ordinal);

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "verify"));
        Assert.Contains("2 records verified", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyOnAnUntouchedLog_Succeeds()
    {
        Seed();

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "verify"));

        Assert.Contains("2 records verified", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("Latest: seq 2, hash ", _cli.Out, StringComparison.Ordinal);

        // Said on green as well as on red: a check that over-claims when it passes is as useless as
        // one that cries wolf when it fails.
        Assert.Contains("Everything up to the vault's last save is protected", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyOnAnEditedLog_FailsLoudly()
    {
        Seed();
        Tamper();

        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log", "verify"));

        Assert.Contains("THE CHAIN IS BROKEN", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("its own bytes have changed", _cli.Out, StringComparison.Ordinal);
        Assert.Contains(_cli.ConsoleStyle.Alarms, a => a.Contains("tampered", StringComparison.Ordinal));
        Assert.All(_cli.ConsoleStyle.AlarmTones, tone => Assert.Equal(Tone.Danger, tone));
    }

    [Fact]
    public void Verify_json_is_one_object_with_the_verdict_and_keeps_the_exit_code()
    {
        Seed();

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "verify", "--json"));

        using (var intact = JsonDocument.Parse(_cli.Out))
        {
            Assert.Equal("intact", intact.RootElement.GetProperty("verdict").GetString());
            Assert.False(intact.RootElement.GetProperty("tampered").GetBoolean());
            Assert.True(intact.RootElement.GetProperty("records").GetInt32() > 0);
            Assert.Equal(64, intact.RootElement.GetProperty("latest_hash").GetString()!.Length);
        }

        Tamper();
        _cli.Stdout.GetStringBuilder().Clear();

        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log", "verify", "--json"));

        using var broken = JsonDocument.Parse(_cli.Out);
        Assert.Equal("broken", broken.RootElement.GetProperty("verdict").GetString());
        Assert.True(broken.RootElement.GetProperty("tampered").GetBoolean());
        Assert.Contains(broken.RootElement.GetProperty("findings").EnumerateArray(), finding => finding.GetProperty("breaks_chain").GetBoolean());
    }

    /// <summary>
    /// The table is still printed. Refusing to show an edited log would hand whoever edited it a way
    /// to make the record unreadable, which is a worse outcome than showing it with an alarm on it.
    /// </summary>
    [Fact]
    public void ListingAnEditedLog_StillShowsItAndStillFails()
    {
        Seed();
        Tamper();

        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log"));

        Assert.Contains("env/dev/DB_URL", _cli.Out, StringComparison.Ordinal);
        Assert.Contains(_cli.ConsoleStyle.Alarms, a => a.Contains("tampered", StringComparison.Ordinal));
    }

    /// <summary>
    /// Verifying nothing is not an answer, and a script that read exit 0 from a missing file as
    /// "the log is intact" would be taking a reassurance out of an absence.
    /// </summary>
    [Fact]
    public void VerifyWithNoLog_IsNotFound()
    {
        _cli.Environment[KeypasteHome.EnvironmentVariable] = Path.Combine(_cli.Directory, ".keypaste");

        _cli.AssertExit(ExitCode.NotFound, _cli.Run("log", "verify"));
        Assert.Contains("nothing was checked", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyWithoutTheVault_SaysTheSignaturesWereNotChecked()
    {
        SeedSigned(signedWith: null, anchored: false);

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "verify"));

        Assert.Contains("Signatures not checked: --checkpoints opens the vault to check its lines, checkpoints and anchor.", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyWithTheVault_ChecksTheSignedLinesAndTheAnchor()
    {
        SeedSigned(signedWith: null, anchored: true);
        _cli.Prompt.Enqueue(_master);

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "verify", "--checkpoints", "--vault", _cli.VaultPath));

        Assert.Contains("Signed: 2 records by this vault's key.", _cli.Out, StringComparison.Ordinal);
        Assert.Contains(AuditText.Kept(AuditAnchorCheck.Holds), _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void ALineTheVaultsKeyDidNotSign_FailsVerify()
    {
        SeedSigned(signedWith: RandomNumberGenerator.GetBytes(32), anchored: false);
        _cli.Prompt.Enqueue(_master);

        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log", "verify", "--checkpoints", "--vault", _cli.VaultPath));

        Assert.Contains(AuditText.Describe(AuditChainFault.Forged), _cli.Out, StringComparison.Ordinal);
    }

    /// <summary>The vault's anchor catches a log cut short or deleted, without the app (T-5).</summary>
    [Fact]
    public void VerifyWithTheVault_FailsALogCutBelowItsAnchor_AndADeletedOne()
    {
        SeedSigned(signedWith: null, anchored: true);
        var lines = File.ReadAllText(LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        File.WriteAllText(LogPath, lines[0] + "\n");

        _cli.Prompt.Enqueue(_master);
        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log", "verify", "--checkpoints", "--vault", _cli.VaultPath));
        Assert.Contains(AuditText.Kept(AuditAnchorCheck.Shortened), _cli.Out, StringComparison.Ordinal);

        File.Delete(LogPath);

        _cli.Prompt.Enqueue(_master);
        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log", "verify", "--checkpoints", "--vault", _cli.VaultPath));
        Assert.Contains(AuditText.Kept(AuditAnchorCheck.Missing), _cli.Out, StringComparison.Ordinal);
    }

    /// <summary>Accepting keeps the log in use as the vault's anchor after a failed check, so the next check passes.</summary>
    [Fact]
    public void VerifyWithTheVault_Accept_KeepsThisLogAsTheAnchor()
    {
        SeedSigned(signedWith: null, anchored: true);
        var lines = File.ReadAllText(LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        File.WriteAllText(LogPath, lines[0] + "\n");

        _cli.Prompt.Enqueue(_master);
        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "verify", "--checkpoints", "--accept", "--vault", _cli.VaultPath));
        Assert.Contains("now keeps this log's latest record as its anchor", _cli.Out, StringComparison.Ordinal);

        _cli.Prompt.Enqueue(_master);
        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "verify", "--checkpoints", "--vault", _cli.VaultPath));
    }

    /// <summary>Two records about the vault, signed with <paramref name="signedWith"/> or else the key the vault holds, and the vault's anchor when <paramref name="anchored"/>.</summary>
    private void SeedSigned(byte[]? signedWith, bool anchored)
    {
        _cli.Environment[KeypasteHome.EnvironmentVariable] = Path.Combine(_cli.Directory, ".keypaste");
        _cli.SeedVault(_master);
        var held = RandomNumberGenerator.GetBytes(32);
        var home = Path.Combine(_cli.Directory, ".keypaste");
        var identity = VaultIdentity.Of(home, _cli.VaultPath);
        var key = new AuditCheckpointKey(signedWith ?? held, identity.Key);

        using (AuditSigners.Register(LogPath, identity.Key, () => key with { Key = (byte[])key.Key.Clone() }))
        {
            Write(
                new DateTimeOffset(2026, 7, 26, 14, 0, 0, TimeSpan.Zero),
                Record("claude-code", "env/dev/STRIPE_KEY", AuditDecision.Granted, AuditMethod.Prompt) with { Vault = identity.Key },
                Record("claude-desktop", "env/dev/DB_URL", AuditDecision.Denied, AuditMethod.OutOfScope) with { Vault = identity.Key });
        }

        using var vault = ClaimedVault.Open(_cli.VaultPath, _master);
        Assert.True(vault.WriteRecord(new EntryName(ReservedGroups.Keys, AuditCheckpoint.KeyTitle), AcafIds.Agent, AuditCheckpoint.KeyField, Convert.ToBase64String(held)));

        if (anchored)
        {
            Assert.Equal(AuditAnchorCheck.None, AuditAnchor.Write(vault, home, LogPath, acknowledged: false, out var moved));
            Assert.True(moved);
        }

        vault.Save();
    }

    /// <summary>
    /// The anchor, which is the only thing that can catch a truncation: records deleted from the end
    /// leave a chain that is internally perfect (THREATS.md T-5).
    /// </summary>
    [Fact]
    public void AnAnchorThatIsStillThere_Passes_AndOneThatIsGone_Fails()
    {
        Seed();

        var report = AuditChainVerifier.Verify(LogPath);
        var anchor = report.LatestHash;

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "verify", "--expect", anchor));
        Assert.Contains("is here, and it verifies", _cli.Out, StringComparison.Ordinal);

        // Truncation: the last record is removed and everything left still verifies perfectly.
        var lines = File.ReadAllText(LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        File.WriteAllText(LogPath, lines[0] + "\n");

        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);

        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log", "verify", "--expect", anchor));
        Assert.Contains("NOT IN THIS FILE", _cli.Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// A forged record that claims to predate the chain is rendered, because it parses — so it is
    /// marked, and the chain calls it what it is.
    /// </summary>
    /// <remarks>
    /// Inserting an unverifiable record is the one way to add a line without breaking a link, since
    /// nothing before or after it changes. What stops it being a way to write history is that no
    /// release of keypaste wrote a v1 record, and that the table says which rows the chain
    /// does not vouch for.
    /// </remarks>
    [Fact]
    public void AForgedRecordInsertedMidFile_IsMarkedAndBreaksTheChain()
    {
        Seed();

        var lines = File.ReadAllText(LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        lines.Insert(
            1,
            "{\"v\":1,\"ts\":\"2026-07-26T14:10:00.000Z\",\"seq\":9,\"pid\":1,"
            + "\"client\":{\"label\":\"claude-code\"},\"tool\":\"request_credential\","
            + "\"args\":{\"entry\":\"env/prod/PAYROLL_DB\"},\"decision\":\"granted\",\"method\":\"prompt\"}");

        File.WriteAllText(LogPath, string.Join('\n', lines) + "\n");

        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log"));

        // Shown, because hiding it would be worse - but never as a record the chain stands behind.
        Assert.Contains("env/prod/PAYROLL_DB", _cli.Out, StringComparison.Ordinal);
        Assert.Contains($"{AuditText.UnverifiedMark}  the hash chain does not vouch", _cli.Out, StringComparison.Ordinal);

        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log", "verify"));
        Assert.Contains("it is not a record keypaste wrote", _cli.Out, StringComparison.Ordinal);

        _cli.Stdout.GetStringBuilder().Clear();
        _cli.AssertExit(ExitCode.TamperDetected, _cli.Run("log", "--json"));
        using var document = System.Text.Json.JsonDocument.Parse(_cli.Out);
        var records = document.RootElement.EnumerateArray().ToList();
        var forged = Assert.Single(records, record => record.GetProperty("entry").GetString() == "env/prod/PAYROLL_DB");
        Assert.False(forged.GetProperty("verified").GetBoolean());
        Assert.True(records[0].GetProperty("verified").GetBoolean());
    }

    /// <summary>
    /// A genuinely interrupted write is forgiven, even though the last line is examined rather than
    /// skipped.
    /// </summary>
    [Fact]
    public void AGenuinelyInterruptedWrite_IsStillForgiven()
    {
        Seed();
        File.AppendAllText(LogPath, "{\"v\":2,\"ts\":\"2026-07-26T14:03:1");

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "verify"));
        Assert.Contains("interrupted write", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExpectThatIsNotAHash_IsAUsageError()
    {
        Seed();

        _cli.AssertExit(ExitCode.UsageError, _cli.Run("log", "verify", "--expect", "probably"));
        Assert.Contains("64 lowercase hex", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void HelpNamesBothFormsAndTheTamperExitCode()
    {
        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--help"));

        Assert.Contains("  verify ", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("--denied", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("a broken chain exits 5", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Log_Json_FollowsTheFilters()
    {
        Seed();

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--denied", "--json"));

        Assert.Single(_cli.Out.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var document = System.Text.Json.JsonDocument.Parse(_cli.Out);
        var record = Assert.Single(document.RootElement.EnumerateArray());
        Assert.Equal(2, record.GetProperty("line").GetInt32());
        Assert.StartsWith("2026-07-26T14:00:00", record.GetProperty("time").GetString(), StringComparison.Ordinal);
        Assert.Equal("request_credential", record.GetProperty("tool").GetString());
        Assert.Equal("claude-desktop", record.GetProperty("label").GetString());
        Assert.Equal("env/dev/DB_URL", record.GetProperty("entry").GetString());
        Assert.Equal("password", record.GetProperty("field").GetString());
        Assert.Equal("denied", record.GetProperty("decision").GetString());
        Assert.Equal("nobody was asked", record.GetProperty("reason").GetString());
        Assert.True(record.TryGetProperty("method", out _));
        Assert.True(record.TryGetProperty("session", out _));
        Assert.True(record.GetProperty("verified").GetBoolean());

        _cli.Stdout.GetStringBuilder().Clear();
        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--agent", "nobody-like-this", "--json"));
        Assert.Equal("[]" + Environment.NewLine, _cli.Out);
    }

    [Fact]
    public void A_get_records_the_kept_id_in_the_log_and_leaves_it_out_of_the_value()
    {
        _cli.Environment[KeypasteHome.EnvironmentVariable] = _cli.Directory;
        _cli.SeedVault(_master, ("work/mail", "sample"));
        var identity = VaultIdentity.Of(_cli.Directory, _cli.VaultPath);
        string id;
        using (var vault = ClaimedVault.Open(_cli.VaultPath, _master))
        {
            TestRules.Keep(vault, rules => rules with { Sentences = LinkedAccess.Read(vault, identity, rules.Sentences).Sentences });
            Assert.True(AgentRulesFile.For(_cli.Directory, identity).TryRead(out var kept, out var problem), problem);
            id = Assert.Single(kept.Sentences.Vaults).Id;
        }

        _cli.Prompt.Enqueue(_master);
        _cli.AssertExit(ExitCode.Success, _cli.Run("get", "work/mail", "--vault", _cli.VaultPath, "--reveal", "--json"));
        Assert.Contains("sample", _cli.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(id, _cli.Out, StringComparison.Ordinal);
        _cli.ResetOutput();

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--json"));
        var line = Assert.Single(JsonElement.Parse(_cli.Out).EnumerateArray());
        Assert.Equal(identity.Key, line.GetProperty("vault").GetString());
        Assert.Equal(id, line.GetProperty("vault_id").GetString());
    }

    [Fact]
    public void Log_Json_CarriesEntriesCommandAndVault()
    {
        Write(
            new DateTimeOffset(2026, 7, 26, 14, 0, 0, TimeSpan.Zero),
            Record("claude-code", "env/acme", AuditDecision.Granted, AuditMethod.Prompt) with
            {
                Tool = "run",
                Vault = "0123456789abcdef",
                Entries = ["env/acme/DATABASE_URL", "env/acme/TOKEN"],
                Command = "npm run migrate",
            },
            Record("claude-desktop", "env/dev/DB_URL", AuditDecision.Denied, AuditMethod.OutOfScope));

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--json"));

        using var document = System.Text.Json.JsonDocument.Parse(_cli.Out);
        var records = document.RootElement.EnumerateArray().ToList();
        Assert.Equal("0123456789abcdef", records[0].GetProperty("vault").GetString());
        Assert.False(records[0].TryGetProperty("vault_id", out _));
        Assert.Equal(["env/acme/DATABASE_URL", "env/acme/TOKEN"], records[0].GetProperty("entries").EnumerateArray().Select(entry => entry.GetString()));
        Assert.Equal("npm run migrate", records[0].GetProperty("command").GetString());
        Assert.Equal(string.Empty, records[1].GetProperty("vault").GetString());
        Assert.False(records[1].TryGetProperty("vault_id", out _));
        Assert.Equal(0, records[1].GetProperty("entries").GetArrayLength());
    }

    // Show the source vault in the table and JSON so a run that used a file from another vault can be traced.
    [Fact]
    public void Log_names_the_vault_a_run_was_released_from_when_it_is_not_the_one_asked()
    {
        Write(
            new DateTimeOffset(2026, 7, 26, 14, 0, 0, TimeSpan.Zero),
            Record("keypaste run --session", "env/acme/dev", AuditDecision.Granted, AuditMethod.Prompt) with
            {
                Tool = "run",
                Vault = "0123456789abcdef",
                ReleasedFrom = "fedcba9876543210",
            },
            Record("claude-desktop", "env/dev/DB_URL", AuditDecision.Denied, AuditMethod.OutOfScope));

        _cli.AssertExit(ExitCode.Success, _cli.Run("log"));
        Assert.Contains("(from vault fedcba9876543210)", _cli.Out, StringComparison.Ordinal);

        _cli.Stdout.GetStringBuilder().Clear();
        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--json"));

        using var document = System.Text.Json.JsonDocument.Parse(_cli.Out);
        var records = document.RootElement.EnumerateArray().ToList();
        Assert.Equal("fedcba9876543210", records[0].GetProperty("released_from").GetString());
        Assert.Equal(string.Empty, records[1].GetProperty("released_from").GetString());
    }

    [Fact]
    public void Log_Json_ListsEachLine()
    {
        Write(
            new DateTimeOffset(2026, 7, 26, 14, 0, 0, TimeSpan.Zero),
            Record("claude-code", "env/dev/STRIPE_KEY", AuditDecision.Granted, AuditMethod.Prompt),
            Record("claude-desktop", "env/dev/DB_URL", AuditDecision.Denied, AuditMethod.OutOfScope));

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--json"));

        using var document = System.Text.Json.JsonDocument.Parse(_cli.Out);
        Assert.Equal(2, document.RootElement.GetArrayLength());
    }

    /// <summary>Output longer than the chunk <c>--json</c> writes in is still one line holding one array, in file order.</summary>
    [Fact]
    public void Log_Json_LongerThanOneChunk_IsOneArrayInOrder()
    {
        const int count = 600;
        static string Key(int index) => "env/dev/KEY_" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);

        Write(
            new DateTimeOffset(2026, 7, 26, 14, 0, 0, TimeSpan.Zero),
            [.. Enumerable.Range(1, count).Select(index =>
                Record("claude-code", Key(index), AuditDecision.Granted, AuditMethod.Prompt))]);

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--json"));

        Assert.True(_cli.Out.Length > 64 * 1024, $"only {_cli.Out.Length} characters, too few to span a chunk");
        Assert.Single(_cli.Out.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var document = System.Text.Json.JsonDocument.Parse(_cli.Out);
        Assert.Equal(
            Enumerable.Range(1, count).Select(Key),
            document.RootElement.EnumerateArray().Select(record => record.GetProperty("entry").GetString()));
    }

    [Fact]
    public void Log_Json_WithNoLogYet_IsAnEmptyArray()
    {
        _cli.Environment[KeypasteHome.EnvironmentVariable] = Path.Combine(_cli.Directory, ".keypaste");

        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--json"));

        Assert.Equal("[]" + Environment.NewLine, _cli.Out);
    }

    /// <summary>A run's row names its project and stage, never the <c>env/&lt;project&gt;/&lt;stage&gt;</c> group no vault holds.</summary>
    [Fact]
    public void Log_Table_NamesARunsProjectAndStage()
    {
        Write(
            new DateTimeOffset(2026, 7, 27, 9, 57, 42, TimeSpan.Zero),
            Record("claude-code", "env/acme", AuditDecision.Granted, AuditMethod.Prompt) with { Tool = "run" },
            Record("claude-code", "env/acme/staging", AuditDecision.Granted, AuditMethod.Prompt) with { Tool = "run" });

        _cli.AssertExit(ExitCode.Success, _cli.Run("log"));

        Assert.Contains("acme · dev", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("acme · staging", _cli.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("env/acme", _cli.Out, StringComparison.Ordinal);
    }

    /// <summary>The table the verify-demo pages paste: its header row and its two-space gutter.</summary>
    [Fact]
    public void Log_Table_IsUnchanged()
    {
        Write(
            new DateTimeOffset(2026, 7, 27, 9, 57, 42, TimeSpan.Zero),
            Record("claude-code", "env/demo/STRIPE_KEY", AuditDecision.Granted, AuditMethod.Prompt));

        _cli.AssertExit(ExitCode.Success, _cli.Run("log"));

        var lines = _cli.Out.Split(Environment.NewLine);
        Assert.Contains("  time (UTC)           who                  item                 decision  method", lines);
        Assert.Contains("  2026-07-27 09:57:42  claude-code (agent)  env/demo/STRIPE_KEY  granted   prompt", lines);
        Assert.DoesNotContain("\u001b", _cli.Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// The table and its JSON say who acted as the line records it: an agent by one of keypaste's names, or by the person's, is still
    /// marked an agent, and a rule the person changed is the person's, found by the agent it changed.
    /// </summary>
    [Fact]
    public void Log_says_who_acted_whatever_an_agent_calls_itself_and_finds_a_rule_change_by_its_agent()
    {
        var ended = RequestRecords.AccessChange(new AuditClient(AuditActor.Person, "keypaste", "1.0", null), "cursor", string.Empty, AuditDecision.Granted, AuditMethod.UntilLockedEnded, "removed", null, null);
        ended = ended with { Args = new AuditArgs { Agent = "cursor", Entry = "work/github", Field = "password" } };
        Write(
            new DateTimeOffset(2026, 7, 27, 9, 57, 42, TimeSpan.Zero),
            Record("keypaste app", "env/demo/STRIPE_KEY", AuditDecision.Granted, AuditMethod.Prompt),
            Record("you", "env/demo/STRIPE_KEY", AuditDecision.Granted, AuditMethod.Prompt),
            RequestRecords.AccessChange(new AuditClient(AuditActor.Person, "keypaste app", "1.0", null), "claude-code", string.Empty, AuditDecision.Granted, AuditMethod.RulesChanged, "changed", null, null),
            RequestRecords.AccessChange(new AuditClient(AuditActor.Terminal, RequestRecords.RulesClient, "1.0", null), "cursor", string.Empty, AuditDecision.Denied, AuditMethod.Prompt, "not changed", null, null),
            ended,
            Said(RequestRecords.IsStillTheirs),
            Said(RequestRecords.IsNotTheirs),
            Said(RequestRecords.IsAnyProgram),
            Said(RequestRecords.IsNotAnyProgram));

        _cli.AssertExit(ExitCode.Success, _cli.Run("log"));
        Assert.Equal(
            ["keypaste app (agent)", "you (agent)", "you", "keypaste agents", "you", "you", "you", "you", "you"],
            _cli.Out.Split(Environment.NewLine).Where(line => line.StartsWith("  2026-07-27", StringComparison.Ordinal)).Select(line => line[23..].Split("  ")[0]));

        Assert.Contains("  Changed settings for claude-code  ", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("  Asked to change settings for cursor  ", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("  Always allow ended for cursor, work/github  ", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("  Said codex is still your tool  ", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("  Said codex isn't your tool  ", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("  Let any program using the name codex get what you set  ", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("  Stopped any program using the name codex getting what you set  ", _cli.Out, StringComparison.Ordinal);

        _cli.Stdout.GetStringBuilder().Clear();
        _cli.AssertExit(ExitCode.Success, _cli.Run("log", "--agent", "claude-code", "--json"));
        using var document = System.Text.Json.JsonDocument.Parse(_cli.Out);
        var changed = Assert.Single(document.RootElement.EnumerateArray());
        Assert.Equal(("person", true, "claude-code", "keypaste app"), (changed.GetProperty("actor").GetString(), changed.GetProperty("actor_recorded").GetBoolean(), changed.GetProperty("agent").GetString(), changed.GetProperty("client").GetString()));

        static AuditRecord Said(string reason) =>
            RequestRecords.AccessChange(new AuditClient(AuditActor.Person, "keypaste app", "1.0", null), "codex", string.Empty, AuditDecision.Granted, AuditMethod.RulesChanged, reason, null, null);
    }
}
