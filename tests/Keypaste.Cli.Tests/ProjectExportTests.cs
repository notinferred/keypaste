using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste project export</c> at the command level. The grammar of what gets written is covered in
/// <c>DotEnvWriterTests</c>, which opens no vault; these assert only what the command adds — the
/// destination rules, the warning, the confirmation, and the permissions on the file it leaves
/// behind.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectExportTests
{
    internal const string Master = "export-master-pw";

    private static CliHarness Seeded(params (string Key, string Value)[] variables)
    {
        var harness = new CliHarness();
        harness.SeedVault(Master);

        if (variables.Length > 0)
        {
            using var vault = ClaimedVault.Open(harness.VaultPath, Master);
            foreach (var (key, value) in variables)
            {
                ProjectVariables.Set(vault, "billing", key, value);
            }

            vault.Save();
        }

        harness.Prompt.PromptsSeen.Clear();
        return harness;
    }

    private static CliHarness SeededWithTwo() =>
        Seeded(("API_KEY", "sk_live_secret"), ("PORT", "8080"));

    /// <summary>Each variable ID the project's record keeps, by field.</summary>
    private static Dictionary<string, string> Ids(CliHarness harness, string project)
    {
        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        return ProjectRecords.Find(vault, project)?.Variables.ToDictionary(variable => variable.Field, variable => variable.Id, StringComparer.Ordinal) ?? [];
    }

    private static string Target(CliHarness harness, string name = "out.env") =>
        Path.Combine(harness.Directory, name);

    /// <summary>
    /// The whole round trip, through the two verbs a user actually types. It is what makes the
    /// escape hatch an escape hatch rather than a lossy dump.
    /// </summary>
    [Fact]
    public void ExportThenPull_ReturnsTheSameValues()
    {
        using var harness = Seeded(
            ("APOSTROPHE", "it's"),
            ("HASHED", "hunter2#42"),
            ("MULTILINE", "-----BEGIN-----\nbody\n-----END-----"),
            ("SPACED", "  padded  "),
            ("TEMPLATE", "${NOT_EXPANDED}"),
            ("WINDOWS", "C:\\logs\\app"));

        var path = Target(harness);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run(
            "project", "export", "billing", path, "--dotenv", "--yes", "--vault", harness.VaultPath));

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run(
            "project", "import", "roundtrip", path, "--yes", "--keep", "--vault", harness.VaultPath));

        using var vault = ClaimedVault.Open(harness.VaultPath, Master);

        Assert.Equal(EnvResolution.List(vault, "billing", "dev").Variables, EnvResolution.List(vault, "roundtrip", "dev").Variables);
    }

    [Fact]
    public void Export_ShoutsBeforeItWrites_AndNamesTheFile()
    {
        using var harness = SeededWithTwo();
        var path = Target(harness);

        harness.Prompt.Enqueue(Master);
        harness.Run("project", "export", "billing", path, "--dotenv", "--yes", "--vault", harness.VaultPath);

        var alarm = Assert.Single(harness.ConsoleStyle.Alarms);
        Assert.Contains("plaintext", alarm, StringComparison.Ordinal);
        Assert.Equal(Tone.Warn, Assert.Single(harness.ConsoleStyle.AlarmTones));
        Assert.Contains(path, harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// Nothing to be loud about, so it is not. A warning printed when there is no secret is how a
    /// warning stops being read.
    /// </summary>
    [Fact]
    public void AnEmptyProject_IsWrittenWithoutAnAlarm()
    {
        using var harness = new CliHarness();
        harness.SeedVault(Master);

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            ProjectVariables.Set(vault, "empty", "PLACEHOLDER", "x");
            Assert.Equal(
                EnvRemoveOutcome.FieldRemoved,
                new EnvStore(vault).Remove("empty", "dev", "PLACEHOLDER").Outcome);
            vault.Save();
        }

        var path = Target(harness);
        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "export", "empty", path, "--dotenv", "--yes", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Empty(harness.ConsoleStyle.Alarms);
        Assert.Equal(DotEnvWriter.Header, File.ReadAllText(path));
    }

    // ---- the destination ----------------------------------------------------------------

    /// <summary>
    /// The <c>init</c> precedent. Overwriting is how somebody loses the handful of variables they
    /// had not got round to importing yet.
    /// </summary>
    [Fact]
    public void AnExistingFile_IsAskedAbout_AndNoKeepsIt()
    {
        using var harness = SeededWithTwo();
        harness.Prompt.Interactive = true;
        var path = Target(harness);
        File.WriteAllText(path, "PRECIOUS=keep me\n");

        harness.Prompt.Enqueue("n");
        var exit = harness.Run("project", "export", "billing", path, "--reveal", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Refused, exit);
        Assert.Equal("PRECIOUS=keep me\n", File.ReadAllText(path));

        // Asked before the vault was ever opened: a destination nobody wants replaced should not
        // cost a password entry and a key derivation to discover.
        Assert.Equal([$"'{path}' already exists. Replace it? [y/N] "], harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void AnExistingFile_IsReplaced_WithYes()
    {
        using var harness = SeededWithTwo();
        var path = Target(harness);
        File.WriteAllText(path, "STALE=old\n");

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "export", "billing", path, "--reveal", "--yes", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.DoesNotContain("STALE", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Dotenv_and_force_still_work_and_say_their_new_names()
    {
        using var harness = SeededWithTwo();
        var path = Target(harness);
        File.WriteAllText(path, "STALE=old\n");

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run(
            "project", "export", "billing", path, "--dotenv", "--yes", "--force", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.DoesNotContain("STALE", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Contains("keypaste project export: --dotenv is now --reveal", harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste project export: --force is now --yes", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingDirectory_IsNotFound_AndCostsNoPassword()
    {
        using var harness = SeededWithTwo();
        var path = Path.Combine(harness.Directory, "nope", "out.env");

        var exit = harness.Run("project", "export", "billing", path, "--dotenv", "--yes", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.NotFound, exit);
        Assert.Empty(harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void AGitAncestor_IsPointedOut()
    {
        using var harness = SeededWithTwo();
        Directory.CreateDirectory(Path.Combine(harness.Directory, ".git"));
        var path = Target(harness);

        harness.Prompt.Enqueue(Master);
        harness.Run("project", "export", "billing", path, "--dotenv", "--yes", "--vault", harness.VaultPath);

        Assert.Contains("git repository", harness.Err, StringComparison.Ordinal);
        Assert.Contains(".gitignore", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// Unix only: Windows has no equivalent, and SECURITY.md states that gap rather than implying
    /// a mode keypaste never set.
    /// </summary>
    [Fact]
    public void TheFileIsReadableOnlyByItsOwner()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no owner-only file mode. SECURITY.md states that gap rather than implying a mode keypaste never set.");
            return;
        }

        using var harness = SeededWithTwo();
        var path = Target(harness);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run(
            "project", "export", "billing", path, "--dotenv", "--yes", "--vault", harness.VaultPath));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    /// <summary>The mode has to survive <c>--force</c> too, which is why the old file is removed.</summary>
    [Fact]
    public void TheModeSurvivesAnOverwriteOfAWideOpenFile()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no owner-only file mode. SECURITY.md states that gap rather than implying a mode keypaste never set.");
            return;
        }

        using var harness = SeededWithTwo();
        var path = Target(harness);
        File.WriteAllText(path, "STALE=old\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite
            | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run(
            "project", "export", "billing", path, "--dotenv", "--yes", "--force", "--vault", harness.VaultPath));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    // ---- --stdout -----------------------------------------------------------------------

    [Fact]
    public void Stdout_PrintsTheFile_AndWritesNothing()
    {
        using var harness = SeededWithTwo();

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "export", "billing", "--dotenv", "--stdout", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Contains("API_KEY=sk_live_secret", harness.Out, StringComparison.Ordinal);
        Assert.Contains("PORT=8080", harness.Out, StringComparison.Ordinal);

        // The warning is data-free and on the other stream, so the pipe stays clean.
        Assert.Single(harness.ConsoleStyle.Alarms);
        Assert.DoesNotContain("sk_live_secret", harness.Err, StringComparison.Ordinal);

        Assert.Empty(Directory.GetFiles(harness.Directory, "*.env"));
    }

    /// <summary>
    /// Naming <c>--stdout</c> is the consent, exactly as <c>get --reveal</c> is, so a piped run is
    /// not a usage error the way it is for the file form.
    /// </summary>
    [Fact]
    public void Stdout_NeedsNoConfirmation_EvenWithStdinRedirected()
    {
        using var harness = SeededWithTwo();
        harness.Prompt.Interactive = false;

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "export", "billing", "--dotenv", "--stdout", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
    }

    // ---- confirmation -------------------------------------------------------------------

    [Fact]
    public void Declining_WritesNothing()
    {
        using var harness = SeededWithTwo();
        harness.Prompt.Interactive = true;
        var path = Target(harness);

        harness.Prompt.Enqueue(Master, "n");
        var exit = harness.Run("project", "export", "billing", path, "--reveal", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.Refused, exit);
        Assert.Contains("Cancelled.", harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Accepting_Writes()
    {
        using var harness = SeededWithTwo();
        harness.Prompt.Interactive = true;
        var path = Target(harness);

        harness.Prompt.Enqueue(Master, "y");
        harness.AssertExit(ExitCode.Success, harness.Run(
            "project", "export", "billing", path, "--dotenv", "--vault", harness.VaultPath));

        Assert.True(File.Exists(path));
    }

    [Fact]
    public void APipedRunWithoutYes_IsAUsageError_AndCostsNoPassword()
    {
        using var harness = SeededWithTwo();
        harness.Prompt.Interactive = false;

        var exit = harness.Run(
            "project", "export", "billing", Target(harness), "--dotenv", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("--yes is required", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Prompt.PromptsSeen);
    }

    // ---- fail closed --------------------------------------------------------------------

    [Fact]
    public void AnUnknownProject_IsNotFound()
    {
        using var harness = SeededWithTwo();

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run(
            "project", "export", "nosuch", Target(harness), "--dotenv", "--yes", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.NotFound, exit);
        Assert.False(File.Exists(Target(harness)));
    }

    [Fact]
    public void TheWrongMasterPassword_FailsAuthentication()
    {
        using var harness = SeededWithTwo();

        harness.Prompt.Enqueue("not-the-password");
        var exit = harness.Run(
            "project", "export", "billing", Target(harness), "--dotenv", "--yes", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.AuthFailed, exit);
        Assert.False(File.Exists(Target(harness)));
    }

    // ---- advisories ----------------------------------------------------------------------

    [Fact]
    public void AValueThatNeededEscapingIsNamed_ButNeverShown()
    {
        using var harness = Seeded(("APOSTROPHE", "it's a secret"), ("PLAIN", "fine"));

        harness.Prompt.Enqueue(Master);
        harness.Run("project", "export", "billing", Target(harness), "--dotenv", "--yes", "--vault", harness.VaultPath);

        Assert.Contains("APOSTROPHE", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("it's a secret", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("PLAIN", harness.Err, StringComparison.Ordinal);
    }

    // ---- the vault is not a destination --------------------------------------------------

    /// <summary>
    /// <c>--force</c> deletes the destination and writes a <c>.env</c> in its
    /// place; when the destination is the vault, one project's variables replace every entry in the
    /// file, in plaintext, with no history and nothing to recover from.
    /// </summary>
    [Fact]
    public void TheVaultItself_IsRefusedAsADestination_EvenWithForceAndYes()
    {
        using var harness = SeededWithTwo();
        var before = File.ReadAllBytes(harness.VaultPath);

        var exit = harness.Run(
            "project", "export", "billing", harness.VaultPath, "--dotenv", "--yes", "--force", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("is the vault", harness.Err, StringComparison.Ordinal);

        // The refusal next door offers --force. This one must not, or it teaches the way past itself.
        Assert.DoesNotContain("pass --force to overwrite", harness.Err, StringComparison.Ordinal);

        Assert.Equal(before, File.ReadAllBytes(harness.VaultPath));
        Assert.Empty(harness.Prompt.PromptsSeen);
    }

    /// <summary>
    /// The master-password prompt sits between the first check and the write, which is long enough
    /// for the destination to become something else. It needs no link, so it never skips.
    /// </summary>
    [Fact]
    public void ADestinationThatBecomesAVaultAfterTheCheck_IsStillRefused()
    {
        using var harness = SeededWithTwo();
        var target = Target(harness);
        harness.Prompt.OnPrompt = _ => File.Copy(harness.VaultPath, target, overwrite: true);

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run(
            "project", "export", "billing", target, "--dotenv", "--yes", "--force", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Equal(File.ReadAllBytes(harness.VaultPath), File.ReadAllBytes(target));
    }

    [Fact]
    public void References_ByDefault_ToStdout()
    {
        using var harness = SeededWithTwo();

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "export", "billing", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Matches(@"^\[billing id=[a-z2-9]{8}\]\n# keypaste-seal: 1 [a-z2-9]{8} [A-Za-z0-9_-]{43}\n$", harness.Out);
        Assert.Equal("  ✓ sealed .env.keypaste for billing · loads the stage chosen at run time, 2 variables in dev now · safe to commit", harness.Err.TrimEnd());
        Assert.Empty(harness.ConsoleStyle.Alarms);
        Assert.DoesNotContain("sk_live_secret", harness.Out + harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("8080", harness.Out + harness.Err, StringComparison.Ordinal);
    }

    /// <summary>Another keypaste holding the vault keeps the project's seal key, so an export here cannot make one and says where to export instead.</summary>
    [Fact]
    public void A_first_export_while_another_keypaste_has_the_vault_open_is_refused_and_says_where_to_seal()
    {
        using var harness = SeededWithTwo();
        var home = KeypasteHome.Resolve(harness.Environment[KeypasteHome.EnvironmentVariable]);
        Assert.True(VaultClaim.TryAcquire(home, harness.VaultPath, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);

        using (claim)
        {
            harness.Prompt.Enqueue(Master);
            harness.AssertExit(ExitCode.InternalError, harness.Run("project", "export", "billing", "--vault", harness.VaultPath));
        }

        Assert.Empty(harness.Out);
        Assert.Contains("has no seal key yet", harness.Err, StringComparison.Ordinal);
        Assert.Empty(Ids(harness, "billing"));
    }

    [Fact]
    public void References_ToAFile_RefusesOverwriteWithoutYesWhenPiped()
    {
        using var harness = SeededWithTwo();
        var target = Target(harness, EnvReferenceFile.FileName);
        File.WriteAllText(target, "keep me\n");

        var refused = harness.Run("project", "export", "billing", target, "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.UsageError, refused);
        Assert.Contains("pass --yes", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Equal("keep me\n", File.ReadAllText(target));

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run("project", "export", "billing", target, "--yes", "--vault", harness.VaultPath));

        var written = File.ReadAllText(target);
        Assert.StartsWith("[billing id=", written, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_live_secret", written, StringComparison.Ordinal);
        Assert.Empty(harness.Out);

        Assert.Equal(ExitCode.UsageError, harness.Run("project", "export", "billing", harness.VaultPath, "--yes", "--vault", harness.VaultPath));
    }

    [Fact]
    public void Dotenv_StillWritesPlaintext_WithTheAlarm()
    {
        using var harness = SeededWithTwo();

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run("project", "export", "billing", "--dotenv", "--stdout", "--vault", harness.VaultPath));

        Assert.Contains("API_KEY=sk_live_secret", harness.Out, StringComparison.Ordinal);
        Assert.Single(harness.ConsoleStyle.Alarms);
        Assert.DoesNotContain("kp://", harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Dotenv_WritesEachValueWithItsOwnItemsPlaceholdersFilledIn()
    {
        using var harness = Seeded(("API_KEY", "sk_live_secret"), ("DATABASE_URL", "postgres://app:{S:API_KEY}@db/{TITLE}"));
        var path = Target(harness);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run("project", "export", "billing", path, "--dotenv", "--yes", "--vault", harness.VaultPath));

        Assert.True(DotEnv.TryDecode(File.ReadAllBytes(path), out var text, out var decodeError), decodeError);
        Assert.True(DotEnv.TryParse(text, out var document));
        Assert.Equal(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["API_KEY"] = "sk_live_secret",
                ["DATABASE_URL"] = "postgres://app:sk_live_secret@db/variables",
            },
            document.Variables.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal));
    }

    [Fact]
    public void Dotenv_RefusesAValueHoldingAPlaceholderItCannotFillIn_AndWritesNothing()
    {
        using var harness = Seeded(("API_KEY", "sk_live_secret"), ("OTP_URL", "otpauth://{TOTP}"));
        var path = Target(harness);
        var said = $"keypaste project export: OTP_URL {new PlaceholderRefusal("{TOTP}", "keypaste does not fill in").Reason} (env/billing/variables); nothing was written.";

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.InternalError, harness.Run("project", "export", "billing", "--dotenv", "--stdout", "--vault", harness.VaultPath));
        Assert.Contains(said, harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Out);
        Assert.Empty(harness.ConsoleStyle.Alarms);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.InternalError, harness.Run("project", "export", "billing", path, "--dotenv", "--yes", "--vault", harness.VaultPath));
        Assert.Contains(said, harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
        Assert.DoesNotContain("sk_live_secret", harness.Out + harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A plaintext export refuses an item that has expired, as <c>run</c> does, naming it and writing nothing.</summary>
    [Fact]
    public void Dotenv_RefusesAnExpiredItem_NamingIt_AndWritesNothing()
    {
        using var harness = SeededWithTwo();
        var old = new EntryName("services", "Old");

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = old.GroupPath, Title = old.Title, Password = "login" });
            Assert.True(vault.SetFields(old, [new FieldWrite("OLD_TOKEN", "old-token-secret")]));
            Assert.True(vault.AddTag(old, "env:billing"));
            vault.SetExpiryUnchecked(old, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
            vault.Save();
        }

        var path = Target(harness);
        const string said = "keypaste project export: OLD_TOKEN expired 2020-01-02 03:04:05Z (services/Old); nothing was written.";

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.InternalError, harness.Run("project", "export", "billing", path, "--dotenv", "--yes", "--vault", harness.VaultPath));
        Assert.Contains(said, harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(path));

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.InternalError, harness.Run("project", "export", "billing", "--dotenv", "--stdout", "--vault", harness.VaultPath));
        Assert.Contains(said, harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Out);
        Assert.Empty(harness.ConsoleStyle.Alarms);

        foreach (var value in new[] { "sk_live_secret", "old-token-secret" })
        {
            Assert.DoesNotContain(value, harness.Out + harness.Err, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Dotenv_WithProfile()
    {
        using var harness = SeededWithTwo();
        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            ProjectVariables.Set(vault, "billing", "staging", "API_KEY", "sk_staging_secret");
            vault.Save();
        }

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run("project", "export", "billing", "--stage", "staging", "--dotenv", "--stdout", "--vault", harness.VaultPath));

        Assert.Contains("API_KEY=sk_staging_secret", harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_live_secret", harness.Out, StringComparison.Ordinal);
        Assert.Contains("billing · staging has 1 value", harness.Err, StringComparison.Ordinal);

        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run("project", "export", "billing", "--stage", "staging", "--vault", harness.VaultPath));
        Assert.Matches(@"^\[billing id=[a-z2-9]{8}\]\n# keypaste-seal: ", harness.Out);
        Assert.DoesNotContain("staging", harness.Out, StringComparison.Ordinal);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.NotFound, harness.Run("project", "export", "billing", "--stage", "qa", "--vault", harness.VaultPath));
        Assert.Contains("'billing' has no 'qa' stage", harness.Err, StringComparison.Ordinal);
    }
}
