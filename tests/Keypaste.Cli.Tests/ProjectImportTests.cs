using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste project import</c> at the command level. Every test here opens a vault, which costs a
/// key derivation, so the grammar itself is covered in <c>DotEnvTests</c> and these assert only
/// what the command adds: the plan, the confirmation, fail-closed, and the deletion.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectImportTests
{
    internal const string Master = "pull-master-pw";

    private static string WriteEnvFile(CliHarness harness, string contents, string name = ".env")
    {
        var path = Path.Combine(harness.Directory, name);
        File.WriteAllText(path, contents);
        return path;
    }

    private static CliHarness Seeded()
    {
        var harness = new CliHarness();
        harness.SeedVault(Master);

        // SeedVault clears the output streams but not the prompt log, and two tests here assert
        // that nothing was asked at all.
        harness.Prompt.PromptsSeen.Clear();
        return harness;
    }

    /// <summary>Reads the vault back through the core, so the assertion does not trust the CLI.</summary>
    private static IReadOnlyList<EnvVariable> Stored(CliHarness harness, string project)
    {
        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        return EnvResolution.List(vault, project, EnvProfileNames.Default).Variables;
    }

    [Fact]
    public void Pull_ImportsEveryVariable_AndSummarisesByNameOnly()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness,
            "# comment\nexport API_KEY=sk_live_secret\nPORT=8080\nMESSAGE=\"a\\nb\"\n");

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "import", "billing", path, "--yes", "--keep", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);

        Assert.Equal(
            [new EnvVariable("API_KEY", "sk_live_secret"), new EnvVariable("MESSAGE", "a\nb"), new EnvVariable("PORT", "8080")],
            Stored(harness, "billing"));

        // Names are progress, not data, so they go to stderr and stdout stays empty.
        Assert.Empty(harness.Out);
        Assert.Contains("3 new", harness.Err, StringComparison.Ordinal);
        Assert.Contains("API_KEY", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_live_secret", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Pull_NamesAVariableWhoseCommentAfterItsQuotesIsLeftOut()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "API_KEY=\"sk_live_secret\" # SENTINEL-NOTE\nPORT=\"80\"\n");

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run("project", "import", "billing", path, "--yes", "--keep", "--vault", harness.VaultPath));

        Assert.Contains("note: a comment after a quoted value was left out of: API_KEY.", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL-NOTE", harness.Err, StringComparison.Ordinal);
        Assert.Contains(new EnvVariable("API_KEY", "sk_live_secret"), Stored(harness, "billing"));
    }

    /// <summary>
    /// The fail-closed test. A partial import whose original was then deleted is unrecoverable,
    /// so one bad line has to leave the vault exactly as it was.
    /// </summary>
    [Fact]
    public void Pull_WithABadLine_WritesNothing_AndReportsEveryProblem()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "GOOD=1\nFOO-BAR=2\nnoequals\n=3\n");

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "import", "billing", path, "--yes", "--keep", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("3 problems", harness.Err, StringComparison.Ordinal);
        Assert.Contains("line 2", harness.Err, StringComparison.Ordinal);
        Assert.Contains("line 3", harness.Err, StringComparison.Ordinal);
        Assert.Contains("line 4", harness.Err, StringComparison.Ordinal);
        Assert.Contains("Nothing was imported", harness.Err, StringComparison.Ordinal);

        // Not merely "GOOD is absent" — the project itself must never have been created.
        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Empty(ProjectCatalog.Read(vault).Projects);
    }

    [Fact]
    public void A_value_that_uses_another_variable_is_named_as_passed_the_way_it_is_written()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "HOST=db.example\nDB_URL=postgres://${HOST}/app\n");
        harness.Prompt.Enqueue(Master);

        harness.AssertExit(ExitCode.Success, harness.Run("project", "import", "billing", path, "--yes", "--keep", "--vault", harness.VaultPath));

        Assert.Contains("warning: DB_URL uses another variable, as in ${NAME}. keypaste keeps it as written", harness.Err, StringComparison.Ordinal);
        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Contains(new EnvVariable("DB_URL", "postgres://${HOST}/app"), EnvResolution.List(vault, "billing", EnvProfileNames.Default).Variables);
    }

    /// <summary>
    /// Re-running a pull after editing one line is the normal case, so the plan has to
    /// distinguish the three outcomes and leave the untouched ones alone. Rewriting an identical
    /// value would spend a KDBX history slot (KDBX caps them at ten) for no change.
    /// </summary>
    [Fact]
    public void Pull_OverExistingVariables_PrintsThePlan_AndSkipsUnchanged()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(Master, "keep-me");
        harness.Run("project", "set", "billing", "SAME", "--vault", harness.VaultPath);
        harness.Prompt.Enqueue(Master, "old");
        harness.Run("project", "set", "billing", "CHANGED", "--vault", harness.VaultPath);
        harness.Stderr.GetStringBuilder().Clear();

        var path = WriteEnvFile(harness, "SAME=keep-me\nCHANGED=new\nFRESH=1\n");

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "import", "billing", path, "--yes", "--keep", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Contains("1 new, 1 updated, 1 unchanged", harness.Err, StringComparison.Ordinal);
        Assert.Contains("history", harness.Err, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        var stored = EnvResolution.List(vault, "billing", EnvProfileNames.Default).Variables.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
        Assert.Equal("new", stored["CHANGED"]);
        Assert.Equal("keep-me", stored["SAME"]);
        Assert.Equal("1", stored["FRESH"]);

        // SAME was not rewritten, CHANGED gained one revision where it lives, and FRESH was created as its own item with none.
        Assert.Empty(vault.ReadHistory(EnvStore.VariableItem("billing", "SAME"))!);
        Assert.Single(vault.ReadHistory(EnvStore.VariableItem("billing", "CHANGED"))!);
        Assert.Empty(vault.ReadHistory(EnvStore.VariableItem("billing", "FRESH"))!);
    }

    [Fact]
    public void Pull_DecliningTheConfirmation_WritesNothing()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "A=1\n");

        harness.Prompt.Interactive = true;
        harness.Prompt.Enqueue(Master, "n");
        var exit = harness.Run("project", "import", "billing", path, "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.Refused, exit);
        Assert.Contains("Cancelled.", harness.Err, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Empty(ProjectCatalog.Read(vault).Projects);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Pull_WithoutYes_AndRedirectedStdin_IsAUsageError_AndReadsNothing()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "A=1\n");

        var exit = harness.Run("project", "import", "billing", path, "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("--yes is required", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void Pull_DeleteSource_RemovesTheFile_AndSaysWhatDeletingDoesNotDo()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "A=1\n");

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "import", "billing", path, "--yes", "--delete-source", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.False(File.Exists(path));
        Assert.Contains("does not overwrite", harness.Err, StringComparison.Ordinal);
        Assert.Contains("rotate", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// The import already succeeded by the time deletion is considered, so a piped run neither
    /// deletes nor fails — it says what it left behind. This differs from <c>rm --yes</c> on
    /// purpose: there the deletion is the command.
    /// </summary>
    [Fact]
    public void Pull_ByDefault_LeavesTheFileInPlace_AndSaysSo()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "A=1\n");

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "import", "billing", path, "--yes", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.True(File.Exists(path));
        Assert.Contains("--delete-source", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// A worktree and a submodule carry a <c>.git</c> file rather than a directory, and those are
    /// exactly the setups where the history belongs to somebody else.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pull_InsideAGitRepository_WarnsThatDeletingDoesNotTouchHistory(bool asDirectory)
    {
        using var harness = Seeded();

        var marker = Path.Combine(harness.Directory, ".git");
        if (asDirectory)
        {
            Directory.CreateDirectory(marker);
        }
        else
        {
            File.WriteAllText(marker, "gitdir: ../elsewhere\n");
        }

        var nested = Directory.CreateDirectory(Path.Combine(harness.Directory, "app", "config")).FullName;
        var path = Path.Combine(nested, ".env");
        File.WriteAllText(path, "A=1\n");

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "import", "billing", path, "--yes", "--keep", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Contains("git history", harness.Err, StringComparison.Ordinal);
        Assert.Contains("every clone", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// A typo in the path must not cost a password entry and a key derivation to discover, so
    /// everything about the file is settled before the vault is opened.
    /// </summary>
    [Fact]
    public void Pull_MissingFile_ExitsNotFound_WithoutAskingForTheMasterPassword()
    {
        using var harness = Seeded();

        var exit = harness.Run(
            "project", "import", "billing", Path.Combine(harness.Directory, "absent.env"),
            "--yes", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.NotFound, exit);
        Assert.Empty(harness.Prompt.PromptsSeen);
    }

    /// <summary>
    /// The size is refused before the file is read: a file past what one read can hold fails a
    /// whole-file read with an I/O error, so only a reader that asks first says it is too large.
    /// </summary>
    [Fact]
    public void Pull_OfAnOversizedFile_IsRefusedBeforeItIsRead()
    {
        using var harness = Seeded();
        var path = Path.Combine(harness.Directory, "huge.env");

        using (var file = File.Create(path))
        {
            file.SetLength((long)int.MaxValue + 1);
        }

        try
        {
            var exit = harness.Run("project", "import", "billing", path, "--yes", "--keep", "--vault", harness.VaultPath);

            Assert.Equal(ExitCode.UsageError, exit);
            Assert.Contains("is larger than 1024 KiB, which is not a .env file", harness.Err, StringComparison.Ordinal);
            Assert.Empty(harness.Prompt.PromptsSeen);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Pull_WithNoPathOperand_LooksForDotEnv()
    {
        using var harness = Seeded();

        // No .env exists in the test host's working directory, and the message has to name what
        // it looked for. Asserting this way avoids Directory.SetCurrentDirectory, which is
        // process-global and unsafe while other tests run in parallel.
        var exit = harness.Run("project", "import", "billing", "--yes", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.NotFound, exit);
        Assert.Contains(".env", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Pull_OfAFileThatChangesNothing_SucceedsAndSaysSo()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(Master, "v");
        harness.Run("project", "set", "billing", "A", "--vault", harness.VaultPath);
        harness.Stderr.GetStringBuilder().Clear();

        var path = WriteEnvFile(harness, "A=v\n");
        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "import", "billing", path, "--yes", "--keep", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Contains("already matches", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// The seconds a person spends answering a prompt are seconds their editor can save in, and
    /// keypaste must look again before offering to delete the file at the end of them.
    /// Each of these plants the second writer at a different prompt.
    /// </summary>
    /// <remarks>
    /// The refusal comes before the deletion question rather than after it, so nobody is asked
    /// whether to delete bytes keypaste did not import. Nothing was requested and nothing was lost,
    /// so the run still succeeds — the exit code is about the deletion, and there was none.
    /// </remarks>
    [Theory]
    [InlineData("› Master password")]
    [InlineData("Import")]
    public void Pull_WhenTheSourceChangesDuringAPrompt_KeepsIt_AndNeverOffersToDeleteIt(string atPrompt)
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "A=1\n");

        harness.Prompt.Interactive = true;
        harness.Prompt.OnPrompt = ChangeTheFile(harness, path, atPrompt, "A=1\nB=2\n");
        harness.Prompt.Enqueue(Master, "y", "y");

        var exit = harness.Run("project", "import", "billing", path, "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);

        // The bytes the second writer put there, byte for byte. A=1 was imported; B=2 never was.
        Assert.Equal("A=1\nB=2\n", File.ReadAllText(path));
        Assert.Contains("changed after keypaste read it", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("Delete '", string.Join("\n", harness.Prompt.PromptsSeen), StringComparison.Ordinal);
        Assert.DoesNotContain("Deleted ", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// The boundary the other tests cannot reach: the check passed, the person said yes, and the
    /// file changed in between. Here the deletion <em>was</em> asked for and did not happen, so the
    /// run exits nonzero — the rule that the half which failed is the half that left plaintext
    /// on disk.
    /// </summary>
    [Fact]
    public void Pull_WhenTheSourceChangesDuringTheDeletionPrompt_KeepsIt_AndFails()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "A=1\n");

        harness.Prompt.Interactive = true;
        harness.Prompt.OnPrompt = ChangeTheFile(harness, path, "Delete '", "A=1\nB=2\n");
        harness.Prompt.Enqueue(Master, "y", "y");

        var exit = harness.Run("project", "import", "billing", path, "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.InternalError, exit);
        Assert.Equal("A=1\nB=2\n", File.ReadAllText(path));
        Assert.Contains("changed", harness.Err, StringComparison.Ordinal);
        Assert.Contains("The file still contains the values.", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// `File.Delete` does not throw for a file that is not there, so its returning is no proof keypaste deleted anything.
    /// </summary>
    [Fact]
    public void Pull_WhenSomethingElseRemovedTheSource_SaysSo_RatherThanClaimingItDeletedIt()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "A=1\n");

        harness.Prompt.OnPrompt = prompt =>
        {
            if (prompt.StartsWith("› Master password", StringComparison.Ordinal))
            {
                harness.Prompt.OnPrompt = null;
                File.Delete(path);
            }
        };
        harness.Prompt.Enqueue(Master);

        var exit = harness.Run(
            "project", "import", "billing", path, "--yes", "--delete-source", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.DoesNotContain("Deleted ", harness.Err, StringComparison.Ordinal);
        Assert.Contains("already gone", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// `--keep` is the flag the guide tells people to import with, and it must not depend on any
    /// of this: the file is kept whether or not it changed, and it is never even inspected.
    /// </summary>
    [Fact]
    public void Pull_WithKeep_LeavesAChangedSourceAlone_WithoutComplaining()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "A=1\n");

        harness.Prompt.OnPrompt = ChangeTheFile(harness, path, "› Master password", "A=1\nB=2\n");
        harness.Prompt.Enqueue(Master);

        var exit = harness.Run("project", "import", "billing", path, "--yes", "--keep", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal("A=1\nB=2\n", File.ReadAllText(path));
        Assert.DoesNotContain("changed after keypaste read it", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// A vault that another process wrote to fails the save, and a failed import must not reach the
    /// deletion at all — the values are in neither place.
    /// </summary>
    [Fact]
    public void Pull_WhenTheVaultSaveFails_NeverTouchesTheSource()
    {
        using var harness = Seeded();
        var path = WriteEnvFile(harness, "A=1\n");

        // The import confirmation is the prompt that sits between Vault.Open and vault.Save, so it
        // is the only one at which a second writer makes the save refuse.
        harness.Prompt.Interactive = true;
        harness.Prompt.OnPrompt = prompt =>
        {
            if (!prompt.StartsWith("Import", StringComparison.Ordinal))
            {
                return;
            }

            harness.Prompt.OnPrompt = null;
            using var elsewhere = ClaimedVault.Open(harness.VaultPath, Master);
            elsewhere.AddEntry(new VaultEntry { Title = "from-the-terminal", Password = "second" });
            elsewhere.Save();
        };
        harness.Prompt.Enqueue(Master, "y", "y");

        var exit = harness.Run("project", "import", "billing", path, "--delete-source", "--vault", harness.VaultPath);

        Assert.NotEqual(ExitCode.Success, exit);
        Assert.True(File.Exists(path));
        Assert.Equal("A=1\n", File.ReadAllText(path));
    }

    /// <summary>Plants a rewrite of the source at the named prompt, once.</summary>
    private static Action<string> ChangeTheFile(
        CliHarness harness,
        string path,
        string atPrompt,
        string contents) =>
        prompt =>
        {
            if (!prompt.StartsWith(atPrompt, StringComparison.Ordinal))
            {
                return;
            }

            harness.Prompt.OnPrompt = null;
            File.WriteAllText(path, contents);
        };
}
