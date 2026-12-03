using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// The tests that exist to catch a future well-meaning refactor rather than a present bug.
/// CONTRIBUTING.md makes tests on the secret path mandatory; these are that path's backstop.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SecretHygieneTests
{
    internal const string Master = "sentinel-master-7b21";
    internal const string SentinelPassword = "SENTINEL-PW-9f3c";
    internal const string SentinelUsername = "SENTINEL-USER-4a17";
    internal const string SentinelNotes = "SENTINEL-NOTES-c08e";
    internal const string SentinelUrl = "https://example.invalid/SENTINEL-URL-2d55";
    internal const string SentinelField = "SENTINEL-FIELD-5e02";
    internal const string SentinelPlainField = "SENTINEL-PLAIN-FIELD-a7d9";

    private static readonly string[] _everySentinel =
        [SentinelPassword, SentinelUsername, SentinelNotes, SentinelUrl, SentinelField, SentinelPlainField];

    /// <summary>The entry <c>env set hygiene GENERATED</c> lands on, for reading back with <c>get --field</c>.</summary>
    internal const string EnvPath = "env/hygiene/.env";

    /// <summary>
    /// Sweeps every verb in every shape that is not <c>--reveal</c> and asserts no field value
    /// appears anywhere in the output. This is what catches the change that helpfully echoes an
    /// entry back for confirmation, or logs the record it just wrote.
    /// </summary>
    [Theory]
    [InlineData(CliApp.ExitSuccess, "ls")]
    [InlineData(CliApp.ExitSuccess, "ls", "--flat")]
    [InlineData(CliApp.ExitSuccess, "get", "secrets/target")]
    [InlineData(CliApp.ExitSuccess, "rm", "secrets/target", "--yes")]
    [InlineData(CliApp.ExitSuccess, "env", "ls")]
    [InlineData(CliApp.ExitSuccess, "env", "ls", "hygiene")]
    [InlineData(CliApp.ExitSuccess, "env", "rm", "hygiene", "API_KEY", "--yes")]
    [InlineData(CliApp.ExitSuccess, "env", "ls", "--json")]
    [InlineData(CliApp.ExitSuccess, "env", "ls", "hygiene", "--json")]
    [InlineData(CliApp.ExitSuccess, "env", "ls", "hygiene", "--profiles")]
    [InlineData(CliApp.ExitSuccess, "env", "export", "hygiene")]
    [InlineData(CliApp.ExitSuccess, "env", "diff", "hygiene")]
    [InlineData(CliApp.ExitSuccess, "ls", "--json")]
    [InlineData(CliApp.ExitSuccess, "env", "tag", "hygiene", "secrets/target", "-p", "prod", "--yes")]
    [InlineData(CliApp.ExitSuccess, "env", "untag", "hygiene", "secrets/target", "--yes")]
    [InlineData(CliApp.ExitSuccess, "ls", "target")]
    [InlineData(CliApp.ExitSuccess, "ls", "target", "--json")]
    [InlineData(CliApp.ExitSuccess, "ls", "target", "--flat")]
    [InlineData(CliApp.ExitSuccess, "ls", "example.invalid")]
    [InlineData(CliApp.ExitSuccess, "show", "secrets/target")]
    [InlineData(CliApp.ExitSuccess, "show", "secrets/target", "--json")]
    [InlineData(CliApp.ExitSuccess, "rm", "secrets/target", "--field", "Region")]
    [InlineData(CliApp.ExitSuccess, "get", "secrets/target", "--field", "username")]
    [InlineData(CliApp.ExitSuccess, "get", "secrets/target", "--field", "notes")]
    [InlineData(CliApp.ExitSuccess, "set", "secrets/target", "--url", "https://changed.invalid")]
    [InlineData(CliApp.ExitSuccess, "set", "secrets/target", "--notes", "changed", "--generate")]
    [InlineData(CliApp.ExitSuccess, "get", "secrets/target", "--field", "API Secret")]
    [InlineData(CliApp.ExitSuccess, "set", "secrets/target", "--generate")]
    [InlineData(CliApp.ExitSuccess, "set", "secrets/new", "--generate", "--words", "6")]
    [InlineData(CliApp.ExitSuccess, "share", "ls", "--offline")]
    [InlineData(CliApp.ExitSuccess, "share", "ls", "--offline", "--json")]
    [InlineData(CliApp.ExitSuccess, "set", "secrets/target", "--generate", "--words", "6")]
    [InlineData(CliApp.ExitNotFound, "get", "secrets/absent")]
    [InlineData(CliApp.ExitSuccess, "clients")]
    [InlineData(CliApp.ExitSuccess, "clients", "--json")]
    [InlineData(CliApp.ExitNeedsFixing, "doctor")]
    [InlineData(CliApp.ExitNeedsFixing, "doctor", "--json")]
    public void NoVerb_LeaksAFieldValue_ToStdoutOrStderr(int exit, params string[] verb)
    {
        using var harness = new CliHarness();
        Seed(harness);

        harness.Prompt.Enqueue(Master);
        var args = verb.Concat(["--vault", harness.VaultPath]).ToArray();
        harness.AssertExit(exit, harness.Run(args));

        foreach (var sentinel in _everySentinel)
        {
            Assert.DoesNotContain(sentinel, harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, harness.Err, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// <c>set</c> with details names what it wrote and never the password it was handed: with <c>--password</c>, for a new
    /// item or one there, and without it for a new item, which asks for one.
    /// </summary>
    [Theory]
    [InlineData("secrets/target", "--password")]
    [InlineData("secrets/new", "--password")]
    [InlineData("secrets/new", null)]
    public void Set_WithDetailsAndPassword_NeverEchoesThePassword(string item, string? password)
    {
        using var harness = new CliHarness();
        Seed(harness);

        harness.Prompt.Enqueue(Master, SentinelPassword);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run(["set", item, "--username", "someone-else", .. new[] { password }.OfType<string>(), "--vault", harness.VaultPath]));

        foreach (var sentinel in _everySentinel)
        {
            Assert.DoesNotContain(sentinel, harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, harness.Err, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// <c>set</c> is swept with a value typed at its prompt, so its confirmation is the line under test: it names
    /// the item or the field it wrote and never the value it was handed.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Set_NeverEchoesTheValueItWasTyped_ForThePasswordOrAField(bool field)
    {
        using var harness = new CliHarness();
        Seed(harness);

        harness.Prompt.Enqueue(Master, field ? SentinelField : SentinelPassword);
        string[] shape = field ? ["--field", "API Secret"] : [];
        harness.AssertExit(CliApp.ExitSuccess, harness.Run(["set", "secrets/target", .. shape, "--vault", harness.VaultPath]));

        foreach (var sentinel in _everySentinel)
        {
            Assert.DoesNotContain(sentinel, harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, harness.Err, StringComparison.Ordinal);
        }
    }

    /// <summary><c>keypaste</c> alone on a terminal reads only the vault's header, so no field value reaches what it prints.</summary>
    [Fact]
    public void BareKeypaste_OnATerminal_LeaksNoFieldValue()
    {
        using var harness = new CliHarness { StdoutIsTerminal = true };
        Seed(harness);
        harness.Environment[VaultLocation.EnvironmentVariable] = harness.VaultPath;

        harness.AssertExit(CliApp.ExitSuccess, harness.Run());

        foreach (var sentinel in _everySentinel)
        {
            Assert.DoesNotContain(sentinel, harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, harness.Err, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// <c>env set</c> is swept separately because it is the one verb that is handed a value
    /// rather than reading one, and both of its input forms have to stay silent about it. The
    /// <c>KEY=value</c> form is the likelier accident: the value is right there in the arguments,
    /// which makes echoing it back in a confirmation message feel harmless.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnvSet_NeverEchoesTheValue_FromEitherInputForm(bool inlineValue)
    {
        using var harness = new CliHarness();
        Seed(harness);

        harness.Prompt.Enqueue(Master);
        if (!inlineValue)
        {
            harness.Prompt.Enqueue(SentinelPassword);
        }

        var exit = harness.Run(
            "env", "set", "hygiene",
            inlineValue ? "FRESH_KEY=" + SentinelPassword : "FRESH_KEY",
            "--vault", harness.VaultPath);

        Assert.Equal(CliApp.ExitSuccess, exit);
        Assert.DoesNotContain(SentinelPassword, harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelPassword, harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>env pull</c> handles more values at once than any other verb, and it is the only one
    /// that reports on input it refused. Both halves are swept.
    /// </summary>
    /// <remarks>
    /// The second half is the one that matters. The obvious phrasing of "line 3: unterminated
    /// quote" includes the line, and on a malformed <c>.env</c> the line is the secret — so a
    /// diagnostic is the likeliest place for a value to escape, not the summary.
    /// </remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnvPull_NeverEchoesAValue_FromTheFileOrFromADiagnostic(bool wellFormed)
    {
        using var harness = new CliHarness();
        Seed(harness);

        var body = wellFormed
            ? $"GOOD={SentinelPassword}\nOTHER={SentinelNotes}\n"
            : $"BAD-NAME={SentinelPassword}\nno equals {SentinelUsername}\nOPEN=\"{SentinelNotes}\n";

        var path = Path.Combine(harness.Directory, "sweep.env");
        File.WriteAllText(path, body);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(
            wellFormed ? CliApp.ExitSuccess : CliApp.ExitUsageError,
            harness.Run("env", "pull", "hygiene", path, "--yes", "--keep", "--vault", harness.VaultPath));

        foreach (var sentinel in _everySentinel)
        {
            Assert.DoesNotContain(sentinel, harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, harness.Err, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// <c>env export</c> is the one verb whose job is to put secrets somewhere readable, so the
    /// sweep asks a narrower question: they belong in the file, and nowhere else.
    /// </summary>
    /// <remarks>
    /// A dedicated fact rather than a row in the theory above, for two reasons. The theory appends
    /// <c>--vault</c> and cannot carry a per-harness output path; and <c>--stdout</c> is the second
    /// documented exception after <c>get --reveal</c> — there the secret on stdout <em>is</em> the
    /// command, so sweeping it would assert the opposite of what it promises. What is asserted for
    /// that form instead, in <c>EnvExportTests</c>, is that nothing leaks onto stderr, which is
    /// what keeps the pipe usable.
    /// </remarks>
    [Fact]
    public void EnvExport_PutsTheValuesInTheFile_AndNowhereOnTheTerminal()
    {
        using var harness = new CliHarness();
        Seed(harness);

        var path = Path.Combine(harness.Directory, "sweep.env");

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run(
            "env", "export", "hygiene", path, "--dotenv", "--yes", "--vault", harness.VaultPath);

        Assert.Equal(CliApp.ExitSuccess, exit);

        // The file is the point of the command, so it had better be in there.
        Assert.Contains(SentinelPassword, File.ReadAllText(path), StringComparison.Ordinal);

        Assert.DoesNotContain(SentinelPassword, harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelPassword, harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// A generated value is stored and never printed by the command that made it.
    /// </summary>
    /// <remarks>
    /// The only sweep here that cannot use a sentinel: nothing knows the value until it is read
    /// back. So the value is learned afterwards, from <c>get --reveal</c>, and the assertion is made
    /// against what the generating command had already written. The positive half — that a value of
    /// the right length exists at all — comes first, because a sweep for a string that was never
    /// produced passes for a <c>--generate</c> that silently did nothing.
    /// </remarks>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void AGeneratedValue_IsStored_AndNeverPrintedByTheCommandThatMadeIt(bool entry, bool words)
    {
        using var harness = new CliHarness();
        Seed(harness);

        var target = entry ? "generated/target" : EnvPath;
        string[] shape = words ? ["--generate", "--words", "6"] : ["--generate"];

        harness.Prompt.Enqueue(Master);
        var exit = entry
            ? harness.Run([.. new[] { "set", target }, .. shape, .. new[] { "--vault", harness.VaultPath }])
            : harness.Run([.. new[] { "env", "set", "hygiene", "GENERATED" }, .. shape, .. new[] { "--vault", harness.VaultPath }]);

        Assert.Equal(CliApp.ExitSuccess, exit);

        var whileGenerating = harness.Out + harness.Err;
        harness.Stdout.GetStringBuilder().Clear();
        harness.Stderr.GetStringBuilder().Clear();

        harness.Prompt.Enqueue(Master);
        string[] field = entry ? [] : ["--field", "GENERATED"];
        Assert.Equal(CliApp.ExitSuccess, harness.Run([.. new[] { "get", target }, .. field, .. new[] { "--reveal", "--vault", harness.VaultPath }]));

        var value = harness.Out.Trim();

        // The positive half, in whichever unit was asked for.
        if (words)
        {
            Assert.Equal(6, value.Split(PasswordGenerator.DefaultSeparator).Length);
        }
        else
        {
            Assert.Equal(20, value.Length);
        }

        Assert.DoesNotContain(value, whileGenerating, StringComparison.Ordinal);
    }

    /// <summary>
    /// The master password must never be echoed, and the buffer the CLI was handed must be
    /// zeroed by the time the command returns. That is what keeps the zeroing promise
    /// honest one layer up, and it is only assertable because the prompt returns a
    /// <c>SecretBuffer</c> rather than a <see cref="string"/>.
    /// </summary>
    [Fact]
    public void MasterPassword_IsReadWithoutEcho_AndTheBufferIsZeroedAfterwards()
    {
        using var harness = new CliHarness();
        Seed(harness);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("ls", "--vault", harness.VaultPath));

        Assert.DoesNotContain(Master, harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(Master, harness.Err, StringComparison.Ordinal);

        // The master password went through ReadSecret, not the echoing ReadLine.
        Assert.Contains(harness.Prompt.SecretPrompts, p => p.Contains("Master", StringComparison.Ordinal));

        // Inspects the backing array, not just Value — a disposed buffer reports an empty span
        // regardless, so asserting on Value alone would pass even if nothing had been wiped.
        Assert.NotEmpty(harness.Prompt.IssuedSecrets);
        foreach (var issued in harness.Prompt.IssuedSecrets)
        {
            Assert.True(issued.IsZeroed, "a secret buffer handed to the CLI was not zeroed");
        }
    }

    /// <summary>
    /// Prompts are wired to stderr in the real program, not merely by convention in the fakes.
    /// Without this, every other "stdout is clean" assertion would only prove the harness is
    /// clean.
    /// </summary>
    [Fact]
    public void CreateDefault_WiresPromptsToStderr_NotStdout()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var context = CliContext.CreateDefault(stdout, stderr);

        Assert.Same(stderr, context.Stderr);
        Assert.Same(stdout, context.Stdout);

        // A prompt written now must land in stderr. ReadLine is not called, so nothing blocks.
        context.Stderr.Write("probe");
        Assert.Contains("probe", stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(stdout.ToString());
    }

    /// <summary>The real program creates vaults at, and calls a vault weak against, the production key derivation, whatever cost the tests use.</summary>
    [Fact]
    public void CreateDefault_UsesTheProductionKeyDerivation()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.Same(KeyDerivationPolicy.Production, CliContext.CreateDefault(stdout, stderr).KeyDerivation);
    }

    /// <summary>
    /// The token verbs, swept as the theory above sweeps the rest. A theory of its own because each
    /// of them needs a token to act on and a keypaste home of the harness's own: <c>create</c> and
    /// <c>revoke</c> take the vault's claim and <c>bundle</c> writes an audit line, and neither may
    /// touch the home of whoever runs the suite. <c>create</c>'s stdout is the token and nothing else.
    /// </summary>
    [Theory]
    [InlineData("token", "create", "second", "--scope", "read:hygiene/dev/*")]
    [InlineData("token", "create", "second", "--scope", "read:hygiene/dev/*", "--json")]
    [InlineData("token", "ls")]
    [InlineData("token", "ls", "--json")]
    [InlineData("token", "revoke", "sweep")]
    [InlineData("token", "bundle", "sweep", "-o", "sweep.kpb")]
    public void NoTokenVerb_LeaksAFieldValue_ToStdoutOrStderr(params string[] verb)
    {
        using var harness = new CliHarness();
        Seed(harness);
        harness.Environment[Core.Audit.KeypasteHome.EnvironmentVariable] = harness.Directory;

        harness.Prompt.Enqueue(Master);
        Assert.Equal(CliApp.ExitSuccess, harness.Run("token", "create", "sweep", "--scope", "read:hygiene/dev/*", "--vault", harness.VaultPath));
        var token = harness.Out.Trim();
        harness.Environment[Commands.RunWithToken.EnvironmentVariable] = token;
        harness.Stdout.GetStringBuilder().Clear();
        harness.Stderr.GetStringBuilder().Clear();

        harness.Prompt.Enqueue(Master);
        var args = verb.Select(arg => arg.EndsWith(".kpb", StringComparison.Ordinal) ? Path.Combine(harness.Directory, arg) : arg)
            .Concat(["--vault", harness.VaultPath])
            .ToArray();
        Assert.Equal(CliApp.ExitSuccess, harness.Run(args));

        foreach (var sentinel in new[] { SentinelPassword, SentinelUsername, SentinelNotes, SentinelUrl, token })
        {
            Assert.DoesNotContain(sentinel, harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, harness.Err, StringComparison.Ordinal);
        }

        if (verb[1] == "create" && !verb.Contains("--json"))
        {
            Assert.True(Core.Tokens.TokenSecret.TryParse(harness.Out.Trim(), out _, out _));
        }
    }

    /// <summary>
    /// <c>share</c> is handed the fields it encrypts and makes the key that opens them. Neither may
    /// reach the terminal, with one exception the person asked for: the link itself, alone on stdout,
    /// under <c>--print</c>.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Share_NeverPrintsAFieldValueOrTheKey_ExceptTheLinkUnderPrint(bool print)
    {
        using var harness = new CliHarness();
        using var server = new FakeShareServer();
        Seed(harness);
        harness.Environment[Core.Audit.KeypasteHome.EnvironmentVariable] = Path.Combine(harness.Directory, "home");
        TestAccount.SignIn(Path.Combine(harness.Directory, "home"));
        TestAccount.AgreeToTerms(Path.Combine(harness.Directory, "home"));
        string? copied = null;
        harness.ClearStrategy.DuringWait = () => copied = harness.Clipboard.Content;

        harness.Prompt.Enqueue(Master);
        string[] args = ["share", "secrets/target", "--field", "login", "--vault", harness.VaultPath];
        var exit = CliApp.Run(print ? [.. args, "--print"] : args, harness.NewContext(shareTransport: server));

        Assert.Equal(CliApp.ExitSuccess, exit);
        var link = print ? harness.Out.Trim() : copied;
        Assert.True(Core.Sharing.ShareLink.TryParse(link!, out _, out var key));
        Assert.Equal(print ? link + Environment.NewLine : string.Empty, harness.Out);
        Assert.DoesNotContain(key, harness.Err, StringComparison.Ordinal);

        foreach (var sentinel in _everySentinel)
        {
            Assert.DoesNotContain(sentinel, harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, harness.Err, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, server.Transcript, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(key, server.Transcript, StringComparison.Ordinal);
    }

    /// <summary>Adds <c>services/&lt;title&gt;</c>, expired, tagged <paramref name="tag"/> and holding <paramref name="key"/> with the notes sentinel.</summary>
    private static void ExpiredHolder(Vault vault, string title, string tag, string key)
    {
        var name = new EntryName("services", title);
        vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = title, Password = "login" });
        Assert.True(vault.SetFields(name, [new FieldWrite(key, SentinelNotes)]));
        Assert.True(vault.AddTag(name, tag));
        vault.SetExpiryUnchecked(name, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    private static void Seed(CliHarness harness)
    {
        harness.Prompt.Interactive = false;
        harness.Prompt.Enqueue(Master, Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("init", harness.VaultPath));

        harness.Prompt.Enqueue(Master, SentinelPassword);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("set", "secrets/target", "--vault", harness.VaultPath));
        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run(
            "set", "secrets/target",
            "--vault", harness.VaultPath,
            "--username", SentinelUsername,
            "--url", SentinelUrl,
            "--notes", SentinelNotes));

        // An env variable whose value is the same sentinel, so `env ls` and `env rm` are swept
        // against a real secret rather than an empty project.
        harness.Prompt.Enqueue(Master, SentinelPassword);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("env", "set", "hygiene", "API_KEY", "--vault", harness.VaultPath));

        // Custom fields, one protected and one plain, so the sweep covers what `show` names.
        harness.Prompt.Enqueue(Master, SentinelField);
        Assert.Equal(CliApp.ExitSuccess, harness.Run("set", "secrets/target", "--field", "API Secret", "--vault", harness.VaultPath));
        harness.Prompt.Enqueue(Master, SentinelPlainField);
        Assert.Equal(CliApp.ExitSuccess, harness.Run("set", "secrets/target", "--field", "Region", "--plain", "--vault", harness.VaultPath));

        harness.Stdout.GetStringBuilder().Clear();
        harness.Stderr.GetStringBuilder().Clear();
    }

    [Fact]
    public void EnvExportReferences_NeverContainsAValue()
    {
        using var harness = new CliHarness();
        Seed(harness);
        var path = Path.Combine(harness.Directory, ".env.keypaste");

        harness.Prompt.Enqueue(Master);
        Assert.Equal(CliApp.ExitSuccess, harness.Run("env", "export", "hygiene", "--vault", harness.VaultPath));
        harness.Prompt.Enqueue(Master);
        Assert.Equal(CliApp.ExitSuccess, harness.Run("env", "export", "hygiene", path, "--vault", harness.VaultPath));

        Assert.Contains("kp://hygiene/dev/API_KEY", harness.Out + File.ReadAllText(path), StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelPassword, harness.Out + harness.Err + File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void EnvDiff_NeverPrintsAValue()
    {
        using var harness = new CliHarness();
        Seed(harness);

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            ProjectVariables.Set(vault, "hygiene", "prod", "API_KEY", SentinelPassword);
            ExpiredHolder(vault, "Other", "env:hygiene:prod", "OTHER");
            vault.Save();
        }

        harness.Prompt.Enqueue(Master);
        Assert.Equal(CliApp.ExitSuccess, harness.Run("env", "diff", "hygiene", "--vault", harness.VaultPath));

        Assert.Contains("same value in dev and prod", harness.Out, StringComparison.Ordinal);
        Assert.Contains("OTHER", harness.Out, StringComparison.Ordinal);
        foreach (var sentinel in new[] { SentinelPassword, SentinelNotes })
        {
            Assert.DoesNotContain(sentinel, harness.Out + harness.Err, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RunReferenceFailure_NeverPrintsAValue()
    {
        using var harness = new CliHarness();
        Seed(harness);
        harness.ConsoleStyle.Terminal = true;

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            ExpiredHolder(vault, "Stale", "env:hygiene", "STALE_KEY");
            vault.Save();
        }

        var file = Path.Combine(harness.Directory, "refs.env");
        File.WriteAllText(file, "API=kp://hygiene/dev/API_KEY\nNOPE=kp://hygiene/dev/ABSENT\nUSER=kp:///secrets/target#username\n");

        harness.Prompt.Enqueue(Master);
        Assert.Equal(CliApp.ExitInternalError, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Contains("NOPE", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("STALE_KEY", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.ProcessLauncher.Started);
        foreach (var sentinel in new[] { SentinelPassword, SentinelUsername, SentinelNotes })
        {
            Assert.DoesNotContain(sentinel, harness.Out + harness.Err, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A run Terminal starts for the app's Run confirmation says it is starting and summarises the set,
    /// or says why nothing started. None of those lines may carry a value or the pass, which is a bearer
    /// for its one run; a malformed pass is not repeated either, since it may be a secret pasted into
    /// the wrong place.
    /// </summary>
    [Fact]
    public async Task RunConfirmedInTheApp_NeverPrintsAValueOrThePass()
    {
        using var harness = new CliHarness();
        Seed(harness);
        harness.ConsoleStyle.Terminal = true;
        var pipe = "keypaste-tests-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
        harness.Environment[Core.Ipc.ApproverEndpoint.EnvironmentVariable] = pipe;
        harness.Environment[Core.Audit.KeypasteHome.EnvironmentVariable] = harness.Directory;
        var command = UnlockedOwner.InTerminal("deploy");

        await using var owner = UnlockedOwner.Start(harness, pipe, Master, Core.Approval.ApprovalAnswer.Denied);
        var released = owner.Confirm("hygiene", EnvProfileNames.Default, harness.WorkingDirectory, command);
        var changed = owner.Confirm("hygiene", EnvProfileNames.Default, harness.WorkingDirectory, command);

        int RunWith(string pass)
        {
            harness.Environment[Core.Approval.LaunchPasses.EnvironmentVariable] = pass;
            return harness.Run(["run", "--session", "--vault", harness.VaultPath, "hygiene", "--", .. command]);
        }

        Assert.Equal(CliApp.ExitSuccess, RunWith(released));
        Assert.Equal(CliApp.ExitInternalError, RunWith(released));
        owner.Edit(vault => ProjectVariables.Set(vault, "hygiene", "ADDED", SentinelNotes));
        Assert.Equal(CliApp.ExitInternalError, RunWith(changed));
        Assert.Equal(CliApp.ExitUsageError, RunWith(SentinelPassword));

        // The positive half: the set was released, and every line under test was printed.
        Assert.Equal(SentinelPassword, harness.ProcessLauncher.Environment["API_KEY"]);
        Assert.Contains("starting with hygiene", harness.Err, StringComparison.Ordinal);
        Assert.Contains("1 injected", harness.Err, StringComparison.Ordinal);
        Assert.Contains("expired or was already used", harness.Err, StringComparison.Ordinal);
        Assert.Contains("variables changed after you started the run", harness.Err, StringComparison.Ordinal);
        Assert.Contains("does not hold a run started", harness.Err, StringComparison.Ordinal);

        foreach (var sentinel in _everySentinel.Concat([released, changed]))
        {
            Assert.DoesNotContain(sentinel, harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, harness.Err, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// <c>import</c> reads every value of another vault and prints its plan, its refusals and its
    /// count; the swept vault is the source, copied whole and previewed, into a second one.
    /// </summary>
    [Fact]
    public void Import_NeverEchoesAValue_FromTheVaultItCopies()
    {
        using var harness = new CliHarness();
        Seed(harness);
        harness.Environment[Core.Audit.KeypasteHome.EnvironmentVariable] = Path.Combine(harness.Directory, "home");

        var target = Path.Combine(harness.Directory, "target.kdbx");
        harness.Prompt.Enqueue(Master, Master);
        Assert.Equal(CliApp.ExitSuccess, harness.Run("init", target));

        // The last shape is refused, since keypaste's own group takes no import, so its refusal is swept too.
        foreach (var (shape, exit) in new (string[] Shape, int Exit)[]
        {
            (["--dry-run"], CliApp.ExitSuccess),
            ([], CliApp.ExitSuccess),
            (["--into", ".keypaste"], CliApp.ExitUsageError),
        })
        {
            harness.Prompt.Enqueue(Master, Master);
            harness.AssertExit(exit, harness.Run(["import", harness.VaultPath, "--vault", target, .. shape]));
        }

        Assert.Contains("copied into vault", harness.Err, StringComparison.Ordinal);
        foreach (var sentinel in new[] { SentinelPassword, SentinelUsername, SentinelNotes, SentinelUrl, Master })
        {
            Assert.DoesNotContain(sentinel, harness.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, harness.Err, StringComparison.Ordinal);
        }
    }
}
