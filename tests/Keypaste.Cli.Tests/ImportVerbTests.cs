using System.Security.Cryptography;
using System.Text;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Internal;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary><c>keypaste import</c>: copying another KDBX file in, or keeping it where it is.</summary>
/// <remarks>
/// Every test runs under its own <c>KEYPASTE_HOME</c>, because a copy takes the target's claim and
/// keeping a file in place writes the recent-vaults list.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ImportVerbTests : IDisposable
{
    private const string _master = "import-master";
    private const string _sourcePassword = "import-source";

    private readonly CliHarness _cli = new();

    public ImportVerbTests()
    {
        _cli.Environment[KeypasteHome.EnvironmentVariable] = Home;
    }

    private string Home => Path.Combine(_cli.Directory, "home");

    public void Dispose() => _cli.Dispose();

    [Fact]
    public void Import_CopiesAndReports()
    {
        Seed();
        var source = Source("acme.kdbx");

        _cli.Prompt.Enqueue(_sourcePassword, _master);
        var exit = _cli.Run("import", source, "--vault", _cli.VaultPath);

        _cli.AssertExit(ExitCode.Success, exit);
        Assert.Equal(["Password for acme.kdbx: ", CliHarness.MasterPasswordPrompt], _cli.Prompt.PromptsSeen);
        Assert.Contains("  acme.kdbx · KeePass database 4.0 · Argon2d · AES-256", _cli.Err, StringComparison.Ordinal);
        Assert.Contains("  ✓ 2 items · 0 projects · copied into acme", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_cli.Out);

        using var vault = ClaimedVault.Open(_cli.VaultPath, _master);
        Assert.Equal("bank-pw", vault.Find(new EntryName("acme/Banking", "Bank"))!.Password);
        Assert.Equal("api-pw", vault.Find(new EntryName("acme/env/acme-api", "API_KEY"))!.Password);
        Assert.Empty(ProjectCatalog.Read(vault).Projects);
    }

    [Fact]
    public void Import_json_reports_what_was_copied_and_refuses_a_dry_run()
    {
        Seed();
        var source = Source("acme.kdbx");

        _cli.AssertExit(ExitCode.UsageError, _cli.Run("import", source, "--vault", _cli.VaultPath, "--dry-run", "--json"));
        Assert.Empty(_cli.Prompt.PromptsSeen);

        _cli.Prompt.Enqueue(_sourcePassword, _master);
        _cli.AssertExit(ExitCode.Success, _cli.Run("import", source, "--vault", _cli.VaultPath, "--json"));

        using var done = System.Text.Json.JsonDocument.Parse(_cli.Out);
        Assert.Equal("import", done.RootElement.GetProperty("action").GetString());
        Assert.Equal(source, done.RootElement.GetProperty("source").GetString());
        Assert.Equal("acme", done.RootElement.GetProperty("into").GetString());
        Assert.Equal(2, done.RootElement.GetProperty("items").GetInt32());
        Assert.False(done.RootElement.GetProperty("in_place").GetBoolean());
    }

    [Fact]
    public void Import_DryRun_WritesNothing()
    {
        Seed();
        var source = Path.Combine(_cli.Directory, "foreign.kdbx");
        KeePassInterop.WriteForeignUnchecked(source, Encoding.UTF8.GetBytes(_sourcePassword), null, "Argon2id", "ChaCha20");
        var before = File.ReadAllBytes(_cli.VaultPath);

        _cli.Prompt.Enqueue(_sourcePassword, _master);
        var exit = _cli.Run("import", source, "--vault", _cli.VaultPath, "--dry-run");

        _cli.AssertExit(ExitCode.Success, exit);
        Assert.Contains("foreign.kdbx · KeePass database 4.0 · Argon2id · ChaCha20", _cli.Err, StringComparison.Ordinal);
        Assert.Contains("  3 items in 4 groups", _cli.Out, StringComparison.Ordinal);
        Assert.Matches(@"No folder +1  → foreign", _cli.Out);
        Assert.Contains("→ foreign/Banking", _cli.Out, StringComparison.Ordinal);
        Assert.Matches(@"Recycle Bin +1  skipped", _cli.Out);
        Assert.Matches(@"\.keypaste +1  skipped", _cli.Out);
        Assert.Contains("  nothing was written (--dry-run)", _cli.Out, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_cli.VaultPath));
    }

    [Fact]
    public void Import_NoTargetConfigured_IsInPlace_AndRemembersTheVault()
    {
        var source = Source("acme.kdbx");

        _cli.Prompt.Enqueue(_sourcePassword);
        var exit = _cli.Run("import", source);

        _cli.AssertExit(ExitCode.Success, exit);
        Assert.Equal(["Password for acme.kdbx: "], _cli.Prompt.PromptsSeen);
        Assert.Contains("  ✓ 2 items · 0 projects · editing in place", _cli.Err, StringComparison.Ordinal);
        Assert.Contains($"pass --vault {source} or set KEYPASTE_VAULT", _cli.Err, StringComparison.Ordinal);

        var remembered = Assert.Single(RecentVaults.Load(KeypasteHome.RecentPath(Home)));
        Assert.True(PathIdentity.SameFile(source, remembered.Path));
        Assert.Null(remembered.KeyfilePath);
    }

    [Fact]
    public void Import_InPlaceWithInto_IsUsage()
    {
        Seed();
        var source = Source("acme.kdbx");

        Assert.Equal(ExitCode.UsageError, _cli.Run("import", source, "--in-place", "--into", "moved", "--vault", _cli.VaultPath));
        Assert.Equal(ExitCode.UsageError, _cli.Run("import", source, "--into", "moved"));
        Assert.Empty(_cli.Prompt.PromptsSeen);
    }

    [Fact]
    public void Import_Blocked_Exits1_WritingNothing()
    {
        Seed();
        var source = Source("acme.kdbx");
        var before = File.ReadAllBytes(_cli.VaultPath);

        _cli.Prompt.Enqueue(_sourcePassword, _master);
        var exit = _cli.Run("import", source, "--into", "Recycle Bin", "--vault", _cli.VaultPath);

        _cli.AssertExit(ExitCode.UsageError, exit);
        Assert.Contains("Recycle Bin is the Trash's name in a KeePass file", _cli.Err, StringComparison.Ordinal);
        Assert.Contains("nothing was written", _cli.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("✓", _cli.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_cli.VaultPath));
    }

    [Fact]
    public void Import_WrongSourcePassword_Exits4()
    {
        Seed();
        var source = Source("acme.kdbx");

        _cli.Prompt.Enqueue("not-the-password", _master);
        var exit = _cli.Run("import", source, "--vault", _cli.VaultPath);

        _cli.AssertExit(ExitCode.AuthFailed, exit);
        Assert.Contains("keypaste import: wrong password for acme.kdbx", _cli.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(CliHarness.MasterPasswordPrompt, _cli.Prompt.PromptsSeen);
    }

    [Fact]
    public void Import_SourceKeyfileNone_IgnoresTheSibling()
    {
        Seed();
        var source = Source("acme.kdbx");
        File.WriteAllBytes(Path.Combine(_cli.Directory, "acme.keyx"), RandomNumberGenerator.GetBytes(64));

        _cli.Prompt.Enqueue(_sourcePassword);
        var withSibling = _cli.Run("import", source, "--vault", _cli.VaultPath);

        _cli.AssertExit(ExitCode.AuthFailed, withSibling);
        Assert.Contains("key file found: acme.keyx", _cli.Err, StringComparison.Ordinal);
        Assert.Contains("wrong password or key file for acme.kdbx", _cli.Err, StringComparison.Ordinal);

        _cli.Stderr.GetStringBuilder().Clear();
        _cli.Prompt.Enqueue(_sourcePassword, _master);
        var without = _cli.Run("import", source, "--vault", _cli.VaultPath, "--source-keyfile", "none");

        _cli.AssertExit(ExitCode.Success, without);
        Assert.DoesNotContain("key file", _cli.Err, StringComparison.Ordinal);
    }

    private void Seed()
    {
        _cli.SeedVault(_master);
        _cli.Prompt.PromptsSeen.Clear();
    }

    private string Source(string name, Action<Vault>? more = null)
    {
        var path = Path.Combine(_cli.Directory, name);
        using var vault = ClaimedVault.Create(path, _sourcePassword);
        vault.AddEntry(new VaultEntry { Title = "Bank", GroupPath = "Banking", Password = "bank-pw" });
        vault.AddEntry(new VaultEntry { Title = "API_KEY", GroupPath = "env/acme-api", Password = "api-pw" });
        more?.Invoke(vault);
        vault.Save();
        return path;
    }
}
