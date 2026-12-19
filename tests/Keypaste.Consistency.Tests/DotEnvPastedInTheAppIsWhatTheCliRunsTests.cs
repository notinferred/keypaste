using Keypaste.Cli;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Consistency.Tests;

/// <summary>
/// A whole <c>.env</c> pasted into a stage in Projects is exactly what <c>keypaste run</c> injects, value for value, and
/// what <c>keypaste project export --dotenv</c> and Copy as .env give back.
/// </summary>
/// <remarks>
/// The mutations this must catch: the screen parsing a pasted line differently from the CLI's reader (quotes, an
/// <c>export</c> prefix, an inline comment, a value holding <c>=</c> or <c>#</c>), a key landing on an item other than the
/// stage's home, a replaced value written to a second item instead of where it lives, and Copy as .env formatting a
/// value so it reads back as another.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class DotEnvPastedInTheAppIsWhatTheCliRunsTests
{
    private const string _pasted =
        "# copied from the old .env\n" +
        "export DATABASE_URL=postgres://app:p%40ss@db:5432/app?sslmode=require\n" +
        "STRIPE_KEY=\"sk_test_paste_7c1e\"\n" +
        "SIGNING_SECRET='a b#c=d'\n" +
        "QUOTED_HASH=\"has # inside\"\n" +
        "\n" +
        "EMPTY=\n";

    [Fact]
    public async Task A_pasted_dotenv_is_what_keypaste_run_injects()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        Assert.True(fixture.Run("project", "set", "billing", "STRIPE_KEY=sk_test_before") == ExitCode.Success, fixture.Cli.Err);
        Assert.Equal(UnlockOutcome.Opened, fixture.Unlock());

        var clipboard = new FakeClipboard();
        clipboard.Plant(_pasted);
        using var countdown = new ClipboardCountdown(clipboard, TimeProvider.System);
        using var screen = new EnvSetsViewModel(fixture.Session, countdown);
        screen.OpenCommand.Execute("billing");
        var project = screen.OpenProject!;

        await project.Paste.PasteCommand.ExecuteAsync(null);
        Assert.True(project.Paste.IsPreviewing, screen.Error);
        Assert.Equal(
            [("DATABASE_URL", "new"), ("STRIPE_KEY", "replaces the current value"), ("SIGNING_SECRET", "new"), ("QUOTED_HASH", "new"), ("EMPTY", "new")],
            project.Paste.Rows.Select(row => (row.Key, row.Change)));
        Assert.Equal("Add 4 · Replace 1", project.Paste.SaveLabel);

        await project.Paste.ConfirmCommand.ExecuteAsync(null);
        Assert.Null(screen.Error);

        Assert.True(fixture.Run("run", "billing", "--", "deploy") == ExitCode.Success, fixture.Cli.Err);
        var injected = fixture.Cli.ProcessLauncher.Environment;
        Assert.Equal("postgres://app:p%40ss@db:5432/app?sslmode=require", injected["DATABASE_URL"]);
        Assert.Equal("sk_test_paste_7c1e", injected["STRIPE_KEY"]);
        Assert.Equal("a b#c=d", injected["SIGNING_SECRET"]);
        Assert.Equal("has # inside", injected["QUOTED_HASH"]);
        Assert.Equal(string.Empty, injected["EMPTY"]);

        // Every new key has its own item titled with its name, the replaced one stays where it already lived.
        foreach (var key in new[] { "DATABASE_URL", "EMPTY", "QUOTED_HASH", "SIGNING_SECRET", "STRIPE_KEY" })
        {
            Assert.Equal([key], fixture.Unlocked.Fields(Core.EnvStore.VariableItem("billing", key))!.Select(field => field.Name));
        }

        // Copy as .env gives back what keypaste project export --dotenv writes.
        var file = Path.Combine(Path.GetDirectoryName(fixture.VaultPath)!, "exported.env");
        Assert.True(fixture.Run("project", "export", "billing", file, "--dotenv", "--yes") == ExitCode.Success, fixture.Cli.Err);
        var exported = File.ReadAllText(file);
        await project.Copy.CopyDotEnvCommand.ExecuteAsync(null);
        await countdown.SettledAsync();
        Assert.Null(screen.Error);
        Assert.True(clipboard.ContentWasSetAsASecret);
        Assert.Equal(exported.TrimEnd('\n'), clipboard.Content!.TrimEnd('\n'));
    }

    /// <summary>
    /// A lower-case name pasted into a stage, or set with <c>keypaste project set</c>, lands on the stage's home and both front ends
    /// list and run it; a lower-case field of a login tagged into the stage is a variable to neither.
    /// </summary>
    [Fact]
    public async Task A_lower_case_name_on_the_home_is_a_variable_to_both_front_ends_and_a_tagged_logins_is_to_neither()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        Assert.True(fixture.Run("project", "set", "billing", "api_url=https://api.example") == ExitCode.Success, fixture.Cli.Err);
        Assert.Equal(UnlockOutcome.Opened, fixture.Unlock());
        var login = new Core.EntryName("services", "Stripe");
        fixture.Unlocked.AddEntry(new Core.VaultEntry { GroupPath = "services", Title = "Stripe", Password = "stripe-login" });
        Assert.True(fixture.Unlocked.SetFields(login, [new Core.FieldWrite("STRIPE_KEY", "sk_test_lower"), new Core.FieldWrite("region", "eu", Protect: false)]));
        Assert.True(fixture.Unlocked.AddTag(login, "env:billing"));
        fixture.Unlocked.Save();

        var clipboard = new FakeClipboard();
        clipboard.Plant("signing_secret=lower-paste-3a1f\n");
        using var countdown = new ClipboardCountdown(clipboard, TimeProvider.System);
        using var screen = new EnvSetsViewModel(fixture.Session, countdown);
        screen.OpenCommand.Execute("billing");
        var project = screen.OpenProject!;

        await project.Paste.PasteCommand.ExecuteAsync(null);
        Assert.Equal([("signing_secret", "new")], project.Paste.Rows.Select(row => (row.Key, row.Change)));
        await project.Paste.ConfirmCommand.ExecuteAsync(null);
        Assert.Null(screen.Error);

        Assert.Equal(["STRIPE_KEY", "api_url", "signing_secret"], project.Variables.Select(row => row.Key));

        Assert.True(fixture.Run("run", "billing", "--", "deploy") == ExitCode.Success, fixture.Cli.Err);
        var injected = fixture.Cli.ProcessLauncher.Environment;
        Assert.Equal("https://api.example", injected["api_url"]);
        Assert.Equal("lower-paste-3a1f", injected["signing_secret"]);
        Assert.False(injected.ContainsKey("region"));

        // A kp:// reference to a lower-case name resolves as the app shows it.
        var references = Path.Combine(Path.GetDirectoryName(fixture.VaultPath)!, ".env.keypaste");
        File.WriteAllText(references, "SIGNING=kp://billing/dev/signing_secret\n");
        Assert.True(fixture.Run("run", "--env-file", references, "--", "deploy") == ExitCode.Success, fixture.Cli.Err);
        Assert.Equal("lower-paste-3a1f", fixture.Cli.ProcessLauncher.Environment["SIGNING"]);
    }
}
