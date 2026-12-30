using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keypaste.Core.Audit;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Exercise write failures because the app must refuse any release it cannot record (docs/security-model.md law 3).
/// </summary>
[Trait("Level", "Integration")]
public sealed class AuditLogTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-audit-tests-").FullName;

    private string LogPath => Path.Combine(_directory, "audit.jsonl");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A clock that does not move, so timestamps are assertable.</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static AuditRecord Denial(string tool = "list_entry_names", AuditArgs? args = null) => new()
    {
        Tool = tool,
        Client = new AuditClient(AuditActor.Agent, "claude-code", "1.2.3", "work-laptop"),
        Args = args ?? AuditArgs.None,
        Decision = AuditDecision.Denied,
        Method = AuditMethod.VaultLocked,
        Reason = "the vault is locked",
        Exposure = ["env/**"],
    };

    /// <summary>A denial whose line is exactly <paramref name="bytes"/> long, newline included, given the length of the same denial exposing nothing.</summary>
    private static AuditRecord Sized(int bytes, int unexposed) =>
        Denial() with { Exposure = [new string('x', bytes - unexposed - 2)] };

    /// <summary>Appends the denial exposing nothing and returns its length, newline included.</summary>
    private int Unexposed(AuditLog log)
    {
        Assert.True(log.TryAppend(Denial() with { Exposure = [] }, out var error), error);
        return Lines()[^1].Length + 1;
    }

    private AuditLog Open(DateTimeOffset? now = null)
    {
        var clock = new FixedClock(now ?? new DateTimeOffset(2026, 7, 26, 14, 3, 11, 482, TimeSpan.Zero));
        Assert.True(AuditLog.TryOpen(LogPath, clock, out var log, out var error), error);
        Assert.NotNull(log);
        return log;
    }

    /// <summary>
    /// Reads the log the way a reader has to while a server still holds it open.
    /// </summary>
    /// <remarks>
    /// Not <see cref="File.ReadAllLines(string)"/>: that asks for <see cref="FileShare.Read"/>,
    /// which denies other <em>writers</em>, so on Windows it fails outright while any bridge
    /// has the log open. This is the same constraint <c>keypaste log</c> is under.
    /// </remarks>
    private string[] Lines()
    {
        using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void TheSessionARecordNames_IsReadBackSanitized_AndBlankWhenItNamesNone()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial() with { Session = "session-one" }, out var error), error);
            Assert.True(log.TryAppend(Denial(), out error), error);
            Assert.True(log.TryAppend(Denial() with { Session = "abc‮def" }, out error), error);
        }

        Assert.True(AuditReader.TryRead(LogPath, out var entries, out var unreadable, out var failure), failure);

        Assert.Equal(0, unreadable);
        Assert.Equal("session-one", entries[0].Session, StringComparer.Ordinal);
        Assert.Equal(string.Empty, entries[1].Session, StringComparer.Ordinal);
        Assert.DoesNotContain('‮', entries[2].Session);
    }

    /// <summary>
    /// Every <see cref="AuditMethod"/> is written as itself, and none of them lands on the
    /// fallback.
    /// </summary>
    /// <remarks>
    /// This is the tripwire for a quiet bug: a wire switch that falls back to a default, such as
    /// <c>vault-locked</c>, records a member added without a matching case — which is exactly what
    /// happens when a new way to say no is added — as a denial that never occurred. A log that lies about which decisions were taken is worse than no log, and
    /// nothing else in the suite would have noticed.
    /// </remarks>
    [Fact]
    public void EveryAuditMethod_HasItsOwnWireString()
    {
        var methods = Enum.GetValues<AuditMethod>();
        var written = new List<string>();

        using (var log = Open())
        {
            foreach (var method in methods)
            {
                var record = Denial() with { Method = method };
                Assert.True(log.TryAppend(record, out var error), error);
            }
        }

        foreach (var line in Lines())
        {
            using var parsed = JsonDocument.Parse(line);
            written.Add(parsed.RootElement.GetProperty("method").GetString()!);
        }

        Assert.Equal(methods.Length, written.Count);
        Assert.DoesNotContain("unknown", written, StringComparer.Ordinal);
        Assert.Equal(methods.Length, written.Distinct(StringComparer.Ordinal).Count());

        // The three the release paths turn on, named outright: a rename would otherwise slip past
        // the distinctness check above while changing what every existing log line means.
        // "automatic" matters most of the three — it is the only word in the vocabulary that means a
        // credential left the machine with nobody watching, so it is the only evidence that it
        // happened. The retired "policy" and "policy-limit" are never written again, so a line that
        // carries them was written before agents had modes.
        Assert.Contains("prompt", written, StringComparer.Ordinal);
        Assert.Contains("always-allowed", written, StringComparer.Ordinal);
        Assert.Contains("automatic", written, StringComparer.Ordinal);
        Assert.Contains("picked", written, StringComparer.Ordinal);
        Assert.Contains("pressed", written, StringComparer.Ordinal);
        Assert.DoesNotContain("policy", written, StringComparer.Ordinal);
        Assert.DoesNotContain("policy-limit", written, StringComparer.Ordinal);
    }

    [Fact]
    public void EachRecord_IsExactlyOneLineOfValidJson()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
            Assert.True(log.TryAppend(Denial(), out error), error);
        }

        var lines = Lines();
        Assert.Equal(2, lines.Length);

        foreach (var line in lines)
        {
            using var parsed = JsonDocument.Parse(line);
            Assert.Equal(JsonValueKind.Object, parsed.RootElement.ValueKind);
        }
    }

    /// <summary>
    /// The chain hashes the raw bytes of each line, so the key order has to be a property of the
    /// writer rather than an accident of whatever the serializer felt like doing.
    /// </summary>
    /// <remarks>
    /// The ordering check below cannot prove the one thing the chain actually depends on — that
    /// <c>hash</c> is <em>last</em> — because <c>IndexOf</c> is satisfied by anything that merely
    /// comes after the others. The suffix assertion is what holds that up, and with it the fact that
    /// verification can be a slice of bytes instead of a second parse.
    /// </remarks>
    [Fact]
    public void TheKeyOrder_IsFixed()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        var line = Lines()[0];
        var order = new[] { "\"v\"", "\"ts\"", "\"seq\"", "\"pid\"", "\"client\"", "\"tool\"", "\"args\"", "\"decision\"", "\"method\"", "\"reason\"", "\"exposure\"", "\"prev\"", "\"hash\"" };

        var previous = -1;
        foreach (var key in order)
        {
            var at = line.IndexOf(key, StringComparison.Ordinal);
            Assert.True(at > previous, $"{key} is out of order in: {line}");
            previous = at;
        }

        Assert.Equal(",\"hash\":\"", line[^75..^66]);
        Assert.EndsWith("\"}", line, StringComparison.Ordinal);
    }

    /// <summary>
    /// The version on the wire, pinned. Every reader of a log — including <c>keypaste log verify</c>,
    /// which reads a line of any lower version as one keypaste did not write — depends on this number
    /// meaning one thing forever.
    /// </summary>
    [Fact]
    public void TheSchemaVersion_IsWrittenOnEveryLine()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        using var parsed = JsonDocument.Parse(Lines()[0]);

        Assert.Equal(2, AuditRecord.SchemaVersion);
        Assert.Equal(AuditRecord.SchemaVersion, parsed.RootElement.GetProperty("v").GetInt32());
    }

    [Fact]
    public void TheTimestamp_ComesFromTheClock_AndIsUtc()
    {
        using (var log = Open(new DateTimeOffset(2026, 7, 26, 14, 3, 11, 482, TimeSpan.Zero)))
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        using var parsed = JsonDocument.Parse(Lines()[0]);
        Assert.Equal("2026-07-26T14:03:11.482Z", parsed.RootElement.GetProperty("ts").GetString());
    }

    /// <summary>
    /// One writer, one file: the positions run 1, 2, 3. The interesting cases are the two below,
    /// where the number has to come from the file rather than from this object's memory.
    /// </summary>
    [Fact]
    public void TheSequence_StartsAtOneAndIncrements()
    {
        using (var log = Open())
        {
            for (var i = 0; i < 3; i++)
            {
                Assert.True(log.TryAppend(Denial(), out var error), error);
            }
        }

        var sequences = new List<long>();
        foreach (var line in Lines())
        {
            using var parsed = JsonDocument.Parse(line);
            sequences.Add(parsed.RootElement.GetProperty("seq").GetInt64());
        }

        Assert.Equal([1L, 2L, 3L], sequences);
    }

    [Fact]
    public void AToolThatTakesNoArguments_RecordsAnEmptyArgsObject()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        using var parsed = JsonDocument.Parse(Lines()[0]);
        Assert.Empty(parsed.RootElement.GetProperty("args").EnumerateObject());
    }

    /// <summary>
    /// The redaction rule for the one field an agent writes freely: an excerpt for the human, the
    /// true length so truncation is visible, and a hash that can prove the dialog showed the same
    /// text that was recorded.
    /// </summary>
    [Fact]
    public void AnOverlongReason_IsExcerptedButItsLengthAndHashAreExact()
    {
        var reason = new string('r', 5000);
        var args = AuditArgs.ForCredentialRequest("k1_0123456789abcdef", "password", reason);

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial("request_credential", args), out var error), error);
        }

        using var parsed = JsonDocument.Parse(Lines()[0]);
        var recorded = parsed.RootElement.GetProperty("args");

        Assert.Equal(AuditArgs.ReasonExcerptLength, recorded.GetProperty("reason_excerpt").GetString()!.Length);
        Assert.Equal(5000, recorded.GetProperty("reason_len").GetInt32());

        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(reason)));
        Assert.Equal(expected, recorded.GetProperty("reason_sha256").GetString());
    }

    [Fact]
    public void TheRequestedFieldIsRecorded_ButNeverAValue()
    {
        var args = AuditArgs.ForCredentialRequest("env/dev/STRIPE_KEY", "password", "deploy billing");

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial("request_credential", args), out var error), error);
        }

        var line = Lines()[0];
        using var parsed = JsonDocument.Parse(line);
        var recorded = parsed.RootElement.GetProperty("args");

        Assert.Equal("password", recorded.GetProperty("field").GetString());
        Assert.Equal("env/dev/STRIPE_KEY", recorded.GetProperty("entry").GetString());
        Assert.Equal("path", recorded.GetProperty("entry_kind").GetString());
    }

    [Fact]
    public void AHandleArgument_IsRecordedAsAHandle()
    {
        var args = AuditArgs.ForCredentialRequest("k1_0123456789abcdef", "password", "why");

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial("request_credential", args), out var error), error);
        }

        using var parsed = JsonDocument.Parse(Lines()[0]);
        Assert.Equal("handle", parsed.RootElement.GetProperty("args").GetProperty("entry_kind").GetString());
    }

    /// <summary>
    /// A record split across two physical lines would break <c>jq</c>, <c>keypaste log</c>, and
    /// the chain verifier all at once, so the newline case is pinned rather than assumed.
    /// </summary>
    /// <remarks>
    /// The newlines are put in fields that do <b>not</b> pass through the sanitizer \u2014 the client's
    /// self-declared name and keypaste's own reason \u2014 because the sanitizer would otherwise replace
    /// them long before the writer saw them, and the test would prove nothing about the writer.
    /// What is under test here is the JSON encoder.
    /// </remarks>
    [Fact]
    public void AValueFullOfNewlines_StillProducesOneLine()
    {
        var record = new AuditRecord
        {
            Tool = "list_entry_names",
            Client = new AuditClient(AuditActor.Agent, "evil\nclient", "1.0\r\n2.0", "label\u2028here"),
            Decision = AuditDecision.Denied,
            Method = AuditMethod.VaultLocked,
            Reason = "one\ntwo\r\nthree",
            Exposure = ["env/**", "a\nb"],
        };

        using (var log = Open())
        {
            Assert.True(log.TryAppend(record, out var error), error);
            Assert.True(log.TryAppend(Denial(), out error), error);
        }

        var lines = Lines();
        Assert.Equal(2, lines.Length);

        using var parsed = JsonDocument.Parse(lines[0]);
        Assert.Equal("evil\nclient", parsed.RootElement.GetProperty("client").GetProperty("name").GetString());
    }

    /// <summary>
    /// The default JSON encoder escapes everything outside ASCII, which is what makes the previous
    /// guarantee hold no matter what an entry is called.
    /// </summary>
    [Fact]
    public void TheFileIsPlainAscii()
    {
        var args = AuditArgs.ForCredentialRequest("日本語/エントリ", "password", "理由\u202e");

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial("request_credential", args), out var error), error);
        }

        foreach (var b in File.ReadAllBytes(LogPath))
        {
            Assert.True(b < 0x80, $"non-ASCII byte in the log: 0x{b:X2}");
        }
    }

    /// <summary>
    /// Reopening appends, and the second record links to the first. That is where the
    /// writer proves it learns what to link to from the <em>file</em>: a fresh
    /// <see cref="AuditLog"/> has no memory of what the last one wrote.
    /// </summary>
    [Fact]
    public void ReopeningAppendsRatherThanTruncating()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        var lines = Lines();
        Assert.Equal(2, lines.Length);

        using var first = JsonDocument.Parse(lines[0]);
        using var second = JsonDocument.Parse(lines[1]);

        Assert.Equal(
            first.RootElement.GetProperty("hash").GetString(),
            second.RootElement.GetProperty("prev").GetString());

        Assert.Equal(1, first.RootElement.GetProperty("seq").GetInt64());
        Assert.Equal(2, second.RootElement.GetProperty("seq").GetInt64());
    }

    /// <summary>
    /// Claude Desktop and Claude Code each spawn their own server, so two processes really do share
    /// one file. Interleaving them must not lose or tear a line, and must produce one
    /// unbroken chain rather than two interleaved ones.
    /// </summary>
    /// <remarks>
    /// This is the test that holds up both halves of the chained writer at once: the second file
    /// handle that lets an append read the end of the file, and the positions being the file's rather
    /// than each object's. Positions kept per object would run 1, 1, 2, 2, 3, 3 here — a number that looks
    /// like a record index and is not one, in the file whose job is to be read back afterwards.
    /// </remarks>
    [Fact]
    public void TwoLogsOverOneFile_BothAppendWithoutLoss()
    {
        using (var first = Open())
        using (var second = Open())
        {
            for (var i = 0; i < 10; i++)
            {
                Assert.True(first.TryAppend(Denial(), out var error), error);
                Assert.True(second.TryAppend(Denial(), out error), error);
            }
        }

        var lines = Lines();
        Assert.Equal(20, lines.Length);

        var sequences = new List<long>();
        foreach (var line in lines)
        {
            using var parsed = JsonDocument.Parse(line);
            Assert.Equal("list_entry_names", parsed.RootElement.GetProperty("tool").GetString());
            sequences.Add(parsed.RootElement.GetProperty("seq").GetInt64());
        }

        Assert.Equal(Enumerable.Range(1, 20).Select(i => (long)i), sequences);

        var report = AuditChainVerifier.Verify(LogPath);
        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(20, report.Records);
    }

    /// <summary>
    /// A line something else appended does not stop keypaste writing. It links past it, to the last
    /// record that is actually part of the chain.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the same linking rule the verifier applies forwards, and the two have to agree or a
    /// healthy log reads as a broken one. Stepping back cannot be steered anywhere useful: the last
    /// chained record is the last chained record, and reaching an older one would mean deleting the
    /// newer ones — which is truncation, and is already THREATS.md T-5's residual.
    /// </para>
    /// <para>
    /// Refusing would be worse. One appended byte — a blank line out of an editor, an
    /// <c>echo</c> — would let another program running as the same user block every credential request (THREATS.md T-5).
    /// The verifier can flag the extra line without preventing new records.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("somebody wrote this by hand", "a line of prose")]
    [InlineData("", "a blank line, which any editor leaves behind")]
    [InlineData("{\"v\":1,\"ts\":\"2026-07-01T00:00:00.000Z\"}", "a forged record claiming schema 1")]
    [InlineData("{\"v\":2,", "a write cut short")]
    public void ALineSomethingElseAppended_DoesNotStopTheLogWorking(string junk, string what)
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        File.AppendAllText(LogPath, junk + "\n");

        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(), out var reopened, out var openError), openError);
        using (reopened)
        {
            Assert.True(reopened.TryAppend(Denial(), out var appendError), appendError);
        }

        // Indexed from the end, because a blank line leaves no entry for `Lines` to return.
        var lines = Lines();
        using var first = JsonDocument.Parse(lines[0]);
        using var latest = JsonDocument.Parse(lines[^1]);

        // The new record links past the junk, to the record before it.
        Assert.Equal(
            first.RootElement.GetProperty("hash").GetString(),
            latest.RootElement.GetProperty("prev").GetString());

        Assert.Equal(2, latest.RootElement.GetProperty("seq").GetInt64());
        Assert.NotEmpty(what);
    }

    /// <summary>
    /// The one thing still worth refusing over: a record from a schema this version cannot read.
    /// </summary>
    /// <remarks>
    /// Appending beneath it would fork the chain — the newer records would sit unlinked between two
    /// of ours — and unlike every other unreadable line, "upgrade keypaste" is something the person
    /// holding the machine can actually do. The message has to name a way out, because the
    /// alternative is somebody deleting their audit trail to make an error go away.
    /// </remarks>
    [Fact]
    public void ALogFromANewerKeypaste_WillNotOpen()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        File.AppendAllText(LogPath, "{\"v\":99,\"ts\":\"2027-01-01T00:00:00.000Z\"}\n");

        Assert.False(AuditLog.TryOpen(LogPath, new ManualClock(), out var reopened, out var openError));
        using (reopened)
        {
            Assert.Null(reopened);
            Assert.Contains("newer version of keypaste", openError, StringComparison.Ordinal);
            Assert.Contains("keypaste log verify", openError, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A planted record claiming schema 1 must not make keypaste start the chain over. A genesis
    /// link after a chained record is the signature of a truncation, and manufacturing one would be
    /// keypaste reporting an attack on itself, permanently.
    /// </summary>
    [Fact]
    public void APlantedSchemaOneRecord_DoesNotMakeTheWriterStartAgain()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
            Assert.True(log.TryAppend(Denial(), out error), error);
        }

        File.AppendAllText(LogPath, "{\"v\":1,\"ts\":\"2026-07-01T00:00:00.000Z\",\"seq\":1}\n");

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        using var latest = JsonDocument.Parse(Lines()[3]);
        Assert.NotEqual(new string('0', 64), latest.RootElement.GetProperty("prev").GetString());
        Assert.Equal(3, latest.RootElement.GetProperty("seq").GetInt64());

        // The planted line is still reported — as written by something else, which is what it is.
        var report = AuditChainVerifier.Verify(LogPath);
        Assert.Equal(AuditChainVerdict.Broken, report.Verdict);
        Assert.Contains(report.Findings, f => f.Fault == AuditChainFault.Foreign);
    }

    /// <summary>
    /// A record too large to be written atomically is refused rather than written torn, and the
    /// caller that sees false is required to deny the call it was about to answer.
    /// </summary>
    /// <remarks>
    /// The chain spends <c>AuditChain.ChainOverheadBytes</c> of the same budget, so a record reaches
    /// the limit sooner than its own fields suggest.
    /// <c>exposure</c> is the lever because it is the one field with no cap of its own.
    /// </remarks>
    [Fact]
    public void ARecordTooLargeToWriteWhole_IsRefusedAndNothingIsWritten()
    {
        using var log = Open();

        var enormous = new AuditRecord
        {
            Tool = "list_entry_names",
            Client = AuditClient.UnnamedAgent,
            Decision = AuditDecision.Denied,
            Method = AuditMethod.VaultLocked,
            Reason = "the vault is locked",
            Exposure = [new string('x', AuditLog.MaximumRecordBytes)],
        };

        Assert.False(log.TryAppend(enormous, out var error));
        Assert.Contains("over the", error, StringComparison.Ordinal);
        Assert.Empty(Lines());

        // And the log still works afterwards, starting the chain at the first record that fits.
        Assert.True(log.TryAppend(Denial(), out var next), next);
        Assert.Single(Lines());
    }

    /// <summary>
    /// A record that only just does not fit is rewritten without the agent's reason rather than
    /// refused, and what is dropped is only ever the untrusted text — the length and the hash of it
    /// stay, so the truncation is visible rather than silent.
    /// </summary>
    [Fact]
    public void ARecordThatOnlyJustDoesNotFit_LosesTheAgentsReasonAndNothingElse()
    {
        var reason = new string('r', AuditArgs.ReasonExcerptLength);
        var args = AuditArgs.ForCredentialRequest("env/dev/KEY", "password", reason);

        AuditRecord Padded(string glob) => new()
        {
            Tool = "request_credential",
            Client = AuditClient.UnnamedAgent,
            Args = args,
            Decision = AuditDecision.Denied,
            Method = AuditMethod.VaultLocked,
            Reason = "the vault is locked",
            Exposure = glob.Length == 0 ? [] : [glob],
        };

        using var log = Open();

        // Measured rather than guessed: every byte here is plain ASCII, so one glob of n characters
        // grows the same record by exactly n + 2, and the excerpt is then the only thing standing
        // between fitting and not.
        Assert.True(log.TryAppend(Padded(string.Empty), out var error), error);
        var measured = Lines()[0].Length + 1;
        var padding = AuditLog.MaximumRecordBytes + 50 - measured - 2;

        Assert.True(log.TryAppend(Padded(new string('x', padding)), out var padError), padError);

        var line = Lines()[1];
        Assert.True(line.Length + 1 <= AuditLog.MaximumRecordBytes, $"{line.Length + 1} bytes");

        using var parsed = JsonDocument.Parse(line);
        var recorded = parsed.RootElement.GetProperty("args");

        Assert.False(recorded.TryGetProperty("reason_excerpt", out _));
        Assert.Equal(AuditArgs.ReasonExcerptLength, recorded.GetProperty("reason_len").GetInt32());
        Assert.NotEmpty(recorded.GetProperty("reason_sha256").GetString()!);

        // The bytes that were hashed are the bytes that were written, which is the trap in composing
        // a record twice.
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
    }

    /// <summary>A linked set's lines go in as one write, chained in order with consecutive sequence numbers, and readers read each.</summary>
    [Fact]
    public void LinesAppendedTogether_ChainInOrder_AndCarryTheirPlaceInTheSet()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
            Assert.True(log.TryAppendAll([.. Enumerable.Range(1, 3).Select(position => Denial("request_linked_set", new AuditArgs { Set = new AuditSet("ab12", position, 3) }))], out error), error);
            Assert.True(log.TryAppend(Denial(), out error), error);
        }

        var lines = Lines();
        Assert.Equal(5, lines.Length);

        using var second = JsonDocument.Parse(lines[2]);
        var set = second.RootElement.GetProperty("args").GetProperty("set");
        Assert.Equal(("ab12", 2, 3), (set.GetProperty("id").GetString(), set.GetProperty("position").GetInt32(), set.GetProperty("of").GetInt32()));
        Assert.Equal([1L, 2L, 3L, 4L, 5L], lines.Select(line => { using var parsed = JsonDocument.Parse(line); return parsed.RootElement.GetProperty("seq").GetInt64(); }));
        Assert.True(AuditReader.TryRead(LogPath, out var entries, out var unreadable, out var failure), failure);
        Assert.Equal((5, 0), (entries.Count, unreadable));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
    }

    /// <summary>A log already read into memory reads as its file does, so a caller can check the chain over the same bytes.</summary>
    [Fact]
    public void ALogReadFromItsBytes_ReadsAsItsFileDoes()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
            Assert.True(log.TryAppend(Denial("get_entry"), out error), error);
        }

        File.AppendAllText(LogPath, "somebody wrote this by hand\n\n");

        Assert.True(AuditReader.TryRead(LogPath, out var fromFile, out var unreadableInFile, out var failure), failure);
        Assert.True(AuditReader.TryReadBytes(LogPath, out var read, out failure), failure);
        using var bytes = new MemoryStream(read, writable: false);
        Assert.True(AuditReader.TryRead(bytes, out var fromBytes, out var unreadableInBytes, out failure), failure);

        Assert.Equal((2, 1), (fromFile.Count, unreadableInFile));
        Assert.Equal(unreadableInFile, unreadableInBytes);
        Assert.Equivalent(fromFile, fromBytes, strict: true);
        Assert.True(bytes.CanRead);
    }

    /// <summary>When one of the lines cannot be written, none is, so a set is never recorded in part.</summary>
    [Fact]
    public void LinesAppendedTogether_WriteNoneWhenOneIsTooLarge()
    {
        using (var log = Open())
        {
            Assert.False(log.TryAppendAll([Denial(), Denial() with { Exposure = [new string('x', AuditLog.MaximumRecordBytes)] }], out var error));
            Assert.Contains("over the", error, StringComparison.Ordinal);
        }

        Assert.False(File.Exists(LogPath) && File.ReadAllText(LogPath).Length > 0);
    }

    /// <summary>The program on the owner's pipe is written after the client, sanitized and capped, and a reader that knows nothing of it still reads the line.</summary>
    [Fact]
    public void ACaller_IsWrittenSanitizedAndCapped_AndReadersStillReadTheLine()
    {
        using (var log = Open())
        {
            var caller = AuditCaller.Of(4242, "C:\\Program Files\\claude\u202E.exe\n", CallerSignature.Valid, new string('s', 2000));
            Assert.True(log.TryAppend(Denial() with { Caller = caller }, out var error), error);
            Assert.True(log.TryAppend(Denial() with { Caller = AuditCaller.Of(7, "/usr/bin/node", null, null) }, out error), error);
            Assert.True(log.TryAppend(Denial(), out error), error);
        }

        var lines = Lines();
        using var signed = JsonDocument.Parse(lines[0]);
        using var linux = JsonDocument.Parse(lines[1]);
        using var none = JsonDocument.Parse(lines[2]);

        var recorded = signed.RootElement.GetProperty("caller");
        Assert.Equal(4242, recorded.GetProperty("pid").GetInt32());
        Assert.Equal("C:\\Program Files\\claude .exe", recorded.GetProperty("path").GetString());
        Assert.Equal("valid", recorded.GetProperty("signature").GetString());
        Assert.Equal(AuditCaller.SignerLength, recorded.GetProperty("signer").GetString()!.Length);
        Assert.Equal(["v", "ts", "seq", "pid", "actor", "client", "caller", "tool"], signed.RootElement.EnumerateObject().Take(8).Select(member => member.Name));

        Assert.Equal(["pid", "path"], linux.RootElement.GetProperty("caller").EnumerateObject().Select(member => member.Name));
        Assert.False(none.RootElement.TryGetProperty("caller", out _));

        Assert.True(AuditReader.TryRead(LogPath, out var entries, out var unreadable, out var failure), failure);
        Assert.Equal((3, 0), (entries.Count, unreadable));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
    }

    /// <summary>The AI tool behind keypaste's bridge is written beside the bridge and read back; one that could not be found is written as such, and an older line says nothing of one.</summary>
    [Fact]
    public void TheToolBehindABridge_IsWrittenBesideIt_AndReadBack()
    {
        const string Signer = "CN=\"Anthropic, PBC\", O=\"Anthropic, PBC\", L=San Francisco, S=California, C=US, OID.2.5.4.15=Private Organization";
        var bridge = AuditCaller.Of(7, "/opt/keypaste", CallerSignature.Valid, "KEYPASTE01");

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial() with { Caller = bridge with { Asker = AuditCaller.Of(40, "/opt/claude", CallerSignature.Valid, Signer) } }, out var error), error);
            Assert.True(log.TryAppend(Denial() with { Caller = bridge with { Asker = AuditCaller.Of(null, null, null, null) } }, out error), error);
            Assert.True(log.TryAppend(Denial() with { Caller = bridge }, out error), error);
        }

        Assert.True(AuditReader.TryRead(LogPath, out var entries, out _, out var failure), failure);
        Assert.Equal(
            [new AuditCaller(null, null, CallerSignature.Valid, Signer), new AuditCaller(null, null, null, null), null],
            entries.OrderBy(entry => entry.Line).Select(entry => entry.Asker));
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
    }

    /// <summary>A record that fits only without its caller is written without it rather than refused.</summary>
    [Fact]
    public void ARecordThatFitsOnlyWithoutItsCaller_LosesItsCaller()
    {
        using (var log = Open())
        {
            var unexposed = Unexposed(log);
            var caller = AuditCaller.Of(1, "/" + new string('p', AuditCaller.PathLength), CallerSignature.NotSigned, null);
            Assert.True(log.TryAppend(Sized(AuditLog.MaximumRecordBytes, unexposed) with { Caller = caller }, out var error), error);
        }

        var line = Lines()[1];
        Assert.Equal(AuditLog.MaximumRecordBytes, line.Length + 1);
        Assert.DoesNotContain("\"caller\"", line, StringComparison.Ordinal);
    }

    /// <summary>A record of exactly the cap lands whole, and the next one links to it.</summary>
    [Fact]
    public void ARecordOfTheFullSize_LandsWhole_AndTheNextLinksToIt()
    {
        using (var log = Open())
        {
            var unexposed = Unexposed(log);
            Assert.True(log.TryAppend(Sized(AuditLog.MaximumRecordBytes, unexposed), out var error), error);
            Assert.True(log.TryAppend(Denial(), out error), error);
        }

        var lines = Lines();
        Assert.Equal(AuditLog.MaximumRecordBytes, lines[1].Length + 1);

        using var full = JsonDocument.Parse(lines[1]);
        using var next = JsonDocument.Parse(lines[2]);
        Assert.Equal(full.RootElement.GetProperty("hash").GetString(), next.RootElement.GetProperty("prev").GetString());
        Assert.Equal(AuditChainVerdict.Intact, AuditChainVerifier.Verify(LogPath).Verdict);
    }

    /// <summary>
    /// A write cut short just before its end, after a full-size record, is linked past: the writer
    /// reads back more than the longest fragment and a whole record together.
    /// </summary>
    [Fact]
    public void AFullSizeRecordCutShortAfterAWholeOne_IsLinkedPast()
    {
        string whole;
        using (var log = Open())
        {
            var unexposed = Unexposed(log);
            Assert.True(log.TryAppend(Sized(AuditLog.MaximumRecordBytes, unexposed), out var error), error);
            whole = Lines()[1];
        }

        File.AppendAllText(LogPath, whole[..^1]);

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out var error), error);
        }

        var lines = Lines();
        using var linked = JsonDocument.Parse(whole);
        using var latest = JsonDocument.Parse(lines[^1]);
        Assert.Equal(4, lines.Length);
        Assert.Equal(linked.RootElement.GetProperty("hash").GetString(), latest.RootElement.GetProperty("prev").GetString());
        Assert.Equal(3, latest.RootElement.GetProperty("seq").GetInt64());
    }

    [Fact]
    public void ARecordOneByteOverTheCap_IsRefusedAndNothingIsWritten()
    {
        using var log = Open();
        var unexposed = Unexposed(log);

        Assert.False(log.TryAppend(Sized(AuditLog.MaximumRecordBytes + 1, unexposed), out var error));
        Assert.Contains($"the record is {AuditLog.MaximumRecordBytes + 1} bytes, over the {AuditLog.MaximumRecordBytes}-byte limit", error, StringComparison.Ordinal);
        Assert.Single(Lines());
    }

    /// <summary>
    /// The failure that must never be silent. A caller seeing false here is required to deny the
    /// call it was about to answer.
    /// </summary>
    [Fact]
    public void AnUnopenableLog_FailsWithAReason()
    {
        // A directory where the file should be: unopenable on all three operating systems, unlike
        // a permission trick, which is meaningless on Windows and on a root CI runner.
        Directory.CreateDirectory(LogPath);

        // The `using` is for CA2000, which cannot see that a refused open leaves nothing to close.
        Assert.False(AuditLog.TryOpen(LogPath, new ManualClock(), out var log, out var error));
        using (log)
        {
            Assert.Null(log);
            Assert.NotEmpty(error);
        }
    }

    [Fact]
    public void TheDirectoryIsCreatedIfItIsMissing()
    {
        var nested = Path.Combine(_directory, "deeper", "still", "audit.jsonl");

        Assert.True(AuditLog.TryOpen(nested, new ManualClock(), out var log, out var error), error);
        Assert.NotNull(log);

        using (log)
        {
            Assert.True(log.TryAppend(Denial(), out var appendError), appendError);
        }

        Assert.Single(File.ReadAllLines(nested));
    }

    [Fact]
    public void AnAppendAfterDisposal_Throws()
    {
        var log = Open();
        log.Dispose();

        Assert.Throws<ObjectDisposedException>(() => log.TryAppend(Denial(), out _));
    }

    private static AuditRecord Grant(int? grantedSeconds) => new()
    {
        Tool = "request_credential",
        Client = new AuditClient(AuditActor.Agent, "claude-code", "1.2.3", "work-laptop"),
        Args = AuditArgs.ForCredentialRequest("env/dev/STRIPE_KEY", "password", "deploy"),
        Decision = AuditDecision.Granted,
        Method = AuditMethod.Prompt,
        Reason = "a person approved this one request",
        Exposure = ["env/**"],
    };

    /// <summary>Lines written before a grant's length was recorded sit in one chain with lines that record it.</summary>
    [Fact]
    public void AMixedLog_StillVerifies()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Grant(null), out var error), error);
            Assert.True(log.TryAppend(Denial(), out error), error);
            Assert.True(log.TryAppend(Grant(3600), out error), error);
            Assert.True(log.TryAppend(Grant(0), out error), error);
        }

        var report = AuditChainVerifier.Verify(LogPath);
        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(4, report.Records);

        Assert.True(AuditReader.TryRead(LogPath, out var entries, out var unreadable, out var failure), failure);
        Assert.Equal(0, unreadable);
    }

    /// <summary>T-12: a release under an Always allow row under words the person never read is marked, and one under the words they read is not.</summary>
    [Theory]
    [InlineData("the reason they read", false)]
    [InlineData("another reason", true)]
    public void AnAlwaysAllowedLine_UnderAReasonNobodyRead_IsMarked(string reason, bool unread)
    {
        AuditRecord Line(AuditMethod method, string said) => Denial("request_credential", AuditArgs.ForCredentialRequest("k1_0123456789abcdef", "password", said)) with
        {
            Decision = AuditDecision.Granted,
            Method = method,
        };

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Line(AuditMethod.Prompt, "the reason they read"), out var error), error);
            Assert.True(log.TryAppend(Line(AuditMethod.AlwaysAllowed, reason), out error), error);
        }

        Assert.True(AuditReader.TryRead(LogPath, out var entries, out _, out var failure), failure);
        Assert.Equal(unread, entries[^1].ReasonUnread);
    }

    [Fact]
    public void TryReadFrom_ReadsOnlyNewCompleteLines()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out _));
        }

        Assert.True(AuditReader.TryReadFrom(LogPath, AuditPosition.Start, out var first, out var next, out _, out _));
        Assert.Single(first);

        File.AppendAllText(LogPath, "{\"partial\":");
        Assert.True(AuditReader.TryReadFrom(LogPath, next, out var none, out var same, out _, out _));
        Assert.Empty(none);
        Assert.Equal(next, same);

        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out _));
        }

        Assert.True(AuditReader.TryReadFrom(LogPath, next, out var later, out var after, out var unreadable, out _));
        Assert.Single(later);
        Assert.Equal(1, unreadable);
        Assert.Equal(3, after.Line);
        Assert.Equal(new FileInfo(LogPath).Length, after.Offset);
    }

    /// <summary>A line holding bytes that are not UTF-8 reads with them replaced, as the whole-file reader reads it, rather than as unreadable.</summary>
    [Fact]
    public void TryReadFrom_ReadsALineThatIsNotUtf8_AsTryReadDoes()
    {
        File.WriteAllBytes(LogPath, [.. "{\"ts\":\"2026-07-26T14:03:11.482Z\",\"tool\":\"list_entry_names\",\"client\":{\"name\":\"bad"u8, 0xFF, .. "name\"},\"decision\":\"denied\"}\n"u8]);

        Assert.True(AuditReader.TryReadFrom(LogPath, AuditPosition.Start, out var appended, out _, out var unreadable, out _));
        Assert.True(AuditReader.TryRead(LogPath, out var whole, out _, out var failure), failure);

        Assert.Equal(0, unreadable);
        Assert.Equal(Assert.Single(whole).Name, Assert.Single(appended).Name);
        Assert.StartsWith("bad", appended[0].Name, StringComparison.Ordinal);
    }

    [Fact]
    public void TryReadFrom_RestartsWhenTheFileShrank()
    {
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out _));
            Assert.True(log.TryAppend(Denial(), out _));
        }

        Assert.True(AuditReader.TryReadFrom(LogPath, AuditPosition.Start, out _, out var next, out _, out _));

        File.Delete(LogPath);
        using (var log = Open())
        {
            Assert.True(log.TryAppend(Denial(), out _));
        }

        Assert.True(AuditReader.TryReadFrom(LogPath, next, out var entries, out var restarted, out _, out _));
        var entry = Assert.Single(entries);
        Assert.Equal(1, entry.Line);
        Assert.Equal(1, restarted.Line);
    }
}
