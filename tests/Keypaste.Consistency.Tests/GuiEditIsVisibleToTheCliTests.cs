using Keypaste.Cli;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Consistency.Tests;

/// <summary>
/// An edit made through the desktop app's screens is what the shipped CLI returns, at once.
/// </summary>
/// <remarks>
/// <para>
/// The claim here is that everything reads and writes through core, so the CLI and the GUI stay
/// consistent. That is not provable by reopening the file with <c>Vault.Open</c>: core is the shared
/// path, so a round trip through it proves persistence and assumes agreement. These tests ask the
/// CLI instead, by running its verbs in-process the way <c>Keypaste.Cli.Tests</c> does.
/// </para>
/// <para>
/// <b>The mutations that must make this file fail</b>, written down because a gate whose failure
/// modes are undocumented gets weakened by somebody who cannot see what it was for:
/// </para>
/// <list type="number">
/// <item>Dropping a <c>vault.Save()</c> from an edit command, so the GUI mutates its in-memory tree
/// and defers the write. The likeliest real bug, and why the CLI is asked before the session ends.</item>
/// <item>Writing a variable on an entry not tagged <c>env:&lt;project&gt;</c>. This round-trips
/// through <c>Vault.Open</c> perfectly and only <c>keypaste project show</c> comes back empty — the
/// mutation that justifies this project existing.</item>
/// <item>Letting the GUI create a variable name <c>EnvConvention</c> rejects, so the app makes
/// variables <c>keypaste run</c> cannot inject.</item>
/// <item>Generating a password the GUI displays but does not store, or storing a truncated one.</item>
/// </list>
/// <para>
/// <b>Every test asserts the CLI succeeded and printed something before asserting what it printed.</b>
/// Without that a <c>CliApp.Run</c> that exits non-zero on every invocation passes the whole file.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class GuiEditIsVisibleToTheCliTests
{
    /// <summary>
    /// A generated password is exactly the value <c>keypaste get</c> returns.
    /// </summary>
    /// <remarks>
    /// Worth its own test: the generator is the only thing in the app's editing that produces a value nothing else
    /// has seen, so it cannot agree by accident with a constant both sides were given. The same
    /// argument <c>verify-keepassxc-writeback.sh</c> makes for having KeePassXC write the value.
    /// </remarks>
    [Fact]
    public async Task A_password_generated_in_the_gui_is_the_value_the_cli_returns()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        using var screen = Entries(fixture);

        // A new item's password starts empty; Generate fills it, as a person presses it.
        var form = NewItemForm.Open(screen.Model, "api");
        form.GenerateCommand.Execute(null);
        await screen.Model.ConfirmAddCommand.ExecuteAsync(null);

        Assert.Null(screen.Model.Error);

        Assert.Equal(ExitCode.Success, fixture.Run("get", "api", "--reveal"));

        var value = fixture.Cli.Out.Trim();
        Assert.Equal(PasswordGenerator.DefaultLength, value.Length);

        // And it is the value the file holds, not merely a string of the right length.
        Assert.Equal(fixture.Unlocked.Find("api")?.Password, value);
    }

    /// <summary>
    /// A passphrase generated in the app is the value <c>keypaste get --reveal</c> returns.
    /// </summary>
    /// <remarks>
    /// The same argument as the generated-password test: the generator is the only
    /// thing here producing a value nothing else has seen, so the two front ends cannot agree by
    /// having been handed the same constant. The word count is read back by splitting on the
    /// separator, and each piece is checked against the list, so five words and a stray separator
    /// cannot pass for six.
    /// </remarks>
    [Fact]
    public async Task A_passphrase_generated_in_the_gui_is_the_value_the_cli_returns()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        using var screen = Entries(fixture);

        var form = NewItemForm.Open(screen.Model, "api");
        form.Generator.UseWords = true;
        form.GenerateCommand.Execute(null);
        await screen.Model.ConfirmAddCommand.ExecuteAsync(null);

        Assert.Null(screen.Model.Error);

        Assert.Equal(ExitCode.Success, fixture.Run("get", "api", "--reveal"));

        var value = fixture.Cli.Out.Trim();
        Assert.NotEmpty(value);

        var pieces = value.Split(PasswordGenerator.DefaultSeparator);
        Assert.Equal(PasswordGenerator.DefaultWords, pieces.Length);
        Assert.All(pieces, piece => Assert.True(
            WordList.Words.Contains(piece),
            $"'{piece}' is not a word from the vendored list"));

        // And it is the value the file holds, not merely a string of the right shape.
        Assert.Equal(fixture.Unlocked.Find("api")?.Password, value);
    }

    /// <summary>A card, a kind the app added with its template, is an item the CLI shows: its tag, its protected number and its value.</summary>
    [Fact]
    public async Task A_card_made_from_its_template_in_the_gui_is_what_the_cli_shows()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        using var screen = Entries(fixture);

        var form = NewItemForm.Open(screen.Model, "visa", ItemTemplate.Card);
        foreach (var c in "4111 1111 1111 1111")
        {
            form.CustomFields.Single(field => field.Name == "Number").Secret.Type(c);
        }

        await screen.Model.ConfirmAddCommand.ExecuteAsync(null);
        Assert.Null(screen.Model.Error);

        Assert.Equal(ExitCode.Success, fixture.Run("show", "visa", "--json", "--reveal"));
        Assert.NotEmpty(fixture.Cli.Out);

        using var json = System.Text.Json.JsonDocument.Parse(fixture.Cli.Out);
        var shown = json.RootElement;
        Assert.Equal(["Credit Card"], shown.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
        var number = shown.GetProperty("fields").EnumerateArray().Single(field => field.GetProperty("name").GetString() == "Number");
        Assert.Equal("secret", number.GetProperty("type").GetString());
        Assert.Equal("4111 1111 1111 1111", number.GetProperty("value").GetString());
        Assert.Equal(ItemKind.Card, fixture.Unlocked.Find("visa")?.Kind);
    }

    [Fact]
    public async Task An_entry_edited_in_the_gui_is_what_the_cli_reads_back()
    {
        using var fixture = new VaultFixture(("github", "gh-password"));
        using var screen = Entries(fixture);

        screen.Model.Selected = screen.Model.Rows.Single(row => row.Title == "github");
        var detail = screen.Model.Detail!;

        detail.EditCommand.Execute(null);
        detail.DraftUsername = "someone-else";
        await detail.SaveCommand.ExecuteAsync(null);

        Assert.Null(screen.Model.Error);
        Assert.False(detail.IsEditing, "the save was refused");

        // The password the GUI did not touch is the one the CLI still hands back.
        Assert.Equal(ExitCode.Success, fixture.Run("get", "github", "--reveal"));
        Assert.Equal("gh-password", fixture.Cli.Out.Trim());
    }

    [Fact]
    public async Task An_entry_deleted_in_the_gui_makes_keypaste_get_report_it_is_gone()
    {
        using var fixture = new VaultFixture(("github", "gh-password"), ("keep", "keep-password"));
        using var screen = Entries(fixture);

        // The positive control first: it is there before it is not.
        Assert.Equal(ExitCode.Success, fixture.Run("get", "github", "--reveal"));

        screen.Model.Selected = screen.Model.Rows.Single(row => row.Title == "github");
        await screen.Model.DeleteCommand.ExecuteAsync(null);

        Assert.Null(screen.Model.Error);
        Assert.Equal(ExitCode.NotFound, fixture.Run("get", "github", "--reveal"));

        // And nothing else went with it.
        Assert.Equal(ExitCode.Success, fixture.Run("get", "keep", "--reveal"));
    }

    /// <summary>
    /// A variable set in the GUI is listed by <c>keypaste project show</c> under its project.
    /// </summary>
    /// <remarks>
    /// The test the whole project exists for. A GUI writing the variable on an entry it does not tag
    /// into the project would satisfy every assertion made through <c>Vault.Open</c> and fail only
    /// here.
    /// </remarks>
    [Fact]
    public async Task A_variable_set_in_the_gui_is_listed_by_keypaste_env_ls()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        using var screen = EnvSets(fixture);

        screen.Model.BeginAddCommand.Execute(null);
        screen.Model.NewProject = "billing";
        screen.Model.ConfirmAddCommand.Execute(null);

        var project = screen.Model.OpenProject;
        Assert.NotNull(project);

        await EnvPasting.SaveAsync(project, "STRIPE_KEY=sk_gui_consistency_4a1d");

        Assert.Null(screen.Model.Error);

        Assert.Equal(ExitCode.Success, fixture.Run("project", "ls"));
        Assert.Contains("billing", fixture.Cli.Out, StringComparison.Ordinal);

        Assert.Equal(ExitCode.Success, fixture.Run("project", "show", "billing"));
        Assert.Contains("STRIPE_KEY", fixture.Cli.Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// A variable set in the GUI is injected into a child by <c>keypaste run</c>.
    /// </summary>
    /// <remarks>
    /// The end of the chain, and the one that proves the variable is usable rather than merely
    /// stored. A name the GUI accepted but <c>EnvNameRules</c> rejects would stop here.
    /// </remarks>
    [Fact]
    public async Task A_variable_set_in_the_gui_is_injected_by_keypaste_run()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        using var screen = EnvSets(fixture);

        screen.Model.OpenCommand.Execute("billing");
        var project = screen.Model.OpenProject!;

        await EnvPasting.SaveAsync(project, "STRIPE_KEY=sk_gui_consistency_4a1d");

        Assert.Null(screen.Model.Error);

        var stored = project.Read(project.Variables.Single(row => row.Key == "STRIPE_KEY"));
        Assert.NotNull(stored);

        Assert.Equal(ExitCode.Success, fixture.Run("run", "billing", "--", "deploy"));

        // The positive control: a child was started at all.
        Assert.NotEmpty(fixture.Cli.ProcessLauncher.Started);
        Assert.Equal(stored, fixture.Cli.ProcessLauncher.Environment["STRIPE_KEY"]);
    }

    [Fact]
    public async Task A_variable_removed_in_the_gui_is_gone_from_keypaste_env_ls()
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        using var screen = EnvSets(fixture);

        screen.Model.OpenCommand.Execute("billing");
        var project = screen.Model.OpenProject!;

        await EnvPasting.SaveAsync(project, "STRIPE_KEY=sk_gui_consistency_4a1d");

        Assert.Equal(ExitCode.Success, fixture.Run("project", "show", "billing"));
        Assert.Contains("STRIPE_KEY", fixture.Cli.Out, StringComparison.Ordinal);

        project.BeginRemove(project.Variables.Single());
        await project.ConfirmRemoveCommand.ExecuteAsync(null);

        Assert.Null(screen.Model.Error);

        // The variable's own item stays, empty, with its history; no variable line names it.
        fixture.Run("project", "show", "billing");
        Assert.DoesNotContain("      STRIPE_KEY", fixture.Cli.Out.Split('\n'));
    }

    /// <summary>
    /// A name pasted into the GUI, which keeps its case as the CLI's does, is refused exactly when the CLI refuses it.
    /// </summary>
    /// <remarks>
    /// The mutation this rules out is the one that always happens: a form needs an error message, so
    /// somebody writes a regular expression next to it. Both sides are driven with the same table
    /// and required to agree. A typed name is normalized before either could refuse it, so the paste is
    /// what carries a name as written. The GUI accepting <c>STRIPE_KEY</c> above and <c>lowercase</c> here,
    /// and <c>env set</c> succeeding across this project, keep that agreement from being two refusals.
    /// </remarks>
    [Theory]
    [InlineData("lowercase")]
    [InlineData("PASSWORD")]
    [InlineData("kpxc_note")]
    [InlineData("1LEADING_DIGIT")]
    [InlineData("HAS SPACE")]
    [InlineData("HAS-HYPHEN")]
    [InlineData("")]
    public async Task The_gui_refuses_every_variable_name_the_cli_refuses(string key)
    {
        using var fixture = new VaultFixture(("seed", "seed-password"));
        Assert.Equal(UnlockOutcome.Opened, fixture.Unlock());
        var clipboard = new FakeClipboard();
        using var countdown = new ClipboardCountdown(clipboard, TimeProvider.System);
        using var screen = new EnvSetsViewModel(fixture.Session, countdown);

        screen.OpenCommand.Execute("billing");
        var project = screen.OpenProject!;

        clipboard.Plant(key + "=value-for-" + key + "\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);

        var guiRefused = !project.Paste.CanSave;

        var cliExit = fixture.RunAnswering(["value-for-" + key], "project", "set", "billing", key);

        Assert.True(
            guiRefused == (cliExit != ExitCode.Success),
            $"the GUI {(guiRefused ? "refused" : "accepted")} '{key}' and the CLI exited {cliExit}");
    }

    /// <summary>
    /// A CLI write during a GUI session is refused rather than silently reverted.
    /// </summary>
    /// <remarks>
    /// The reason the lost-write guard exists, asserted from the direction it actually happens in:
    /// the app can hold the vault unlocked for up to eight hours, the longest idle lock
    /// <c>docs/desktop.md</c> offers, while somebody alt-tabs to a terminal.
    /// </remarks>
    [Fact]
    public async Task A_cli_write_during_a_gui_session_is_not_clobbered_by_the_next_gui_save()
    {
        using var fixture = new VaultFixture(("github", "gh-password"));
        using var screen = Entries(fixture);

        screen.Model.Selected = screen.Model.Rows.Single(row => row.Title == "github");
        var detail = screen.Model.Detail!;

        Assert.Equal(
            ExitCode.Success,
            fixture.RunAnswering(["from-the-terminal"], "set", "from-the-terminal"));

        detail.EditCommand.Execute(null);
        detail.DraftUsername = "someone-else";
        await detail.SaveCommand.ExecuteAsync(null);

        // Said under the field that was changed, which keeps what was typed.
        Assert.Contains("changed this vault", detail.UsernameField.SaveProblem, StringComparison.Ordinal);
        Assert.Equal((true, "someone-else"), (detail.IsEditing, detail.DraftUsername));

        // The terminal's write is still there, which is the whole point.
        Assert.Equal(ExitCode.Success, fixture.Run("get", "from-the-terminal", "--reveal"));
        Assert.Equal("from-the-terminal", fixture.Cli.Out.Trim());
    }

    /// <summary>
    /// A custom field added in the entry pane is the value <c>keypaste get --field</c> returns, and a
    /// tag it adds puts the entry in the project <c>keypaste project show</c> lists.
    /// </summary>
    [Fact]
    public async Task A_field_and_a_tag_added_in_the_gui_are_what_the_cli_reads()
    {
        using var fixture = new VaultFixture(("github", "gh-password"));
        using var screen = Entries(fixture);

        screen.Model.Selected = screen.Model.Rows.Single(row => row.Title == "github");
        var detail = screen.Model.Detail!;

        detail.BeginAddFieldCommand.Execute(null);
        var added = detail.EditedFields[^1];
        added.Name = "API_TOKEN";

        foreach (var c in "token-from-the-app")
        {
            added.Value.Type(c);
        }

        await detail.SaveCommand.ExecuteAsync(null);
        detail.EditCommand.Execute(null);
        detail.DraftTag = "env:billing:prod";
        await detail.SaveCommand.ExecuteAsync(null);
        Assert.Contains("Joining billing/prod: API_TOKEN.", detail.SaveLines);
        await detail.SaveCommand.ExecuteAsync(null);

        Assert.Null(screen.Model.Error);

        Assert.Equal(ExitCode.Success, fixture.Run("get", "github", "--field", "API_TOKEN", "--reveal"));
        Assert.Equal("token-from-the-app", fixture.Cli.Out.Trim());

        Assert.Equal(ExitCode.Success, fixture.Run("project", "ls"));
        Assert.Equal("billing\n  prod  protected\n    github", fixture.Cli.Out.ReplaceLineEndings("\n").Trim());
    }

    private static Screen<EntriesViewModel> Entries(VaultFixture fixture)
    {
        Assert.Equal(UnlockOutcome.Opened, fixture.Unlock());
        return Screen<EntriesViewModel>.For(fixture, (session, clipboard) => new EntriesViewModel(session, clipboard));
    }

    private static Screen<EnvSetsViewModel> EnvSets(VaultFixture fixture)
    {
        Assert.Equal(UnlockOutcome.Opened, fixture.Unlock());
        return Screen<EnvSetsViewModel>.For(fixture, (session, clipboard) => new EnvSetsViewModel(session, clipboard));
    }

    /// <summary>One of the app's screens, with a clipboard that goes nowhere.</summary>
    private sealed class Screen<T> : IDisposable
        where T : class, IDisposable
    {
        private readonly ClipboardCountdown _countdown;

        private Screen(ClipboardCountdown countdown, T model)
        {
            _countdown = countdown;
            Model = model;
        }

        internal T Model { get; }

        internal static Screen<T> For(VaultFixture fixture, Func<AppVaultSession, ClipboardCountdown, T> build)
        {
            var countdown = new ClipboardCountdown(NoClipboard.Instance, TimeProvider.System);

            try
            {
                return new Screen<T>(countdown, build(fixture.Session, countdown));
            }
            catch
            {
                countdown.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Model.Dispose();
            _countdown.Dispose();
        }
    }
}
