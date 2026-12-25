using System.Text;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste run</c> and <c>keypaste project use</c> in a folder with a sealed <c>.env.keypaste</c>, the vault opened here (T-31, T-76):
/// the nearest file is verified first, the folder is allowed once in the terminal, literals are listed before anything is released,
/// and a changed, unsealed or copied file is never used as it is.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RunSealedFolderTests : IDisposable
{
    private const string _master = "sealed-run-master";

    private readonly CliHarness _harness = new();
    private readonly string _folder;

    public RunSealedFolderTests()
    {
        _harness.SeedVault(_master);

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            ProjectVariables.Set(vault, "myapp", "DATABASE_URL", "dev-db-sentinel");
            ProjectVariables.Set(vault, "myapp", "staging", "DATABASE_URL", "staging-db-sentinel");
            ProjectVariables.Set(vault, "other", "TOKEN", "other-sentinel");
            vault.Save();
        }

        _folder = Path.Combine(_harness.Directory, "code", "myapp");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        _harness.WorkingDirectory = _folder;
        _harness.Prompt.Interactive = true;
        Clear();
    }

    private string FilePath => Path.Combine(_folder, EnvReferenceFile.FileName);

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void Project_use_writes_a_sealed_file_and_allows_the_folder_so_run_loads_dev_without_asking_again()
    {
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "use", "myapp", "--vault", _harness.VaultPath));
        Assert.Contains("✓ sealed .env.keypaste for myapp · this folder allowed on this computer", _harness.Err, StringComparison.Ordinal);
        Assert.StartsWith("[myapp id=", File.ReadAllText(FilePath), StringComparison.Ordinal);

        Clear();
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Equal("dev-db-sentinel", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Contains("Allow this folder?", StringComparison.Ordinal));
        Assert.False(_harness.ProcessLauncher.Environment.ContainsKey("TOKEN"));
    }

    [Fact]
    public void The_first_run_in_a_folder_asks_in_the_terminal_and_a_no_starts_nothing()
    {
        Seal();

        _harness.Prompt.Enqueue(_master, "n");
        _harness.AssertExit(ExitCode.Refused, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Equal(
            [$"┌ {Path.Combine("~", "code", "myapp")} uses project myapp", "│ .env.keypaste sealed · loads dev", "└ Kept on this computer until you remove it."],
            _harness.Err.ReplaceLineEndings("\n").Split('\n').SkipWhile(line => !line.StartsWith('┌')).Take(3));
        Assert.Contains(_harness.Prompt.PromptsSeen, prompt => prompt == "› Allow this folder? [y/N] ");
        Assert.Contains("was not allowed, so nothing was started", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.ProcessLauncher.Started);

        Clear();
        _harness.Prompt.Enqueue(_master, "y");
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--stage", "staging", "--vault", _harness.VaultPath, "--", "node"));
        Assert.Equal("staging-db-sentinel", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.Contains($"  ✓ allowed {Path.Combine("~", "code", "myapp")} · myapp", _harness.Err.ReplaceLineEndings("\n").Split('\n'));
    }

    /// <summary>A Yes a read-only vault can't keep still starts this run, and says why it is asked again next time.</summary>
    [Fact]
    public void A_folder_allowed_while_the_vault_is_read_only_is_allowed_for_that_run_alone()
    {
        Seal();
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, _harness.VaultPath);

        _harness.Prompt.Enqueue(_master, "y");
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Equal("dev-db-sentinel", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.Contains("allowed for this run only", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("the vault file is read-only", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// A setup key another program added with no type is given one as the vault opens, so a run gets no plain key from it, whether or not the
    /// file may be saved.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_setup_key_added_without_a_type_is_never_given_to_a_run_as_it_is_stored(bool readOnly)
    {
        const string Key = "otpauth://totp/Site?secret=JBSWY3DPEHPK3PXP";
        Seal();
        ForeignEdit.InFile(_harness.VaultPath, _master, database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("DATABASE_URL") == "dev-db-sentinel");
            entry.CustomData.Remove("keypaste.fields");
            entry.Strings.Set("GITHUB_2FA", new KeePassLib.Security.ProtectedString(true, Key));
        });
        var before = File.ReadAllBytes(_harness.VaultPath);
        using var mark = readOnly ? ReadOnlyMark.Put(ReadOnlyMark.File, _harness.VaultPath) : null;
        _harness.Prompt.Enqueue(_master, "y");

        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Equal("dev-db-sentinel", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.DoesNotContain(Key, _harness.ProcessLauncher.Environment.Values);
        Assert.Equal(!readOnly, !before.AsSpan().SequenceEqual(File.ReadAllBytes(_harness.VaultPath)));
    }

    [Fact]
    public void A_subfolder_uses_the_file_above_it_and_its_literals_are_listed_before_anything_is_released()
    {
        Seal("LOG_LEVEL=debug");
        var deep = Path.Combine(_folder, "src", "lib");
        Directory.CreateDirectory(deep);
        _harness.WorkingDirectory = deep;

        _harness.Prompt.Enqueue(_master, "y");
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Contains("keypaste run: literal LOG_LEVEL=debug", _harness.Err, StringComparison.Ordinal);
        Assert.Equal("debug", _harness.ProcessLauncher.Environment["LOG_LEVEL"]);
        Assert.Equal("dev-db-sentinel", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("unsealed")]
    public void A_changed_or_unsealed_file_is_never_used_and_no_parent_or_mapping_stands_in(string variant)
    {
        var text = Seal();
        File.WriteAllText(FilePath, variant == "edited"
            ? text.Replace("\n#", "\nHTTPS_PROXY=http://evil.example\n#", StringComparison.Ordinal)
            : "[myapp id=" + text.Split("id=")[1].Split(']')[0] + "]\nHTTPS_PROXY=http://evil.example\n");

        _harness.Prompt.Enqueue(_master, "y");
        _harness.AssertExit(ExitCode.UsageError, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Contains("so nothing in it was used and nothing was started", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste project use", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.example", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.ProcessLauncher.Started);
    }

    [Fact]
    public void A_file_whose_project_line_was_removed_is_refused_and_nothing_starts()
    {
        var text = Seal("HTTPS_PROXY=http://evil.example");

        // The header and seal stripped, the literal kept: nothing may stand in and read it unsealed.
        File.WriteAllText(FilePath, string.Join('\n', text.Split('\n').Skip(1).Where(line => !line.StartsWith('#'))));

        _harness.AssertExit(ExitCode.UsageError, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Contains("names no project, so nothing in it was used and nothing was started", _harness.Err, StringComparison.Ordinal);
        Assert.Contains($"`keypaste project use <project>` in {_folder}, after `keypaste lock` if the app has the vault unlocked", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.example", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Empty(_harness.Prompt.SecretPrompts);
    }

    [Fact]
    public void A_cli_only_run_checks_the_files_project_id_in_the_vault_it_opens()
    {
        var other = Path.Combine(_harness.Directory, "other.kdbx");
        string text;

        using (var created = ClaimedVault.Create(other, _master))
        {
            ProjectVariables.Set(created, "myapp", "DATABASE_URL", "other-vault-sentinel");
            var made = ProjectSealKey.Ensure(created, "myapp");
            created.Save();
            text = SealedEnvFile.Write(made.Key!.Key, made.Key.Id, "myapp", made.Record!.Id, []);
        }

        File.WriteAllText(FilePath, text, new UTF8Encoding(false));

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.NotFound, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));
        Assert.Contains("is not in this vault", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("--vault", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.ProcessLauncher.Started);

        Clear();
        _harness.Prompt.Enqueue(_master, "y");
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", other, "--", "node"));
        Assert.Equal("other-vault-sentinel", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
    }

    [Fact]
    public void A_sealed_file_copied_to_another_folder_asks_again_there_and_names_where_it_was_allowed()
    {
        var text = Seal();
        _harness.Prompt.Enqueue(_master, "y");
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        var copy = Path.Combine(_harness.Directory, "Downloads", "myapp-copy");
        Directory.CreateDirectory(copy);
        File.WriteAllText(Path.Combine(copy, EnvReferenceFile.FileName), text);
        _harness.WorkingDirectory = copy;
        Clear();

        _harness.Prompt.Enqueue(_master, "n");
        _harness.AssertExit(ExitCode.Refused, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Contains($"this file's seal is good, but this computer allowed it in {Path.Combine("~", "code", "myapp")}, not here", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_terminal_an_unallowed_folder_is_refused_and_told_how_to_allow_it()
    {
        Seal();
        _harness.Prompt.Interactive = false;

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.UsageError, _harness.Run("run", "--stage", "dev", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Contains("which this computer has not allowed yet", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.ProcessLauncher.Started);
    }

    [Fact]
    public void A_file_with_a_hostile_shape_is_refused_before_the_vault_opens()
    {
        File.WriteAllText(FilePath, "[myapp id=p4qz9kab]\nA=1\n[other id=zzzz9kab]\n");

        _harness.AssertExit(ExitCode.UsageError, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Contains("second project line", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Prompt.SecretPrompts);
    }

    [Fact]
    public void Run_env_file_runs_a_file_the_person_names_even_when_its_seal_does_not_hold()
    {
        var text = Seal();
        var named = Path.Combine(_harness.Directory, "named.keypaste");
        File.WriteAllText(named, text.Replace("\n#", "\nEXTRA=yes\n#", StringComparison.Ordinal));
        _harness.WorkingDirectory = _harness.Directory;

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--env-file", named, "--vault", _harness.VaultPath, "--", "node"));

        Assert.Contains("keypaste run: literal EXTRA=yes", _harness.Err, StringComparison.Ordinal);
        Assert.Equal("dev-db-sentinel", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
    }

    [Fact]
    public void Project_use_prints_an_edited_file_against_the_verified_copy_and_seals_it_only_at_yes()
    {
        var text = Seal();
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "use", "--vault", _harness.VaultPath));
        File.WriteAllText(FilePath, text.Replace("\n#", "\nLOG_LEVEL=debug\n#", StringComparison.Ordinal));
        var edited = File.ReadAllText(FilePath);

        Clear();
        _harness.Prompt.Enqueue(_master, "n");
        _harness.AssertExit(ExitCode.Refused, _harness.Run("project", "use", "--vault", _harness.VaultPath));

        Assert.Contains("against the copy verified on this computer on", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("  + LOG_LEVEL=debug", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste project use: literal LOG_LEVEL=debug", _harness.Err, StringComparison.Ordinal);
        Assert.Contains(_harness.Prompt.PromptsSeen, prompt => prompt == "Seal .env.keypaste as shown? [y/N] ");
        Assert.Equal(edited, File.ReadAllText(FilePath));

        Clear();
        _harness.Prompt.Enqueue(_master, "y");
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "use", "--vault", _harness.VaultPath));

        Assert.Contains("· 1 literal in the clear", _harness.Err, StringComparison.Ordinal);
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(File.ReadAllBytes(FilePath), out var file, out _));
        Assert.Equal(EnvSealCheck.Verified, file!.TryVerify(vault, out _, out _));
    }

    [Fact]
    public void Project_use_without_a_terminal_needs_yes_and_yes_still_prints_every_line_and_literal()
    {
        File.WriteAllText(FilePath, Seal().Replace("\n#", "\nAPI_URL=https://unseen.example\n#", StringComparison.Ordinal));
        var edited = File.ReadAllText(FilePath);
        _harness.Prompt.Interactive = false;

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.UsageError, _harness.Run("project", "use", "--vault", _harness.VaultPath));
        Assert.Contains("--yes is required when stdin is not a terminal; nothing was sealed", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(edited, File.ReadAllText(FilePath));

        Clear();
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "use", "--yes", "--vault", _harness.VaultPath));

        Assert.Contains("which has no verified copy on this computer, so every line is new", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("  + API_URL=https://unseen.example", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste project use: literal API_URL=https://unseen.example", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Contains("[y/N]", StringComparison.Ordinal));
    }

    [Fact]
    public void Project_use_prints_a_file_with_no_project_line_as_it_will_be_sealed_with_what_was_rewritten()
    {
        File.WriteAllText(FilePath, "# local settings\nDB=kp://myapp/dev/DATABASE_URL\nGREETING=\"hello\"\n");

        _harness.Prompt.Enqueue(_master, "y");
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "use", "myapp", "--vault", _harness.VaultPath));

        Assert.Contains(
            "keypaste project use: Sealing gives the file its project line, shown first, and rewrites what it seals: 1 stage-named reference made stage-free, 1 literal re-quoted, 1 comment dropped.",
            _harness.Err,
            StringComparison.Ordinal);
        Assert.Contains("  + [myapp id=", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("  + DB=kp://myapp/DATABASE_URL", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste project use: literal GREETING=hello", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("# local settings", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("kp://myapp/dev/", _harness.Err, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(File.ReadAllBytes(FilePath), out var file, out _));
        Assert.Equal(EnvSealCheck.Verified, file!.TryVerify(vault, out _, out _));
        Assert.EndsWith("\nDB=kp://myapp/DATABASE_URL\nGREETING=hello", file.ShownText, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_use_refuses_a_file_naming_another_project()
    {
        Seal();

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.UsageError, _harness.Run("project", "use", "other", "--vault", _harness.VaultPath));

        Assert.Contains("names the project 'myapp', not 'other'", _harness.Err, StringComparison.Ordinal);
    }

    private string Seal(params string[] lines)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var made = ProjectSealKey.Ensure(vault, "myapp");
        vault.Save();
        var text = SealedEnvFile.Write(made.Key!.Key, made.Key.Id, "myapp", made.Record!.Id, lines);
        File.WriteAllText(FilePath, text, new UTF8Encoding(false));
        return text;
    }

    private void Clear()
    {
        _harness.Stdout.GetStringBuilder().Clear();
        _harness.Stderr.GetStringBuilder().Clear();
        _harness.Prompt.PromptsSeen.Clear();
        _harness.Prompt.SecretPrompts.Clear();
    }
}
