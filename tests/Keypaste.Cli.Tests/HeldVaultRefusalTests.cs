using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// A verb that saves is refused, before any password is read, while the desktop app
/// holds the vault and nothing answers on its pipe, and the refusal names the holder and what to do next;
/// with the holder answering, a verb that edits items sends it the edit instead.
/// </summary>
/// <remarks>
/// The claim here is this test process's own, standing in for the holder, so this is the fast
/// regression; <c>Keypaste.Processes.Tests.HeldSavesTests</c> checks the same against the app and the agent
/// themselves.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class HeldVaultRefusalTests : IDisposable
{
    private const string _master = "held-vault-master";

    private readonly CliHarness _harness = new();

    public HeldVaultRefusalTests() => _harness.SeedVault(_master, ("Work/github", "gh-held"));

    public void Dispose() => _harness.Dispose();

    public static TheoryData<string, OwnerKind> Verbs()
    {
        var data = new TheoryData<string, OwnerKind>();

        foreach (var verb in new[] { "set", "set --username", "set --generate", "rm", "rm --field", "set --attach", "set --attach --name", "rm --attachment", "unlock-methods", "env set", "env rm", "env pull", "env tag", "import" })
        {
            data.Add(verb, OwnerKind.DesktopApp);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Verbs))]
    public void A_saving_verb_is_refused_a_held_vault_before_its_password(string verb, OwnerKind holder)
    {
        var args = Arguments(verb);
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        var before = File.ReadAllBytes(_harness.VaultPath);
        _harness.Prompt.PromptsSeen.Clear();

        Assert.True(VaultClaim.TryAcquire(home, _harness.VaultPath, holder, out var claim, out var refusal), refusal);

        using (claim)
        {
            _harness.Prompt.Enqueue(_master, _master, "value");
            _harness.AssertExit(ExitCode.InternalError, _harness.Run(args));
        }

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));

        var named = new VaultOwner(holder, Environment.ProcessId, _harness.VaultPath).Describe();
        Assert.Contains($"keypaste: this vault is already unlocked in {named}.", _harness.Err, StringComparison.Ordinal);
        Assert.Contains(
            (holder, verb) switch
            {
                (OwnerKind.DesktopApp, "unlock-methods") => "Change its master password or key file there, in Settings › This vault › Unlock methods › Change…, or run `keypaste lock` and try again.",
                (OwnerKind.DesktopApp, "import") => "Import into it there, with File › Import…, or run `keypaste lock` and try again.",
                (OwnerKind.DesktopApp, _) => "Make the change there, or run `keypaste lock` and try again.",
                _ => "Run `keypaste lock` and try again.",
            },
            _harness.Err,
            StringComparison.Ordinal);
    }

    /// <summary>The app seals a changed file again and writes a new one, but never gives a file its first project line, so each file is told what the app can do for it.</summary>
    [Theory]
    [InlineData(null, "Link this folder there, with ⋯ › Export .env.keypaste…, or run `keypaste lock` and try again.")]
    [InlineData("LOG_LEVEL=debug\n", "Replace this file there, without its own lines, with ⋯ › Export .env.keypaste…, or run `keypaste lock` and try again.")]
    [InlineData("[ci id=p4qz9kab]\nLOG_LEVEL=debug\n", "Run `keypaste run` here and choose Seal again there, or run `keypaste lock` and try again.")]
    public void Project_use_under_the_app_says_what_the_app_can_do_for_this_folders_file(string? file, string next)
    {
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        var folder = Directory.CreateDirectory(Path.Combine(_harness.Directory, "code")).FullName;
        var path = Path.Combine(folder, ".env.keypaste");
        _harness.WorkingDirectory = folder;
        _harness.Prompt.PromptsSeen.Clear();

        if (file is not null)
        {
            File.WriteAllText(path, file);
        }

        Assert.True(VaultClaim.TryAcquire(home, _harness.VaultPath, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);

        using (claim)
        {
            _harness.Prompt.Enqueue(_master, "y");
            _harness.AssertExit(ExitCode.InternalError, _harness.Run("project", "use", "ci", "--vault", _harness.VaultPath));
        }

        Assert.Contains($". {next}", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("Make the change there", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Equal(file, File.Exists(path) ? File.ReadAllText(path) : null);
    }

    [Fact]
    public void Init_is_refused_a_path_another_process_holds_before_its_password()
    {
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        var path = Path.Combine(Path.GetDirectoryName(_harness.VaultPath)!, "new.kdbx");
        _harness.Prompt.PromptsSeen.Clear();

        Assert.True(VaultClaim.TryAcquire(home, path, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);

        using (claim)
        {
            _harness.Prompt.Enqueue(_master, _master);
            _harness.AssertExit(ExitCode.InternalError, _harness.Run("init", path));
        }

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.False(File.Exists(path));
        Assert.Contains(
            $"keypaste: this vault is already unlocked in {new VaultOwner(OwnerKind.DesktopApp, Environment.ProcessId, path).Describe()}.",
            _harness.Err,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_dry_run_import_reads_a_held_vault_without_the_claim()
    {
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        var args = Arguments("import").Append("--dry-run").ToArray();

        Assert.True(VaultClaim.TryAcquire(home, _harness.VaultPath, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);

        using (claim)
        {
            _harness.Prompt.Enqueue("source-held", _master);
            _harness.AssertExit(ExitCode.Success, _harness.Run(args));
        }

        Assert.Contains("nothing was written (--dry-run)", _harness.Out, StringComparison.Ordinal);
    }

    private string[] Arguments(string verb)
    {
        var vault = new[] { "--vault", _harness.VaultPath };

        return verb switch
        {
            "set" => ["set", "Work/github", .. vault],
            "set --username" => ["set", "Work/new", "--username", "alex", .. vault],
            "set --generate" => ["set", "Work/github", "--generate", .. vault],
            "rm" => ["rm", "Work/github", "--yes", .. vault],
            "rm --field" => ["rm", "Work/github", "--field", "KEY", .. vault],
            "set --attach" => ["set", "Work/github", "--attach", Attached(), .. vault],
            "set --attach --name" => ["set", "Work/github", "--attach", Attached(), "--name", "notes.txt", .. vault],
            "rm --attachment" => ["rm", "Work/github", "--attachment", "notes.txt", .. vault],
            "env tag" => ["project", "tag", "ci", "Work/github", "--yes", .. vault],
            "unlock-methods" => ["unlock-methods", "--password", .. vault],
            "env set" => ["project", "set", "ci", "DEPLOY_KEY=held", .. vault],
            "env rm" => ["project", "rm", "ci", "DEPLOY_KEY", "--yes", .. vault],
            "env pull" => ["project", "import", "ci", DotEnv(), "--yes", "--keep", .. vault],
            "import" => ["import", Source(), .. vault],
            _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, null),
        };
    }

    private string Attached()
    {
        var path = Path.Combine(_harness.Directory, "notes.txt");
        File.WriteAllText(path, "attached while held\n");
        return path;
    }

    private string DotEnv()
    {
        var path = Path.Combine(_harness.Directory, ".env");
        File.WriteAllText(path, "DEPLOY_KEY=held\n");
        return path;
    }

    private string Source()
    {
        var path = Path.Combine(_harness.Directory, "source.kdbx");

        if (!File.Exists(path))
        {
            using var source = ClaimedVault.Create(path, "source-held");
            source.AddEntry(new VaultEntry { GroupPath = "Imported", Title = "old", Password = "old-held" });
            source.Save();
        }

        return path;
    }
}
