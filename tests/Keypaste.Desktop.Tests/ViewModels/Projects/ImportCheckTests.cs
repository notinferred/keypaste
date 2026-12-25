using Keypaste.Core;
using Keypaste.Desktop.Session;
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

        await _on.Project.CheckAsync("LATER=x\nOTHER=y\n", Path.Combine(folder, ".env"));
        Check.RemovesFile = true;
        Assert.False(Check.ShowsIgnore);
        await Check.ImportCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(_on.Files.FoldersOf("shopfront")).KeepsFile);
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
