using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// A command that opens the vault itself and gives out a value writes who took what in the audit log first, and gives nothing when it can't.
/// </summary>
[Trait("Level", "Integration")]
public sealed class TerminalReadRecordTests : IDisposable
{
    private const string _master = "terminal-read-master";
    private const string _password = "terminal-read-password-51c0";
    private const string _username = "terminal-read-user-8d2e";
    private const string _token = "terminal-read-token-77af";
    private const string _apiKey = "terminal-read-api-key-e911";
    private const string _dbUrl = "terminal-read-db-url-03bd";
    private const string _fileText = "terminal-read-file-text-c4a8";
    private const string _seed = "JBSWY3DPEHPK3PXP";

    private static readonly string[] _values = [_master, _password, _username, _token, _apiKey, _dbUrl, _fileText, _seed];

    private readonly CliHarness _harness = new();
    private readonly string _saved;

    public TerminalReadRecordTests()
    {
        _harness.SeedVault(_master);
        _saved = Path.Combine(_harness.Directory, "saved.txt");
        var source = Path.Combine(_harness.Directory, "source.txt");
        File.WriteAllText(source, _fileText);

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            var item = new EntryName("work", "GitHub");
            vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "GitHub", Username = _username, Password = _password });
            Assert.True(vault.SetFields(item, [new FieldWrite("Token", _token, Type: FieldType.Secret), new FieldWrite("Code", $"otpauth://totp/x?secret={_seed}", Type: FieldType.OneTimeCode)]));
            ProjectVariables.Set(vault, "billing", "API_KEY", _apiKey);
            ProjectVariables.Set(vault, "billing", "DB_URL", _dbUrl);
            Assert.True(AuditCheckpoint.WriteNewKey(vault));
            vault.Save();
        }

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run("set", "work/GitHub", "--attach", source, "--vault", _harness.VaultPath));
        _harness.ResetOutput();
        File.Delete(LogPath);
    }

    private string Home => _harness.Environment[KeypasteHome.EnvironmentVariable];

    private string LogPath => KeypasteHome.AuditPath(Home);

    private string VaultKey => VaultIdentity.Of(Home, _harness.VaultPath).Key;

    public void Dispose() => _harness.Dispose();

    /// <summary>Each command that gives a value, with the fields it gives; <c>{saved}</c> is a new file.</summary>
    public static TheoryData<string, string> Giving => new()
    {
        { "get work/GitHub", "work/GitHub password" },
        { "get work/GitHub --reveal", "work/GitHub password" },
        { "get work/GitHub --reveal --json", "work/GitHub password" },
        { "get work/GitHub --field username", "work/GitHub username" },
        { "get work/GitHub --field Token --reveal", "work/GitHub Token" },
        { "get work/GitHub --field Code --reveal", "work/GitHub Code" },
        { "get work/GitHub --attachment source.txt -o {saved}", "work/GitHub attachment" },
        { "show work/GitHub --reveal", "work/GitHub username|work/GitHub password|work/GitHub Token|work/GitHub Code" },
        { "show work/GitHub --reveal --json", "work/GitHub username|work/GitHub password|work/GitHub Token|work/GitHub Code" },
        { "project export billing --reveal --stdout", "env/billing/variables API_KEY|env/billing/variables DB_URL" },
        { "project export billing --reveal --stdout --json", "env/billing/variables API_KEY|env/billing/variables DB_URL" },
        { "project export billing {saved} --reveal --yes", "env/billing/variables API_KEY|env/billing/variables DB_URL" },
    };

    [Theory]
    [MemberData(nameof(Giving))]
    public void A_value_given_leaves_a_signed_line_naming_it_and_the_terminal(string command, string fields)
    {
        _harness.AssertExit(ExitCode.Success, Run(command));

        var lines = Lines();
        Assert.Equal(fields.Split('|').Order(StringComparer.Ordinal), lines.Select(line => $"{line.Entry} {line.Field}").Order(StringComparer.Ordinal));
        Assert.Single(lines.Select(line => line.Request).Distinct(StringComparer.Ordinal));
        Assert.All(lines, line =>
        {
            Assert.Equal((AuditActor.Terminal, true, VaultKey), (line.Actor, line.Granted, line.Vault));
            Assert.Equal(command.StartsWith("project", StringComparison.Ordinal) ? "keypaste project export" : $"keypaste {command.Split(' ')[0]}", line.Name);
            Assert.NotEmpty(line.Item);
            Assert.NotEmpty(line.Request);
        });

        var written = File.ReadAllText(LogPath);
        Assert.All(_values, value => Assert.DoesNotContain(value, written, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Path.GetFileName(_saved), written, StringComparison.Ordinal);
        AssertSigned(lines.Count);
    }

    /// <summary>A field that is a reference is named as asked for, and then the field that supplied its value, as an agent's line names both.</summary>
    [Theory]
    [InlineData("get work/Linked --reveal", "given to standard output [reference to work/GitHub › password]")]
    [InlineData("get work/Linked --field TOKEN --reveal", "given to standard output [reference to work/GitHub › Token]")]
    [InlineData("show work/Linked --reveal", "given to standard output [reference to work/GitHub › password]|given to standard output [reference to work/GitHub › Token]")]
    [InlineData("project export linked --reveal --stdout", "given to standard output as TOKEN in linked/dev [reference to work/GitHub › Token]")]
    public void A_value_reached_through_a_reference_names_the_field_that_supplied_it(string command, string reasons)
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            var github = new EntryName("work", "GitHub") { Uuid = vault.EntryUuid(new EntryName("work", "GitHub")) };
            vault.CreateEntry(
                new VaultEntry { GroupPath = "work", Title = "Linked", Password = FieldReferences.To(github, "password") },
                [new FieldWrite("TOKEN", FieldReferences.To(github, "Token"), Type: FieldType.Reference)],
                ["env:linked"]);
            vault.Save();
        }

        _harness.AssertExit(ExitCode.Success, Run(command));

        Assert.Contains(_token, command.Contains("--field", StringComparison.Ordinal) ? _harness.Out : _token, StringComparison.Ordinal);
        Assert.Equal(reasons.Split('|').Order(StringComparer.Ordinal), Written("reason").Order(StringComparer.Ordinal));
        Assert.All(Lines(), line => Assert.Equal("work/Linked", line.Entry));
    }

    /// <summary>A record of one value gives no other.</summary>
    [Fact]
    public void A_value_the_record_does_not_name_is_not_given()
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var item = new EntryName("work", "GitHub");
        var named = VaultValues.Custom(vault, item, "Token")!;
        var other = VaultValues.Standard(vault.Find(item)!, "password")!;
        var record = GivenRecord.Write(_harness.NewContext(), "keypaste get", vault, GivenRecord.ToOutput, named)!;

        Assert.Equal(_token, named.GivenBy(record));
        Assert.Throws<InvalidOperationException>(() => other.GivenBy(record));
    }

    [Theory]
    [MemberData(nameof(Giving))]
    public void Nothing_is_given_when_the_log_cannot_be_opened(string command, string fields)
    {
        Assert.NotEmpty(fields);
        Directory.CreateDirectory(LogPath);

        AssertNothingGiven(command);
    }

    /// <summary>The log opens and the line still can't be written, as while another keypaste holds the log.</summary>
    [Theory]
    [InlineData("get work/GitHub")]
    [InlineData("show work/GitHub --reveal")]
    [InlineData("project export billing {saved} --reveal --yes")]
    [InlineData("get work/GitHub --attachment source.txt -o {saved}")]
    public void Nothing_is_given_when_the_line_cannot_be_written(string command)
    {
        using var held = new FileStream(LogPath + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

        AssertNothingGiven(command);
        Assert.Empty(Lines());
    }

    [Fact]
    public void A_home_that_cannot_be_written_gives_nothing_and_says_what_to_do()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A folder's mode is what makes it read-only here.");

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            try
            {
                AssertNothingGiven("get work/GitHub --reveal");
                Assert.Contains("KEYPASTE_HOME", _harness.Err, StringComparison.Ordinal);
                _harness.ResetOutput();

                // What gives no value needs no line.
                _harness.AssertExit(ExitCode.Success, Run("show work/GitHub"));
                _harness.AssertExit(ExitCode.Success, Run("ls"));
            }
            finally
            {
                File.SetUnixFileMode(Home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    [Theory]
    [InlineData(ExitCode.Success, "show work/GitHub")]
    [InlineData(ExitCode.Success, "ls")]
    [InlineData(ExitCode.Success, "project show billing")]
    [InlineData(ExitCode.NotFound, "get work/Absent")]
    [InlineData(ExitCode.NotFound, "get work/GitHub --field Absent")]
    [InlineData(ExitCode.NotFound, "get work/GitHub --attachment absent.txt -o {saved}")]
    [InlineData(ExitCode.NotFound, "project export billing --stage prod --reveal --stdout")]
    public void A_command_that_gives_no_value_leaves_no_line(int exit, string command)
    {
        _harness.AssertExit(exit, Run(command));

        Assert.False(File.Exists(LogPath));
    }

    /// <summary>A line says a value was given, so when the copy or the file then fails, a second one under the same request says it wasn't.</summary>
    [Theory]
    [InlineData("get work/GitHub")]
    [InlineData("get work/GitHub --attachment source.txt -o {missing}")]
    public void A_value_that_did_not_get_out_after_its_line_is_said_to_be_denied(string command)
    {
        _harness.Clipboard.SetStatus = Clipboard.ClipboardStatus.NoDisplay;

        _harness.AssertExit(ExitCode.InternalError, Run(command));

        var lines = Lines();
        Assert.Equal([true, false], lines.Select(line => line.Granted));
        Assert.Equal(lines[0].Request, lines[1].Request);
        Assert.Equal((lines[0].Entry, lines[0].Field, "failed"), (lines[1].Entry, lines[1].Field, lines[1].Method));
    }

    /// <summary>The app keeps writing to the log while commands do, in one file, one chain and one vault's signatures.</summary>
    [Fact]
    public async Task Commands_and_the_app_write_the_same_log_at_once()
    {
        const int Commands = 6;
        const int AppLines = 40;

        using var vault = Vault.OpenReadOnly(_harness.VaultPath, _master);
        using var signing = VaultAuditSigning.WhileOpen(LogPath, vault, VaultIdentity.Of(Home, _harness.VaultPath));
        Assert.True(AuditLog.TryOpen(LogPath, TimeProvider.System, out var app, out var opened), opened);
        var cancelled = TestContext.Current.CancellationToken;

        var writes = Task.Run(
            () =>
            {
                for (var i = 0; i < AppLines; i++)
                {
                    Assert.True(app.TryAppend(AppLine(), out var error), error);
                }
            },
            cancelled);

        var reads = Enumerable.Range(0, Commands).Select(_ => Task.Run(
            () =>
            {
                using var other = new CliHarness();
                other.Environment[KeypasteHome.EnvironmentVariable] = Home;
                other.Prompt.Enqueue(_master);
                other.AssertExit(ExitCode.Success, other.Run("get", "work/GitHub", "--reveal", "--vault", _harness.VaultPath));
                Assert.Equal(_password + Environment.NewLine, other.Out);
            },
            cancelled));

        await Task.WhenAll([writes, .. reads]);
        app.Dispose();

        Assert.Equal(Commands, Lines().Count(line => line.Actor == AuditActor.Terminal));

        // The app's key outlives a command's: each registers its own while this process holds both.
        var report = AuditChainVerifier.Verify(LogPath);
        Assert.Equal((AuditChainVerdict.Intact, (long)(Commands + AppLines)), (report.Verdict, (long)report.Records));
    }

    [Fact]
    public void Keypaste_log_shows_the_command_the_item_and_that_the_master_password_was_given()
    {
        _harness.AssertExit(ExitCode.Success, Run("get work/GitHub --reveal"));
        _harness.ResetOutput();

        _harness.AssertExit(ExitCode.Success, _harness.Run("log"));

        var row = Assert.Single(_harness.Out.Split('\n'), line => line.Contains("work/GitHub", StringComparison.Ordinal));
        Assert.Matches(@"keypaste get\s+work/GitHub\s+granted\s+master-password", row);
    }

    /// <summary>
    /// Standard output that takes nothing gave no value, and the log says so. One that fails later may hold part of one, so the log
    /// never says it wasn't given.
    /// </summary>
    [Theory]
    [InlineData("get work/GitHub --reveal", 0)]
    [InlineData("get work/GitHub --reveal", 5)]
    [InlineData("get work/GitHub --reveal --json", 0)]
    [InlineData("get work/GitHub --reveal --json", 60)]
    [InlineData("show work/GitHub --reveal", 0)]
    [InlineData("show work/GitHub --reveal", 40)]
    [InlineData("show work/GitHub --reveal --json", 0)]
    [InlineData("project export billing --reveal --stdout", 0)]
    [InlineData("project export billing --reveal --stdout", 12)]
    [InlineData("project export billing --reveal --stdout --json", 0)]
    [InlineData("project export billing --reveal --stdout --json", 90)]
    public void Output_that_fails_is_recorded_as_far_as_it_got(string command, int takes)
    {
        using var output = new FailingWriter(takes);
        _harness.Prompt.Enqueue(_master);

        var exit = CliApp.Run([.. command.Split(' '), "--vault", _harness.VaultPath], _harness.NewContext(stdout: output));

        Assert.Equal((ExitCode.InternalError, takes), (exit, output.Taken));
        Assert.Contains("standard output", _harness.Err, StringComparison.Ordinal);
        Assert.All(_values, value => Assert.DoesNotContain(value, _harness.Err, StringComparison.OrdinalIgnoreCase));
        var lines = Lines();
        var given = lines.Count / 2;
        Assert.All(lines.Take(given), line => Assert.Equal((true, "master-password"), (line.Granted, line.Method)));
        Assert.All(lines.Skip(given), line => Assert.Equal((takes > 0, "failed"), (line.Granted, line.Method)));
        Assert.Equal(lines.Take(given).Select(line => (line.Entry, line.Field)), lines.Skip(given).Select(line => (line.Entry, line.Field)));
        Assert.Equal(takes == 0 ? [lines[0].Request] : [], StoppedReads.In(lines));
        Assert.All(lines.Skip(given), line => Assert.Contains(takes == 0 ? "not given to standard output" : "may be cut short or missing", line.Reason, StringComparison.Ordinal));
    }

    private AuditRecord AppLine() => new()
    {
        Tool = AuditTools.List,
        Client = new AuditClient(AuditActor.Agent, "claude-code", "1.0", null),
        Decision = AuditDecision.Denied,
        Method = AuditMethod.VaultLocked,
        Reason = "the app's own line",
        Vault = VaultKey,
    };

    private int Run(string command)
    {
        _harness.Prompt.Enqueue(_master);
        return _harness.Run([.. command.Split(' ').Select(word => word switch
        {
            "{saved}" => _saved,
            "{missing}" => Path.Combine(_harness.Directory, "missing", "saved.txt"),
            _ => word,
        }), .. new[] { "--vault", _harness.VaultPath }]);
    }

    // As the file holds it, since a reader leaves out the marks around a reference.
    private IEnumerable<string?> Written(string property) =>
        File.ReadAllLines(LogPath).Select(line => JsonElement.Parse(line).GetProperty(property).GetString());

    private IReadOnlyList<AuditEntry> Lines()
    {
        Assert.True(AuditReader.TryRead(LogPath, out var lines, out var unreadable, out var error), error);
        Assert.Equal(0, unreadable);
        return lines;
    }

    private void AssertNothingGiven(string command)
    {
        _harness.AssertExit(ExitCode.InternalError, Run(command));

        Assert.Empty(_harness.Out);
        Assert.Equal(0, _harness.Clipboard.SetCount);
        Assert.False(File.Exists(_saved));
        Assert.All(_values, value => Assert.DoesNotContain(value, _harness.Err, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("nothing was given", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A full disk behind standard output: it takes so many characters and no more.</summary>
    private sealed class FailingWriter(int takes) : TextWriter
    {
        internal int Taken { get; private set; }

        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

        public override void Write(char value)
        {
            if (Taken == takes)
            {
                throw new IOException("No space left on device");
            }

            Taken++;
        }
    }

    private void AssertSigned(int count)
    {
        using var vault = Vault.OpenReadOnly(_harness.VaultPath, _master);
        var key = Assert.IsType<AuditCheckpointKey>(AuditCheckpointKey.Read(vault, VaultIdentity.Of(Home, _harness.VaultPath)));
        var report = AuditChainVerifier.Verify(LogPath, null, [key]);

        Assert.Equal((AuditChainVerdict.Intact, count, 0), (report.Verdict, report.SignedRecords!.Value, report.UnsignedRecords));
    }
}
