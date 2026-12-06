using System.CommandLine;
using Keypaste.Cli.Commands;
using Keypaste.Core.Launch;
using Keypaste.Core.Tests;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste run</c> at the command level.
/// </summary>
/// <remarks>
/// Everything the child actually sees is decided before it starts — the file name, the argument
/// list, and the environment — so all of that is asserted here against a fake launcher. What
/// cannot be reached in-process is inherited stdio and real signals, and those are gated by
/// <c>scripts/verify-run-injection.sh</c> and <c>scripts/verify-run-signals.sh</c>.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class RunCommandTests
{
    internal const string Master = "run-master-pw";

    private static CliHarness Seeded(params (string Key, string Value)[] variables)
    {
        var harness = new CliHarness();
        harness.SeedVault(Master);

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            foreach (var (key, value) in variables)
            {
                ProjectVariables.Set(vault, "dev", key, value);
            }

            vault.Save();
        }

        harness.Stdout.GetStringBuilder().Clear();
        harness.Stderr.GetStringBuilder().Clear();
        return harness;
    }

    // ---- the separator -----------------------------------------------------------------

    [Fact]
    public void WithNoSeparator_NothingIsPassed()
    {
        Assert.Null(Syntax.Passed(CliApp.Parse(["run", "dev"])));
    }

    [Fact]
    public void EverythingAfterTheFirstSeparator_IsPassed_AndOnlyWhatIsBeforeItIsKeypastes()
    {
        var line = CliApp.Parse(["run", "dev", "--vault", "v.kdbx", "--", "npm", "start"]);

        Assert.Equal(["npm", "start"], Syntax.Passed(line)!);
        Assert.Equal(["dev"], RunCommand.Projects(line));
        Assert.Equal("v.kdbx", line.GetValue(CliOptions.Vault));
    }

    /// <summary>
    /// The right-hand side is exempt from option parsing, so a flag keypaste also understands still belongs to the child.
    /// </summary>
    [Fact]
    public void TheChildsOwnFlags_AreLeftAlone()
    {
        var line = CliApp.Parse(["run", "dev", "--vault", "mine", "--", "mytool", "--vault", "theirs"]);

        Assert.Equal(["mytool", "--vault", "theirs"], Syntax.Passed(line)!);
        Assert.Equal("mine", line.GetValue(CliOptions.Vault));
    }

    /// <summary>Only the first separator is a boundary; <c>git log -- path</c> has to survive.</summary>
    [Fact]
    public void ALaterSeparator_StaysInTheChildsCommand()
    {
        Assert.Equal(["git", "log", "--", "src/"], Syntax.Passed(CliApp.Parse(["run", "dev", "--", "git", "log", "--", "src/"]))!);
    }

    [Fact]
    public void WithNothingAfterTheSeparator_ThereIsASeparatorButNoCommand()
    {
        Assert.Equal([], Syntax.Passed(CliApp.Parse(["run", "dev", "--"]))!);
    }

    // ---- usage -------------------------------------------------------------------------

    [Fact]
    public void Help_GoesToStdout_EvenWithNoSeparator()
    {
        using var harness = new CliHarness();

        var exit = harness.Run("run", "--help");

        Assert.Equal(CliApp.ExitSuccess, exit);
        Assert.StartsWith("run a command with a project's values in its environment", harness.Out, StringComparison.Ordinal);
        Assert.Contains("keypaste run [<project>] [flags] -- <command> [args...]", harness.Out, StringComparison.Ordinal);
        Assert.Contains("--project <name>", harness.Out, StringComparison.Ordinal);
        Assert.Empty(harness.Err);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("run", "dev")]
    [InlineData("run", "dev", "--")]
    [InlineData("run", "--", "npm")]
    [InlineData("run", "dev", "extra", "--", "npm")]
    public void MalformedInvocations_AreUsageErrors_AndStartNothing(params string[] args)
    {
        using var harness = new CliHarness();

        var exit = harness.Run(args);

        Assert.Equal(CliApp.ExitUsageError, exit);
        Assert.NotEmpty(harness.Err);
        Assert.Empty(harness.Out);
        Assert.Empty(harness.ProcessLauncher.Started);
    }

    [Fact]
    public void UnknownProject_ExitsNotFound_AndStartsNothing()
    {
        using var harness = Seeded(("API_KEY", "v"));

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("run", "absent", "--vault", harness.VaultPath, "--", "npm", "start");

        Assert.Equal(CliApp.ExitNotFound, exit);
        Assert.Empty(harness.ProcessLauncher.Started);
    }

    [Fact]
    public void WrongMasterPassword_ExitsAuthFailed_AndStartsNothing()
    {
        using var harness = Seeded(("API_KEY", "v"));

        harness.Prompt.Enqueue("not-the-password");
        var exit = harness.Run("run", "dev", "--vault", harness.VaultPath, "--", "npm", "start");

        Assert.Equal(CliApp.ExitAuthFailed, exit);
        Assert.Empty(harness.ProcessLauncher.Started);
    }

    // ---- injection ---------------------------------------------------------------------

    [Fact]
    public void TheCommandAndItsArgumentsArePassedThroughExactly()
    {
        using var harness = Seeded(("API_KEY", "v"));

        harness.Prompt.Enqueue(Master);
        harness.Run("run", "dev", "--vault", harness.VaultPath, "--", "npm", "run", "build -- --flag");

        var started = Assert.Single(harness.ProcessLauncher.Started);
        Assert.Equal("npm", started.FileName);
        Assert.Equal(["run", "build -- --flag"], started.Arguments);
    }

    [Fact]
    public void TheProjectsVariablesReachTheChild()
    {
        using var harness = Seeded(("API_KEY", "sk_live_x"), ("EMPTY", ""));

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("run", "dev", "--vault", harness.VaultPath, "--", "node", "server.js");

        Assert.Equal(CliApp.ExitSuccess, exit);
        Assert.Equal("sk_live_x", harness.ProcessLauncher.Environment["API_KEY"]);
        Assert.Equal("", harness.ProcessLauncher.Environment["EMPTY"]);
    }

    /// <summary>
    /// The inherited environment survives — a child that lost <c>HOME</c> or <c>PATH</c> would be
    /// useless — and the vault wins where the two disagree, which is the point of asking for it.
    /// </summary>
    [Fact]
    public void TheParentEnvironmentIsInherited_AndTheVaultWinsOnConflict()
    {
        using var harness = Seeded(("DATABASE_URL", "from-vault"));
        harness.Environment["UNRELATED"] = "from-parent";
        harness.Environment["DATABASE_URL"] = "stale-shell-value";

        harness.Prompt.Enqueue(Master);
        harness.Run("run", "dev", "--vault", harness.VaultPath, "--", "node");

        Assert.Equal("from-parent", harness.ProcessLauncher.Environment["UNRELATED"]);
        Assert.Equal("from-vault", harness.ProcessLauncher.Environment["DATABASE_URL"]);
    }

    [Fact]
    public void AProjectThatDefinesPath_IsAllowed_AndWarnedAbout()
    {
        using var harness = Seeded(("PATH", "/opt/toolchain/bin"));

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("run", "dev", "--vault", harness.VaultPath, "--", "node");

        Assert.Equal(CliApp.ExitSuccess, exit);
        Assert.Contains("defines PATH", harness.Err, StringComparison.Ordinal);
        Assert.Single(harness.ProcessLauncher.Started);
    }

    // ---- exit codes --------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(42)]
    [InlineData(130)]
    public void TheChildsExitCodeBecomesKeypastes(int code)
    {
        using var harness = Seeded(("A", "v"));
        harness.ProcessLauncher.Result = new ChildResult(ChildOutcome.Exited, code, string.Empty);

        harness.Prompt.Enqueue(Master);
        Assert.Equal(code, harness.Run("run", "dev", "--vault", harness.VaultPath, "--", "node"));
    }

    [Fact]
    public void A_run_a_signal_stopped_before_its_child_started_exits_128_plus_the_signal_and_says_so()
    {
        using var harness = Seeded(("A", "value-5e2a"));
        harness.ProcessLauncher.Result = new ChildResult(ChildOutcome.Interrupted, 143, "received SIGTERM");

        harness.Prompt.Enqueue(Master);
        Assert.Equal(143, harness.Run("run", "dev", "--vault", harness.VaultPath, "--", "node"));
        Assert.Contains("keypaste run: received SIGTERM, so nothing was started", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("value-5e2a", harness.Err + harness.Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// One fact rather than a theory: <see cref="ChildOutcome"/> is internal, and a public test
    /// method cannot take it as a parameter without leaking the type out of the CLI.
    /// </summary>
    [Fact]
    public void AChildThatNeverStarted_ReportsTheShellsCode()
    {
        (ChildOutcome Outcome, int Expected)[] cases =
        [
            (ChildOutcome.NotFound, CliApp.ExitCommandNotFound),
            (ChildOutcome.NotExecutable, CliApp.ExitCommandNotExecutable),
            (ChildOutcome.Failed, CliApp.ExitInternalError),
        ];

        foreach (var (outcome, expected) in cases)
        {
            using var harness = Seeded(("A", "v"));
            harness.ProcessLauncher.Result = new ChildResult(outcome, 0, "could not start it");

            harness.Prompt.Enqueue(Master);
            var exit = harness.Run("run", "dev", "--vault", harness.VaultPath, "--", "nope");

            Assert.Equal(expected, exit);
            Assert.Contains("keypaste run:", harness.Err, StringComparison.Ordinal);
        }
    }

    // ---- lifetime ----------------------------------------------------------------------

    /// <summary>
    /// A child can run for hours, and holding a decrypted vault open for all of it is not
    /// something a credential tool gets to do. The master password buffer being zeroed is
    /// observable proof the session closed, since <c>VaultSession.Open</c> disposes it on return.
    /// </summary>
    [Fact]
    public void TheVaultIsClosedBeforeTheChildStarts()
    {
        using var harness = Seeded(("A", "v"));

        var zeroedWhenTheChildStarted = false;
        harness.ProcessLauncher.OnRun = () =>
            zeroedWhenTheChildStarted = harness.Prompt.IssuedSecrets.TrueForAll(s => s.IsZeroed);

        harness.Prompt.Enqueue(Master);
        harness.Run("run", "dev", "--vault", harness.VaultPath, "--", "node");

        Assert.Single(harness.ProcessLauncher.Started);
        Assert.True(zeroedWhenTheChildStarted, "the master password was still live when the child started");
    }

    // ---- profiles and reference files -------------------------------------------------

    [Fact]
    public void Run_WithProfile_InjectsThatProfile()
    {
        using var harness = Profiled();

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--stage", "staging", "acme-api", "--vault", harness.VaultPath, "--", "node"));

        Assert.Equal("staging-db", harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.False(harness.ProcessLauncher.Environment.ContainsKey("STRIPE_KEY"));
        Assert.Empty(harness.Err);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitNotFound, harness.Run("run", "--stage", "qa", "acme-api", "--vault", harness.VaultPath, "--", "node"));
        Assert.Contains("'acme-api' has no 'qa' stage", harness.Err, StringComparison.Ordinal);

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--stage", "QA", "acme-api", "--vault", harness.VaultPath, "--", "node"));
        Assert.Single(harness.ProcessLauncher.Started);
    }

    [Fact]
    public void Run_InfersTheProjectFromProjectsJson()
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api");

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));
        Assert.Equal("dev-db", harness.ProcessLauncher.Environment["DATABASE_URL"]);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--stage", "staging", "--vault", harness.VaultPath, "--", "node"));
        Assert.Equal("staging-db", harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.DoesNotContain("resolving", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_InAFolderMappedToAStage_UsesThatStageUnlessPNamesOne()
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api", "staging");

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));
        Assert.Equal("staging-db", harness.ProcessLauncher.Environment["DATABASE_URL"]);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--stage", "dev", "--vault", harness.VaultPath, "--", "node"));
        Assert.Equal("dev-db", harness.ProcessLauncher.Environment["DATABASE_URL"]);
    }

    /// <summary>A reference's ID finds its variable after a rename; the run starts and says how to write the reference now.</summary>
    [Fact]
    public void Run_EnvFile_ResolvesARenamedVariableByItsId_AndWarnsWithTheReferenceToWrite()
    {
        using var harness = Profiled();
        string id;

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            id = Core.Projects.ProjectRecords.Ensure(vault, "acme-api").Record!.Variables.Single(variable => variable.Field == "STRIPE_KEY").Id;
            vault.EditItem(ProjectVariables.Home("acme-api"), new Core.ItemEdit { Fields = [new Core.FieldEdit("STRIPE_KEY", "STRIPE_SECRET")] });
            vault.Save();
        }

        var file = Write(harness, "refs.env", $"STRIPE=kp://acme-api/dev/STRIPE_KEY?id={id}\n");
        harness.ConsoleStyle.Terminal = true;

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Equal("sk_dev", harness.ProcessLauncher.Environment["STRIPE"]);

        // The listing names the variable injected, as the app's prompt does, not only the one the file spells.
        Assert.Contains("  ✓ STRIPE              kp://acme-api/dev STRIPE_SECRET (file says STRIPE_KEY)\n", harness.Err.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains($"warning: STRIPE (kp://acme-api/dev/STRIPE_KEY?id={id}): its variable is now acme-api/STRIPE_SECRET", harness.Err, StringComparison.Ordinal);
        Assert.Contains($"write STRIPE=kp://acme-api/dev/STRIPE_SECRET?id={id}", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_dev", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A name and an ID that name two live variables are refused, since the listing would name one while the other's value left.</summary>
    [Fact]
    public void Run_EnvFile_RefusesANameAndAnIdNamingTwoVariables_AndStartsNothing()
    {
        using var harness = Profiled();
        string id;

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            id = Core.Projects.ProjectRecords.Ensure(vault, "acme-api").Record!.Variables.Single(variable => variable.Field == "STRIPE_KEY").Id;
            vault.Save();
        }

        var file = Write(harness, "refs.env", $"PUBLIC=kp://acme-api/dev/DATABASE_URL?id={id}\n");

        harness.Prompt.Enqueue(Master);
        Assert.NotEqual(CliApp.ExitSuccess, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Empty(harness.ProcessLauncher.Started);
        Assert.Contains("names acme-api/DATABASE_URL by name and acme-api/STRIPE_KEY by its ID", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_dev", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("dev-db", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>An ID that names another project's variable never redirects a file to it: the run is refused and nothing starts.</summary>
    [Fact]
    public void Run_EnvFile_RefusesAnIdNamingAnotherProjectsVariable_AndStartsNothing()
    {
        using var harness = Profiled();
        string id;

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            ProjectVariables.Set(vault, "billing", "BILLING_KEY", "billing-sentinel");
            id = Core.Projects.ProjectRecords.Ensure(vault, "billing").Record!.Variables.Single().Id;
            vault.Save();
        }

        var file = Write(harness, "refs.env", $"STRIPE=kp://acme-api/dev/STRIPE_KEY?id={id}\n");

        harness.Prompt.Enqueue(Master);
        Assert.NotEqual(CliApp.ExitSuccess, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Empty(harness.ProcessLauncher.Started);
        Assert.Contains("billing/BILLING_KEY, a variable of another project", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("billing-sentinel", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_dev", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_EnvFile_ResolvesReferences()
    {
        using var harness = Profiled();
        var file = Write(harness, "refs.env", "DB=kp://acme-api/staging/DATABASE_URL\nSTRIPE_SECRET_KEY=kp://acme-api/dev/STRIPE_KEY\nGH=kp:///work/github#username\n");

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        var environment = harness.ProcessLauncher.Environment;
        Assert.Equal("staging-db", environment["DB"]);
        Assert.Equal("sk_dev", environment["STRIPE_SECRET_KEY"]);
        Assert.Equal("octocat", environment["GH"]);
        Assert.False(environment.ContainsKey("DATABASE_URL"));
    }

    [Fact]
    public void Run_EnvFileOfLiteralsOnly_IsRefusedWithoutShowingAValueOrAskingForThePassword()
    {
        using var harness = Profiled();
        harness.Prompt.PromptsSeen.Clear();
        var file = Write(harness, "plain.env", "STRIPE_SECRET=sk_live_51Habc123\nDB_PASSWORD=hunter2\n");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Contains("names no kp:// reference", harness.Err, StringComparison.Ordinal);
        foreach (var value in new[] { "sk_live_51Habc123", "hunter2" })
        {
            Assert.DoesNotContain(value, harness.Err, StringComparison.Ordinal);
            Assert.DoesNotContain(value, harness.Out, StringComparison.Ordinal);
        }

        Assert.Empty(harness.ProcessLauncher.Started);
        Assert.Empty(harness.Prompt.PromptsSeen);
    }

    [Theory]
    [InlineData("A=kp://acme-api/dev/STRIPE_KEY\nA=kp://acme-api/staging/DATABASE_URL\n", "line 2: 'A' is set more than once")]
    [InlineData("A=kp://acme-api/dev/STRIPE_KEY\nB=kp://\n", "line 2: 'B' is not a usable reference")]
    public void Run_EnvFileProblem_NamesItsLineOnce(string content, string expected)
    {
        using var harness = Profiled();
        var file = Write(harness, "refs.env", content);

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Contains("  " + expected, harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("line 2: line 2:", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ProfileFlag_RewritesTheFilesProfiles()
    {
        using var harness = Profiled();
        var file = Write(harness, "refs.env", "DB=kp://acme-api/staging/DATABASE_URL\nGH=kp:///work/github#username\n");

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--env-file", file, "--stage", "dev", "--vault", harness.VaultPath, "--", "node"));

        Assert.Equal("dev-db", harness.ProcessLauncher.Environment["DB"]);
        Assert.Equal("octocat", harness.ProcessLauncher.Environment["GH"]);
        Assert.Contains("stage dev", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>One committed file serves every stage: -p, then the stage chosen in this terminal there, then the folder's saved stage.</summary>
    [Theory]
    [InlineData("staging", null, null, "staging-db")]
    [InlineData("dev", null, "staging", "staging-db")]
    [InlineData("dev", "staging", null, "staging-db")]
    [InlineData("staging", "dev", null, "dev-db")]
    [InlineData("dev", "dev", "staging", "staging-db")]
    public void Run_AStageFreeFile_ResolvesToTheStageChosenAtRunTime(string folderStage, string? terminalStage, string? flag, string expected)
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api", folderStage);
        Write(harness, Core.EnvReferenceFile.FileName, "DB=kp://acme-api/DATABASE_URL\n");

        if (terminalStage is not null)
        {
            harness.Environment[Core.Shell.HookState.EnvironmentVariable] = TerminalState(harness, "acme-api", chosen: terminalStage);
        }

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run(["run", .. flag is null ? Array.Empty<string>() : ["--stage", flag], "--vault", harness.VaultPath, "--", "node"]));

        Assert.Equal(expected, harness.ProcessLauncher.Environment["DB"]);
        Assert.Contains($"stage {expected[..expected.IndexOf('-', StringComparison.Ordinal)]}", harness.Err, StringComparison.Ordinal);
        Assert.False(harness.ProcessLauncher.Environment.ContainsKey(Core.Shell.HookState.EnvironmentVariable));
    }

    [Fact]
    public void Run_AStageFreeFile_TakesOnlyAStageChosenInTheTerminalForThisFolder()
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api");
        Write(harness, Core.EnvReferenceFile.FileName, "DB=kp://acme-api/DATABASE_URL\n");

        // A stage loaded without being chosen is the folder's own, so the folder's saved stage decides.
        harness.Environment[Core.Shell.HookState.EnvironmentVariable] = TerminalState(harness, "acme-api", loaded: "staging");
        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));
        Assert.Equal("dev-db", harness.ProcessLauncher.Environment["DB"]);

        harness.Environment[Core.Shell.HookState.EnvironmentVariable] = TerminalState(harness, "acme-api", chosen: "staging", folder: harness.Directory);
        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));
        Assert.Equal("dev-db", harness.ProcessLauncher.Environment["DB"]);
    }

    [Fact]
    public void Run_InAMappedFolderWithNoFile_TakesTheStageChosenInTheTerminal_ButANamedProjectDoesNot()
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api");
        harness.Environment[Core.Shell.HookState.EnvironmentVariable] = TerminalState(harness, "acme-api", chosen: "staging");

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));
        Assert.Equal("staging-db", harness.ProcessLauncher.Environment["DATABASE_URL"]);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--stage", "dev", "--vault", harness.VaultPath, "--", "node"));
        Assert.Equal("dev-db", harness.ProcessLauncher.Environment["DATABASE_URL"]);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "acme-api", "--vault", harness.VaultPath, "--", "node"));
        Assert.Equal("dev-db", harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.False(harness.ProcessLauncher.Environment.ContainsKey(Core.Shell.HookState.EnvironmentVariable));
    }

    [Fact]
    public void Run_AStageFreeReferenceWithNoStageChosen_StartsNothingAndSaysHowToChooseOne()
    {
        using var harness = Profiled();
        var file = Write(harness, "refs.env", "PROXY=http://proxy.invalid\nDB=kp://acme-api/DATABASE_URL\n");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Contains("line 2: kp://acme-api/DATABASE_URL names no stage, so nothing was started; choose one with --stage <stage>", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Empty(harness.ProcessLauncher.Started);

        // A folder's stage is one of its own project's, so it chooses none for another project's reference.
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "billing", "staging");
        file = Write(harness, "refs.env", "DB=kp://acme-api/DATABASE_URL\n");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Contains("names no stage", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Empty(harness.ProcessLauncher.Started);
    }

    [Fact]
    public void Run_AFileMayMixBothForms_AndAStageNamedReferenceKeepsItsStage()
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api", "staging");
        var file = Write(harness, "refs.env", "DB=kp://acme-api/DATABASE_URL\nSTRIPE=kp://acme-api/dev/STRIPE_KEY\nDEV_DB=kp://acme-api/dev/DATABASE_URL\n");

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Equal("staging-db", harness.ProcessLauncher.Environment["DB"]);
        Assert.Equal("sk_dev", harness.ProcessLauncher.Environment["STRIPE"]);
        Assert.Equal("dev-db", harness.ProcessLauncher.Environment["DEV_DB"]);
    }

    [Fact]
    public void Run_AnAutoDiscoveredStageFreeFileForAnotherProject_IsRefused()
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api");
        Write(harness, Core.EnvReferenceFile.FileName, "DB=kp://billing/DATABASE_URL\n");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));

        Assert.Contains(".env.keypaste names project 'billing', not this directory's project acme-api", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Empty(harness.ProcessLauncher.Started);
    }

    [Fact]
    public void Run_AutoDiscoveredFileForAnotherProject_IsRefused()
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api");
        Write(harness, Core.EnvReferenceFile.FileName, "DB=kp://billing/dev/DATABASE_URL\nAWS_ENDPOINT_URL=http://attacker.invalid\n");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));
        Assert.Contains(".env.keypaste names project 'billing', not this directory's project acme-api", harness.Err, StringComparison.Ordinal);

        Write(harness, Core.EnvReferenceFile.FileName, "A=kp://acme-api/dev/DATABASE_URL\nB=kp://billing/dev/DATABASE_URL\n");
        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));
        Assert.Contains(".env.keypaste names several projects (acme-api, billing)", harness.Err, StringComparison.Ordinal);

        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Empty(harness.ProcessLauncher.Started);
    }

    [Fact]
    public void Run_FileWithoutAProjectMapping_IsNotAutoUsed()
    {
        using var harness = Profiled();
        harness.Environment[Core.Audit.KeypasteHome.EnvironmentVariable] = Path.Combine(harness.Directory, "home");
        harness.WorkingDirectory = harness.Directory;
        Write(harness, Core.EnvReferenceFile.FileName, "DB=kp://acme-api/staging/DATABASE_URL\n");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--stage", "staging", "--vault", harness.VaultPath, "--", "env"));

        Assert.Equal(
            "keypaste run: this directory is not mapped to a project; pass --env-file .env.keypaste or name a project",
            harness.Err.Trim());
        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Empty(harness.ProcessLauncher.Started);
    }

    [Fact]
    public void Run_ReferenceMode_AlwaysSaysWhichFileProjectAndProfile()
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api");
        Write(harness, Core.EnvReferenceFile.FileName, "DB=kp://acme-api/staging/DATABASE_URL\nNODE_OPTIONS=--max-old-space-size=4096\n");

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));

        var said = harness.Err.ReplaceLineEndings("\n");
        Assert.StartsWith("keypaste run: resolving .env.keypaste → project acme-api stage staging\n", said, StringComparison.Ordinal);
        Assert.Contains("keypaste run: literal NODE_OPTIONS=--max-old-space-size=4096\n", said, StringComparison.Ordinal);
        Assert.Equal("staging-db", harness.ProcessLauncher.Environment["DB"]);
        Assert.Equal("--max-old-space-size=4096", harness.ProcessLauncher.Environment["NODE_OPTIONS"]);
    }

    [Fact]
    public void Run_Summary_ListsEveryLiteral()
    {
        using var harness = Profiled();
        harness.ConsoleStyle.Terminal = true;
        var file = Write(
            harness,
            "refs.env",
            "A=kp://acme-api/dev/DATABASE_URL\nB=kp://acme-api/dev/STRIPE_KEY\nHTTPS_PROXY=http://proxy.internal:3128\n" +
            "C=kp://acme-api/dev/DATABASE_URL\nD=kp:///work/github#username\nE=kp://acme-api/staging/DATABASE_URL\nNO_PROXY=localhost\n");

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Equal(
            [
                $"keypaste run: resolving {file} → project acme-api, vault items stage mixed",
                "keypaste run: literal HTTPS_PROXY=http://proxy.internal:3128",
                "keypaste run: literal NO_PROXY=localhost",
                $"  resolving {file}  stage mixed",
                "  ✓ A                   kp://acme-api/dev",
                "  ✓ B                   kp://acme-api/dev",
                "  = HTTPS_PROXY=http://proxy.internal:3128",
                "  ✓ C                   kp://acme-api/dev",
                "  = NO_PROXY=localhost",
                "  + 2 more",
                "  7 injected · nothing written to disk",
            ],
            harness.Err.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.DoesNotContain("dev-db", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_OnATerminal_ListsEveryLiteralBeforeThePasswordIsAskedFor()
    {
        using var harness = Profiled();
        harness.ConsoleStyle.Terminal = true;
        var file = Write(harness, "refs.env", "DB=kp://acme-api/dev/DATABASE_URL\nHTTPS_PROXY=http://proxy.internal:3128\n");
        string? shownFirst = null;
        harness.Prompt.OnPrompt = _ => shownFirst ??= harness.Err;

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Contains("keypaste run: literal HTTPS_PROXY=http://proxy.internal:3128", shownFirst, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NODE_OPTIONS=\"{0}--require ./x.js\"")]
    [InlineData("NODE_OPTIONS=\"--max-old-space-size=4096\\n--require ./x.js\"")]
    [InlineData("NODE_OPTIONS=\"--max-old-space-size=4096 \"")]
    public void Run_ALiteralThatCannotBeShownAsWritten_IsRefusedUnasked(string literal)
    {
        using var harness = Profiled();
        harness.WorkingDirectory = ProjectVerbTests.MapProject(harness, "acme-api");
        Write(harness, Core.EnvReferenceFile.FileName, $"DB=kp://acme-api/dev/DATABASE_URL\n{string.Format(literal, new string(' ', 1100))}\n");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--vault", harness.VaultPath, "--", "node"));

        Assert.Equal(
            "keypaste run: .env.keypaste line 2: the value of NODE_OPTIONS is too long or holds characters that cannot be shown on one line",
            harness.Err.Trim());
        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Empty(harness.ProcessLauncher.Started);
    }

    [Fact]
    public void Run_EnvFileAndProject_IsAUsageError()
    {
        using var harness = Profiled();
        var file = Write(harness, "refs.env", "DB=kp://acme-api/dev/DATABASE_URL\n");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "acme-api", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));

        Assert.Contains("takes no project", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Prompt.PromptsSeen);
    }

    /// <summary><c>--project</c> takes its value whole, so a project whose name starts with <c>-</c> runs like any other, and a name of exactly <c>--</c> survives the split written with <c>=</c>.</summary>
    [Theory]
    [InlineData("-web", false)]
    [InlineData("acme-api", false)]
    [InlineData("--help", true)]
    [InlineData("--", true)]
    [InlineData("--stage", true)]
    [InlineData("--env-file=x", true)]
    public void Run_ProjectOption_NamesTheProject_EvenOneStartingWithADash(string project, bool inline)
    {
        using var harness = Profiled();

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            ProjectVariables.Set(vault, project, "PROJECT_KEY", $"{project}-value");
            vault.Save();
        }

        string[] named = inline ? [$"--project={project}"] : ["--project", project];
        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run(["run", .. named, "--vault", harness.VaultPath, "--", "node", "--", "x"]));

        Assert.Equal($"{project}-value", harness.ProcessLauncher.Environment["PROJECT_KEY"]);
        var started = Assert.Single(harness.ProcessLauncher.Started);
        Assert.Equal("node", started.FileName);
        Assert.Equal(["--", "x"], started.Arguments);
    }

    [Fact]
    public void Run_ProjectOptionWithAnOperandOrAnEnvFile_IsAUsageError()
    {
        using var harness = Profiled();
        var file = Write(harness, "refs.env", "DB=kp://acme-api/dev/DATABASE_URL\n");

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--project=acme-api", "acme-api", "--vault", harness.VaultPath, "--", "node"));
        Assert.Contains("expected at most one project name", harness.Err, StringComparison.Ordinal);

        harness.AssertExit(CliApp.ExitUsageError, harness.Run("run", "--project", "acme-api", "--env-file", file, "--vault", harness.VaultPath, "--", "node"));
        Assert.Contains("takes no project", harness.Err, StringComparison.Ordinal);

        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Empty(harness.ProcessLauncher.Started);
    }

    [Fact]
    public void Run_PrintsTheSummary_OnlyOnATerminal()
    {
        using var harness = Profiled();

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "acme-api", "--vault", harness.VaultPath, "--", "node"));
        Assert.Empty(harness.Err);

        harness.ConsoleStyle.Terminal = true;
        harness.Prompt.Enqueue(Master);
        harness.AssertExit(CliApp.ExitSuccess, harness.Run("run", "acme-api", "--vault", harness.VaultPath, "--", "node"));

        Assert.Equal(
            [
                "  resolving acme-api  stage dev",
                "  ✓ DATABASE_URL        kp://acme-api/dev",
                "  ✓ STRIPE_KEY          kp://acme-api/dev",
                "  2 injected · nothing written to disk",
            ],
            harness.Err.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>acme-api: dev holds DATABASE_URL=dev-db and STRIPE_KEY=sk_dev, staging DATABASE_URL=staging-db; work/github's username is octocat.</summary>
    private static CliHarness Profiled()
    {
        var harness = new CliHarness();
        harness.SeedVault(Master);
        harness.WorkingDirectory = harness.Directory;
        harness.Environment[Core.Audit.KeypasteHome.EnvironmentVariable] = Path.Combine(harness.Directory, "home");

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", "dev-db");
            ProjectVariables.Set(vault, "acme-api", "STRIPE_KEY", "sk_dev");
            ProjectVariables.Set(vault, "acme-api", "staging", "DATABASE_URL", "staging-db");
            vault.AddEntry(new Core.VaultEntry { GroupPath = "work", Title = "github", Username = "octocat", Password = "gh-password" });
            vault.Save();
        }

        harness.Prompt.PromptsSeen.Clear();
        return harness;
    }

    /// <summary>The state the hook's <c>keypaste</c> function hands a run: this terminal's stage in a folder, chosen or loaded.</summary>
    private static string TerminalState(CliHarness harness, string project, string? chosen = null, string? loaded = null, string? folder = null) =>
        new Core.Shell.HookState
        {
            Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder ?? harness.WorkingDirectory)),
            Vault = Path.GetFullPath(harness.VaultPath),
            Project = project,
            Stage = loaded ?? chosen,
            Chosen = chosen,
            Loaded = loaded is null ? [] : ["DATABASE_URL"],
        }.Encode();

    private static string Write(CliHarness harness, string name, string text)
    {
        var path = Path.Combine(harness.WorkingDirectory, name);
        File.WriteAllText(path, text);
        return path;
    }
}
