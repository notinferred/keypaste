using Keypaste.Cli;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Consistency.Tests;

/// <summary>
/// A <c>.env</c> imported on the app's Env Sets screen is exactly what the next <c>keypaste run</c>
/// injects.
/// </summary>
/// <remarks>
/// The CLI is asked rather than the file, because the claim is that both front ends read the import
/// under one convention. The mutations this must catch: an import written under another group, a
/// value changed on the way in, and an import that writes a variable the file did not name.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ImportedDotEnvIsVisibleToTheCliTests : IDisposable
{
    private const string _first = "sk_live_imported_4e1b+/=";
    private const string _second = "postgres://u:p@db/app?x=1";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-import-cli-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task A_dotenv_imported_in_the_app_is_what_keypaste_run_injects()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        Assert.Equal(ExitCode.Success, fixture.RunAnswering(["the-old-value"], "project", "set", "billing", "STRIPE_KEY"));
        Assert.Equal(UnlockOutcome.Opened, fixture.Unlock());

        var file = Path.Combine(_directory, ".env");
        File.WriteAllText(file, $"STRIPE_KEY=\"{_first}\"\nexport DATABASE_URL={_second}\n");

        using var countdown = new ClipboardCountdown(new FakeClipboard(), TimeProvider.System);
        using var screen = new EnvSetsViewModel(fixture.Session, countdown);
        screen.OpenCommand.Execute("billing");
        var project = screen.OpenProject!;

        await project.CheckFileAsync(file);
        Assert.True(project.IsImporting, screen.Error);
        await project.Import!.ImportCommand.ExecuteAsync(null);
        Assert.Null(screen.Error);
        Assert.True(File.Exists(file));

        Assert.Equal(ExitCode.Success, fixture.Run("project", "show", "billing"));
        Assert.Equal(["dev", "env/billing/DATABASE_URL", "DATABASE_URL", "env/billing/STRIPE_KEY", "STRIPE_KEY"], fixture.Cli.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        Assert.Equal(ExitCode.Success, fixture.Run("run", "billing", "--", "deploy"));
        Assert.Equal(_first, fixture.Cli.ProcessLauncher.Environment["STRIPE_KEY"]);
        Assert.Equal(_second, fixture.Cli.ProcessLauncher.Environment["DATABASE_URL"]);
    }
}
