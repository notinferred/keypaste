using Keypaste.Cli;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Consistency.Tests;

/// <summary>
/// A whole <c>.env</c> pasted into a stage in Projects is exactly what <c>keypaste project export</c> gives, value for value, and
/// what Copy as .env gives back.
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
        "NOTE=\"first line\nsecond = line\"\n" +
        "\n" +
        "EMPTY=\n";

    [Fact]
    public async Task A_pasted_dotenv_is_what_the_cli_exports()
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

        await project.Table.PasteCommand.ExecuteAsync(null);
        Assert.True(project.IsImporting, screen.Error);
        Assert.Equal(["STRIPE_KEY", "DATABASE_URL", "SIGNING_SECRET", "QUOTED_HASH", "NOTE", "EMPTY"], project.Import!.Lines.Select(line => line.Name));
        Assert.NotNull(project.Import.Lines[0].Replaces);

        await project.Import.ImportCommand.ExecuteAsync(null);
        Assert.Null(screen.Error);

        Assert.True(fixture.Run("project", "export", "billing", "--reveal", "--stdout") == ExitCode.Success, fixture.Cli.Err);
        var injected = fixture.Cli.Exported();
        Assert.Equal("postgres://app:p%40ss@db:5432/app?sslmode=require", injected["DATABASE_URL"]);
        Assert.Equal("sk_test_paste_7c1e", injected["STRIPE_KEY"]);
        Assert.Equal("a b#c=d", injected["SIGNING_SECRET"]);
        Assert.Equal("has # inside", injected["QUOTED_HASH"]);
        Assert.Equal("first line\nsecond = line", injected["NOTE"]);
        Assert.Equal(string.Empty, injected["EMPTY"]);

        // Every new key has its own item titled with its name, the replaced one stays where it already lived.
        foreach (var key in new[] { "DATABASE_URL", "EMPTY", "NOTE", "QUOTED_HASH", "SIGNING_SECRET", "STRIPE_KEY" })
        {
            Assert.Equal([key], fixture.Unlocked.Fields(Core.EnvStore.VariableItem("billing", key))!.Select(field => field.Name));
        }

        // Copy as .env gives back what keypaste project export writes.
        var file = Path.Combine(Path.GetDirectoryName(fixture.VaultPath)!, "exported.env");
        Assert.True(fixture.Run("project", "export", "billing", file, "--reveal", "--yes") == ExitCode.Success, fixture.Cli.Err);
        var exported = File.ReadAllText(file);
        await project.Copy.CopyAsync("dev");
        await countdown.SettledAsync();
        Assert.Null(screen.Error);
        Assert.True(clipboard.ContentWasSetAsASecret);
        Assert.Equal(exported.TrimEnd('\n'), clipboard.Content!.TrimEnd('\n'));
    }

    /// <summary>
    /// A lower-case key typed in the table, or set with <c>keypaste project set</c>, lands on the project's own item and both front ends
    /// list and run it; a lower-case field of a login tagged into the stage is a variable to neither.
    /// </summary>
    [Fact]
    public async Task A_lower_case_name_on_the_home_is_a_variable_to_both_front_ends_and_a_tagged_logins_is_to_neither()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        Assert.True(fixture.Run("project", "set", "billing", "api_url=https://api.example") == ExitCode.Success, fixture.Cli.Err);
        Assert.Equal(UnlockOutcome.Opened, fixture.Unlock());
        var login = new Model.EntryName("services", "Stripe");
        fixture.Unlocked.AddEntry(new Core.VaultEntry { GroupPath = "services", Title = "Stripe", Password = "stripe-login" });
        Assert.True(fixture.Unlocked.SetFields(login, [new Model.FieldWrite("STRIPE_KEY", "sk_test_lower"), new Model.FieldWrite("region", "eu", Protect: false)]));
        Assert.True(fixture.Unlocked.AddTag(login, "env:billing"));
        fixture.Unlocked.Save();

        using var countdown = new ClipboardCountdown(new FakeClipboard(), TimeProvider.System);
        using var screen = new EnvSetsViewModel(fixture.Session, countdown);
        screen.OpenCommand.Execute("billing");
        var project = screen.OpenProject!;

        Assert.True(await project.SaveAsync("dev", "signing_secret", "lower-paste-3a1f"), screen.Error);
        Assert.Null(screen.Error);

        Assert.Equal(["STRIPE_KEY", "api_url", "signing_secret"], project.Table.Keys.Select(key => key.Name).Order(StringComparer.Ordinal));

        Assert.True(fixture.Run("project", "export", "billing", "--reveal", "--stdout") == ExitCode.Success, fixture.Cli.Err);
        var injected = fixture.Cli.Exported();
        Assert.Equal("https://api.example", injected["api_url"]);
        Assert.Equal("lower-paste-3a1f", injected["signing_secret"]);
        Assert.False(injected.ContainsKey("region"));
    }
}
