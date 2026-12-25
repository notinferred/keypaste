using Keypaste.Cli;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Consistency.Tests;

/// <summary>
/// A variable added to a stage in Projects is what <c>keypaste run --stage</c> injects, and
/// a stage the CLI writes is the one the screen shows.
/// </summary>
/// <remarks>
/// The mutations this must catch: the screen writing a stage's key on an entry not tagged into
/// it, a key landing on another stage's home entry, and an edit landing in the stage that was
/// selected before.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ProfileSetInTheAppIsWhatTheCliRunsTests
{
    private const string _staging = "sk_staging_consistency_7e21";

    [Fact]
    public async Task ProfileSetInTheAppIsWhatTheCliRuns()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        Assert.Equal(ExitCode.Success, fixture.Run("project", "set", "billing", "DATABASE_URL=dev-db"));
        Assert.Equal(ExitCode.Success, fixture.Run("project", "set", "billing", "DATABASE_URL=prod-db", "--stage", "prod"));
        Assert.Equal(UnlockOutcome.Opened, fixture.Unlock());

        using var countdown = new ClipboardCountdown(new FakeClipboard(), TimeProvider.System);
        using var screen = new EnvSetsViewModel(fixture.Session, countdown);
        screen.OpenCommand.Execute("billing");
        var project = screen.OpenProject!;

        Assert.Equal(["dev", "prod"], project.Profiles.Select(profile => profile.Name));
        project.Columns.Single(stage => stage.Name == "prod").Select.Execute(null);
        Assert.Equal(["DATABASE_URL"], project.Variables.Select(row => row.Key));

        project.SelectedProfile = "staging";
        await EnvPasting.SaveAsync(project, "STRIPE_KEY=" + _staging);
        Assert.Null(screen.Error);
        Assert.Equal(["dev", "staging", "prod"], project.Columns.Select(stage => stage.Name));
        Assert.Equal("Missing in dev and prod", project.Rows.Single(row => row.Key == "STRIPE_KEY").MissingNote);

        Assert.Equal(ExitCode.Success, fixture.Run("project", "show", "billing", "--stage", "staging"));
        Assert.Equal(["staging", "env/billing/STRIPE_KEY", "STRIPE_KEY"], fixture.Cli.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        Assert.Equal(ExitCode.Success, fixture.Run("run", "--stage", "staging", "billing", "--", "deploy"));
        Assert.Equal(_staging, fixture.Cli.ProcessLauncher.Environment["STRIPE_KEY"]);
        Assert.False(fixture.Cli.ProcessLauncher.Environment.ContainsKey("DATABASE_URL"));

        Assert.Equal(ExitCode.Success, fixture.Run("run", "billing", "--", "deploy"));
        Assert.Equal("dev-db", fixture.Cli.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.False(fixture.Cli.ProcessLauncher.Environment.ContainsKey("STRIPE_KEY"));
    }
}
