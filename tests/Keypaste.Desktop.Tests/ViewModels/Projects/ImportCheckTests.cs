using Keypaste.Core;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>The import check: what a .env brings is looked at before anything is saved, and what isn't chosen is not invented.</summary>
[Trait("Level", "UI")]
public sealed class ImportCheckTests : IDisposable
{
    private const string _text = "ALGOLIA_APP_ID=made-up-algolia\nSESSION_SECRET=made-up-session-dev\nSENTRY_AUTH_TOKEN=made-up-other\nEMPTY=\n";

    private readonly TableFixture _on = new();

    private ImportCheckViewModel Check => _on.Project.Import!;

    public void Dispose() => _on.Dispose();

    [Fact]
    public async Task Values_go_to_the_environment_chosen_and_the_others_get_only_names()
    {
        await _on.Project.CheckAsync(_text, null);
        Assert.Equal(["dev"], Check.Environments);
        Assert.Equal(["SENTRY_AUTH_TOKEN", "ALGOLIA_APP_ID", "EMPTY"], Check.Lines.Select(line => line.Name));
        Assert.True(Check.Lines[0].IsReplacing);
        Assert.NotNull(Check.Same);
        Assert.Null(_on.Saved("ALGOLIA_APP_ID", "dev"));

        await Check.ImportCommand.ExecuteAsync(null);

        Assert.Null(_on.Project.Import);
        Assert.Equal("made-up-algolia", _on.Saved("ALGOLIA_APP_ID", "dev"));
        Assert.Null(_on.Saved("ALGOLIA_APP_ID", "prod"));
        Assert.Equal("made-up-other", _on.Saved("SENTRY_AUTH_TOKEN", "dev"));
        Assert.Equal("made-up-sentry-prod", _on.Saved("SENTRY_AUTH_TOKEN", "prod"));
        Assert.Equal(string.Empty, _on.Saved("EMPTY", "dev"));

        await _on.UndoAsync(() => _on.Table.Find("ALGOLIA_APP_ID") is null);
        Assert.Equal("made-up-sentry-dev", _on.Saved("SENTRY_AUTH_TOKEN", "dev"));
    }

    [Fact]
    public async Task Names_alone_are_kept_with_no_value_in_any_environment()
    {
        await _on.Project.CheckAsync(_text, null);
        Check.Targets[0].GetsNames = true;
        Assert.Empty(Check.Environments);

        await Check.ImportCommand.ExecuteAsync(null);

        Assert.All(_on.Table.Find("ALGOLIA_APP_ID")!.Cells, cell => Assert.False(cell.HasValue));
        Assert.DoesNotContain(EnvResolution.List(_on.Session.Unlocked!, "shopfront", "dev").Variables, variable => variable.Key == "ALGOLIA_APP_ID");
        Assert.Equal("made-up-sentry-dev", _on.Saved("SENTRY_AUTH_TOKEN", "dev"));
    }

    [Fact]
    public async Task Nothing_is_imported_when_every_environment_is_left_out()
    {
        await _on.Project.CheckAsync(_text, null);

        foreach (var target in Check.Targets)
        {
            target.Skips = true;
        }

        Assert.False(Check.ImportCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(".env.staging", "staging")]
    [InlineData(".env.production", "prod")]
    [InlineData(".env", "dev")]
    public async Task A_file_named_for_an_environment_gives_that_one_its_values(string file, string environment)
    {
        await _on.Project.CheckAsync(_text, Path.Combine(_on.Home, file));

        Assert.Equal([environment], Check.Environments);
        Assert.Equal(file == ".env", Check.AsksAboutFile);
    }

    [Fact]
    public async Task The_folders_env_is_kept_up_to_date_unless_it_is_to_be_removed()
    {
        var folder = Path.Combine(_on.Home, "shopfront");
        _on.Files.Facts = _ => new EnvFileFacts(WouldBeSaved: true, IsInHistory: false);
        await _on.Project.CheckAsync(_text, Path.Combine(folder, ".env"));
        Assert.True(Check.ShowsIgnore);
        Assert.True(Check.IgnoresFirst);

        await Check.ImportCommand.ExecuteAsync(null);

        var kept = Assert.Single(_on.Files.FoldersOf("shopfront"));
        Assert.True(kept.KeepsFile);
        Assert.Equal((folder, "dev"), (kept.Path, kept.Environment));

        await ReadFileAsync("LATER=x\nOTHER=y\n");
        Check.RemovesFile = true;
        Assert.False(Check.ShowsIgnore);
        await Check.ImportCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(_on.Files.FoldersOf("shopfront")).KeepsFile);
        Assert.Null(_on.Problem);
    }

    [Fact]
    public async Task A_file_changed_since_it_was_read_is_never_removed()
    {
        var file = await ReadFileAsync("LATER=x\n");
        Check.RemovesFile = true;
        await File.AppendAllTextAsync(file, "WRITTEN_SINCE=y\n", TestContext.Current.CancellationToken);

        await Check.ImportCommand.ExecuteAsync(null);

        Assert.Equal("x", _on.Saved("LATER", "dev"));
        Assert.Equal(Desktop.Resources.Strings.EnvChangedSoItStays, _on.Problem);
        Assert.Empty(_on.Files.FoldersOf("shopfront"));
    }

    [Theory]
    [InlineData("LINKED={PASSWORD}", 2)]
    [InlineData("LINKED=kp:///Logins/Mail#password", 2)]
    [InlineData("LINKED={CMD:/tool/}", 2)]
    [InlineData("LINKED=\"first\nsk-\u0001live\"", 3)]
    [InlineData("LINKED=sk-live # {CLIPBOARD}", 2)]
    public async Task A_line_whose_value_isnt_taken_says_why_and_keeps_its_file(string line, int last)
    {
        var file = await ReadFileAsync($"LATER=x\n{line}\n");

        Assert.Equal((2, last), Assert.Single(Check.LinesLeftOut));
        Assert.Null(Check.UnreadLabel);
        Assert.StartsWith("Line 2 is left out: LINKED holds ", Assert.Single(Check.Refusals), StringComparison.Ordinal);
        Assert.Equal(["LATER"], Check.Lines.Select(each => each.Name));
        Assert.True(Check.LeavesFile);
        Check.RemovesFile = true;
        await Check.ImportCommand.ExecuteAsync(null);

        Assert.True(File.Exists(file));
        Assert.Empty(_on.Files.FoldersOf("shopfront"));
        Assert.Equal("x", _on.Saved("LATER", "dev"));
        Assert.Null(_on.Table.Find("LINKED"));
    }

    [Fact]
    public async Task A_setting_with_a_percent_name_or_a_group_in_braces_is_taken_and_its_file_can_go()
    {
        await ReadFileAsync("DATA='%USERPROFILE%\\data'\nTEAM_URL=https://git.example/{GROUP}/repo\n");

        Assert.Empty(Check.LinesLeftOut);
        Assert.True(Check.OffersFileChoice);
        await Check.ImportCommand.ExecuteAsync(null);

        Assert.Equal((@"%USERPROFILE%\data", "https://git.example/{GROUP}/repo"), (_on.Saved("DATA", "dev"), _on.Saved("TEAM_URL", "dev")));
    }

    [Theory]
    [InlineData(false, "correct horse")]
    [InlineData(true, "correct horse #battery")]
    public async Task A_value_cut_at_a_hash_says_so_and_can_be_taken_whole(bool whole, string saved)
    {
        await _on.Project.CheckAsync("PASSPHRASE=correct horse #battery\nPLAIN=x#y\n", null);
        Assert.Equal([true, false], Check.Lines.Select(line => line.IsCut));
        Assert.Equal(Desktop.Resources.Strings.CutAtHash, Check.Lines[0].Cut!.Words);

        if (whole)
        {
            Check.Lines[0].Cut!.Switch.Execute(null);
            Assert.Equal(Desktop.Resources.Strings.TextAfterHashIsTaken, Check.Lines[0].Cut!.Words);
        }

        await Check.ImportCommand.ExecuteAsync(null);

        Assert.Equal(saved, _on.Saved("PASSPHRASE", "dev"));
        Assert.Equal("x#y", _on.Saved("PLAIN", "dev"));
    }

    [Fact]
    public async Task An_import_that_takes_a_login_out_of_a_protected_environment_says_what_agents_may_do()
    {
        using var on = new TableFixture(seed: ProtectStripe);
        await on.Project.CheckAsync("STRIPE_TOKEN=made-up-own\n", null);
        Assert.Null(on.Project.Import!.Loosening);

        on.Project.Import.Targets.Single(target => target.Environment == "prod").GetsValues = true;

        Assert.Contains("Stripe", on.Project.Import.Loosening, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_that_takes_a_login_out_of_a_protected_environment_says_what_agents_may_do()
    {
        using var on = new TableFixture(seed: ProtectStripe);
        on.Table.Clear(on.Cell("SESSION_SECRET", "prod"));
        Assert.Null(on.Table.Loosening);

        on.Table.Clear(on.Cell("STRIPE_TOKEN", "prod"));
        Assert.Equal(Desktop.Resources.UseText.AgentsMayNotAskFor(["Stripe"]), on.Table.Loosening);

        on.Table.Discard();
        Assert.Null(on.Table.Loosening);
    }

    private static void ProtectStripe(Vault vault)
    {
        vault.SetFields(ProjectTableSample.Stripe, [new FieldWrite("STRIPE_TOKEN", "made-up-stripe-token")]);
        Assert.True(vault.AddTag(ProjectTableSample.Stripe, "env:shopfront:prod"));
    }

    private async Task<string> ReadFileAsync(string text)
    {
        var folder = Path.Combine(_on.Home, "shopfront");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, ".env");
        await File.WriteAllTextAsync(file, text, TestContext.Current.CancellationToken);
        await _on.Project.CheckFileAsync(file);
        return file;
    }

    [Fact]
    public async Task Cancel_saves_nothing()
    {
        var written = _on.Written;
        await _on.Project.CheckAsync(_text, null);

        Check.CancelCommand.Execute(null);

        Assert.False(_on.Project.IsImporting);
        Assert.Equal(written, _on.Written);
    }
}
