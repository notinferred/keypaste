using System.Text;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Adding <c>.env</c> to a folder's <c>.gitignore</c> happens once, keeps what the file held and its line endings, and asks
/// git what is tracked and ignored, outside a work tree touching nothing.
/// </summary>
[Trait("Level", "Process")]
public sealed class GitIgnoreTests : IDisposable
{
    private readonly GitFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Outside_a_work_tree_nothing_is_written()
    {
        Assert.Equal(GitIgnoreOutcome.NotInWorkTree, GitIgnore.EnsureIgnored(_folder.Path_, ".env", GitFolder.Runner, out _));
        Assert.False(File.Exists(_folder.File_(".gitignore")));
        Assert.Equal(new GitFileState(null, false, false), GitIgnore.Inspect(_folder.File_(".env"), GitFolder.Runner));
    }

    [Fact]
    public void The_line_is_added_once_and_running_again_changes_nothing()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".gitignore"), "node_modules/\r\nbuild");

        Assert.Equal(GitIgnoreOutcome.Added, GitIgnore.EnsureIgnored(_folder.Path_, ".env", GitFolder.Runner, out var error));
        Assert.Empty(error);
        var once = File.ReadAllText(_folder.File_(".gitignore"));
        Assert.Equal("node_modules/\r\nbuild\r\n/.env\r\n", once);

        Assert.Equal(GitIgnoreOutcome.AlreadyIgnored, GitIgnore.EnsureIgnored(_folder.Path_, ".env", GitFolder.Runner, out _));
        Assert.Equal(once, File.ReadAllText(_folder.File_(".gitignore")));
        Assert.True(GitIgnore.Inspect(_folder.File_(".env"), GitFolder.Runner).Ignored);
    }

    [Fact]
    public void A_missing_gitignore_is_created()
    {
        _folder.Init();

        Assert.Equal(GitIgnoreOutcome.Added, GitIgnore.EnsureIgnored(_folder.Path_, ".env", GitFolder.Runner, out _));
        Assert.Equal("/.env\n", File.ReadAllText(_folder.File_(".gitignore")));
    }

    [Fact]
    public void A_rule_elsewhere_that_already_ignores_it_is_enough()
    {
        _folder.Init();
        var sub = Directory.CreateDirectory(_folder.File_("app")).FullName;
        File.WriteAllText(_folder.File_(".gitignore"), ".env*\n");

        Assert.Equal(GitIgnoreOutcome.AlreadyIgnored, GitIgnore.EnsureIgnored(sub, ".env", GitFolder.Runner, out _));
        Assert.False(File.Exists(Path.Combine(sub, ".gitignore")));
    }

    [Fact]
    public void A_negated_line_is_overridden_by_one_added_after_it()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".gitignore"), ".env\n!.env\n");

        Assert.Equal(GitIgnoreOutcome.Added, GitIgnore.EnsureIgnored(_folder.Path_, ".env", GitFolder.Runner, out _));
        Assert.True(GitIgnore.Inspect(_folder.File_(".env"), GitFolder.Runner).Ignored);
    }

    [Fact]
    public void Without_git_a_line_naming_the_file_counts_and_one_is_added_otherwise()
    {
        _folder.Init();
        var noGit = new MissingGit();
        File.WriteAllText(_folder.File_(".gitignore"), "/.env  \n");

        Assert.Equal(GitIgnoreOutcome.AlreadyIgnored, GitIgnore.EnsureIgnored(_folder.Path_, ".env", noGit, out _));
        Assert.Equal(new GitFileState(_folder.Path_, null, null), GitIgnore.Inspect(_folder.File_(".env"), noGit));

        File.WriteAllText(_folder.File_(".gitignore"), "dist\n");
        Assert.Equal(GitIgnoreOutcome.Added, GitIgnore.EnsureIgnored(_folder.Path_, ".env", noGit, out _));
        Assert.Equal("dist\n/.env\n", File.ReadAllText(_folder.File_(".gitignore")));
    }

    [Fact]
    public void A_tracked_file_is_reported_as_tracked()
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env"), "A=1\n");
        Assert.True(_folder.Git("add", ".env").Succeeded);

        var state = GitIgnore.Inspect(_folder.File_(".env"), GitFolder.Runner);

        Assert.True(state.Tracked);
        Assert.False(state.Ignored);
    }

    [Theory]
    [InlineData(".env.*")]
    [InlineData(".env.[ab]")]
    public void Tracking_another_file_that_matches_a_pattern_is_not_tracking_the_chosen_file(string name)
    {
        _folder.Init();
        File.WriteAllText(_folder.File_(".env.a"), "PORT=8000\n");
        Assert.True(_folder.Git("add", "-f", "--", ".env.a").Succeeded);
        var chosen = _folder.File_(name);

        Assert.False(GitIgnore.Inspect(chosen, GitFolder.Runner).Tracked);
        File.WriteAllText(_folder.File_(".gitignore"), ".env.*\n");
        Assert.True(GitIgnore.Inspect(chosen, GitFolder.Runner).Ignored);
    }

    [Fact]
    public void A_gitignore_that_cannot_be_written_fails_and_stays_as_it_was()
    {
        _folder.Init();
        Directory.CreateDirectory(_folder.File_(".gitignore"));

        Assert.Equal(GitIgnoreOutcome.Failed, GitIgnore.EnsureIgnored(_folder.Path_, ".env", GitFolder.Runner, out var error));
        Assert.NotEmpty(error);
        Assert.True(Directory.Exists(_folder.File_(".gitignore")));
    }

    /// <summary>A computer without git.</summary>
    internal sealed class MissingGit : Keypaste.Core.Processes.IProcessRunner
    {
        public Keypaste.Core.Processes.ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout) =>
            new(ToolFound: false, ExitCode: -1, string.Empty, string.Empty);
    }
}
