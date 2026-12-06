using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Which <c>.env.keypaste</c> a run or the hook uses (T-31): the nearest at or above the folder, stopping at the repository's root
/// or the home folder, never a parent's once a nearer one exists, a link only to a file inside its own folder, only a regular file,
/// and on macOS and Linux never another user's file.
/// </summary>
[Trait("Level", "Integration")]
public sealed class EnvFileDiscoveryTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-discovery-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void The_file_in_the_folder_itself_is_found()
    {
        var repo = Folder("repo");
        Write(repo);

        var found = EnvFileDiscovery.Find(repo, _home);

        Assert.Equal(repo, found!.Folder);
        Assert.Equal(Path.Combine(repo, ".env.keypaste"), found.Path);
    }

    [Fact]
    public void A_subfolder_uses_the_nearest_file_above_it()
    {
        var repo = Folder("repo");
        Write(repo);
        var deep = Folder("repo", "src", "lib");

        Assert.Equal(repo, EnvFileDiscovery.Find(deep, _home)!.Folder);
    }

    [Fact]
    public void A_subprojects_file_overrides_the_repositorys()
    {
        var repo = Folder("repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Write(repo);
        var service = Folder("repo", "services", "api");
        Write(service);

        Assert.Equal(service, EnvFileDiscovery.Find(Folder("repo", "services", "api", "src"), _home)!.Folder);
        Assert.Equal(repo, EnvFileDiscovery.Find(Folder("repo", "services"), _home)!.Folder);
    }

    [Fact]
    public void The_search_stops_at_the_repository_root_even_when_a_parent_has_a_file()
    {
        var outer = Folder("outer");
        Write(outer);
        var repo = Folder("outer", "repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));

        Assert.Null(EnvFileDiscovery.Find(Folder("outer", "repo", "src"), _home));
    }

    [Fact]
    public void A_git_file_marks_a_worktrees_root_too()
    {
        var outer = Folder("outer");
        Write(outer);
        var worktree = Folder("outer", "wt");
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: ../.git/worktrees/wt\n");

        Assert.Null(EnvFileDiscovery.Find(worktree, _home));
    }

    [Fact]
    public void The_search_stops_at_the_home_folder()
    {
        var home = Folder("home");
        Write(_home);

        Assert.Null(EnvFileDiscovery.Find(Folder("home", "code"), home));
        Assert.Equal(_home, EnvFileDiscovery.Find(Folder("home", "code"), _home)!.Folder);
    }

    [Fact]
    public void A_link_to_a_file_inside_its_folder_is_read()
    {
        var repo = Folder("repo");
        Directory.CreateDirectory(Path.Combine(repo, "config"));
        File.WriteAllText(Path.Combine(repo, "config", "env.keypaste"), "[myapp id=p4qz9kab]\n");
        LinkOrSkip(Path.Combine(repo, ".env.keypaste"), Path.Combine("config", "env.keypaste"));

        var found = EnvFileDiscovery.Find(repo, _home)!;

        Assert.True(EnvFileDiscovery.TryRead(found, out var bytes, out var problem), problem);
        Assert.Equal("[myapp id=p4qz9kab]\n", System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void A_link_to_a_file_outside_its_folder_is_refused_and_no_parent_file_is_used_instead()
    {
        var parent = Folder("parent");
        Write(parent);
        var elsewhere = Folder("elsewhere");
        Write(elsewhere);
        var repo = Folder("parent", "repo");
        LinkOrSkip(Path.Combine(repo, ".env.keypaste"), Path.Combine(elsewhere, ".env.keypaste"));

        var found = EnvFileDiscovery.Find(repo, _home)!;

        Assert.Equal(repo, found.Folder);
        Assert.False(EnvFileDiscovery.TryRead(found, out var bytes, out var problem));
        Assert.Null(bytes);
        Assert.Contains("outside its folder", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dangling_link_is_found_and_refused_rather_than_skipped()
    {
        var parent = Folder("parent");
        Write(parent);
        var repo = Folder("parent", "repo");
        LinkOrSkip(Path.Combine(repo, ".env.keypaste"), "missing.keypaste");

        var found = EnvFileDiscovery.Find(repo, _home)!;

        Assert.Equal(repo, found.Folder);
        Assert.False(EnvFileDiscovery.TryRead(found, out _, out _));
    }

    [Fact]
    public async Task A_fifo_named_like_the_file_is_refused_without_waiting_for_a_writer()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no FIFO in its file system");
        var repo = Folder("repo");
        var fifo = Path.Combine(repo, ".env.keypaste");

        using (var made = System.Diagnostics.Process.Start("mkfifo", [fifo]))
        {
            await made.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, made.ExitCode);
        }

        var found = EnvFileDiscovery.Find(repo, _home)!;
        var (read, problem) = await Task.Run(() => (EnvFileDiscovery.TryRead(found, out _, out var why), why), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.False(read);
        Assert.Contains("is not a regular file", problem, StringComparison.Ordinal);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Ownership_is_read_from_the_system_so_another_users_file_is_passed_over()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "ownership is checked on macOS and Linux only");
        var repo = Folder("repo");
        Write(repo);

        Assert.Equal(Internal.FileOwner.ThisUser, Internal.UnixFileFacts.OwnerOf(Path.Combine(repo, ".env.keypaste")));
        Assert.Equal(Internal.FileOwner.Unknown, Internal.UnixFileFacts.OwnerOf(Path.Combine(repo, "missing")));
        Assert.SkipWhen(Internal.UnixFileFacts.CurrentUser == 0, "the test runs as root, which owns /etc/hosts");
        Assert.Equal(Internal.FileOwner.AnotherUser, Internal.UnixFileFacts.OwnerOf("/etc/hosts"));
    }

    [Fact]
    public void Another_users_file_is_passed_over_for_the_next_one_up()
    {
        var parent = Folder("parent");
        Write(parent);
        var repo = Folder("parent", "repo");
        Write(repo);
        var mine = Path.Combine(parent, ".env.keypaste");

        var found = EnvFileDiscovery.Find(repo, _home, path => path == mine ? Internal.FileOwner.ThisUser : Internal.FileOwner.AnotherUser);

        Assert.Equal(parent, found?.Folder);
    }

    [Fact]
    public void A_file_whose_owner_cannot_be_told_is_found_and_refused_rather_than_passed_over()
    {
        var parent = Folder("parent");
        Write(parent);
        var repo = Folder("parent", "repo");
        Write(repo);

        var found = EnvFileDiscovery.Find(repo, _home, _ => Internal.FileOwner.Unknown);

        Assert.Equal(repo, found?.Folder);
        Assert.False(EnvFileDiscovery.TryRead(found!, _ => Internal.FileOwner.Unknown, out var bytes, out var problem));
        Assert.Null(bytes);
        Assert.Contains("could not tell who owns it", problem, StringComparison.Ordinal);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void The_bytes_read_are_those_of_the_file_that_was_checked_even_when_another_file_replaces_its_name()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the descriptor's check is on macOS and Linux");
        var repo = Folder("repo");
        Write(repo);
        var path = Path.Combine(repo, ".env.keypaste");
        var planted = Path.Combine(repo, "planted");
        File.WriteAllText(planted, "[other id=zzzzzzzz]\n");

        FileStream? stream = null;

        try
        {
            Assert.True(Internal.UnixFileFacts.TryOpenRegular(path, out stream, out _, out var problem), problem);
            File.Move(planted, path, overwrite: true);

            Assert.True(DotEnvFile.TryReadWithin(stream, out var bytes));
            Assert.Equal("[myapp id=p4qz9kab]\n", System.Text.Encoding.UTF8.GetString(bytes));
        }
        finally
        {
            stream?.Dispose();
        }
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void A_link_put_in_place_of_the_checked_file_is_not_opened()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the descriptor's check is on macOS and Linux");
        var repo = Folder("repo");
        Write(repo);
        var path = Path.Combine(repo, "config.keypaste");
        LinkOrSkip(path, ".env.keypaste");

        Assert.False(Internal.UnixFileFacts.TryOpenRegular(path, out _, out var missing, out var problem));
        Assert.False(missing);
        Assert.Contains("became a link", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void On_windows_a_folder_under_neither_the_home_folder_nor_a_repository_is_searched_alone()
    {
        var outside = Folder("outside");
        Write(outside);
        var work = Folder("outside", "work");

        Assert.Null(EnvFileDiscovery.Find(work, Folder("home"), ownerOf: null));
        Assert.Equal(outside, EnvFileDiscovery.Find(outside, Folder("home"), ownerOf: null)?.Folder);
        Assert.Equal(outside, EnvFileDiscovery.Find(work, _home, ownerOf: null)?.Folder);
    }

    private string Folder(params string[] parts)
    {
        var folder = Path.Combine([_home, .. parts]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void Write(string folder) => File.WriteAllText(Path.Combine(folder, ".env.keypaste"), "[myapp id=p4qz9kab]\n");

    private static void LinkOrSkip(string path, string target)
    {
        try
        {
            File.CreateSymbolicLink(path, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"this system does not let the test make a symbolic link: {ex.Message}");
        }
    }
}
