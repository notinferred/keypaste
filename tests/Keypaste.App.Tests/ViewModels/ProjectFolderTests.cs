using System.Text;
using Keypaste.App.Clipboard;
using Keypaste.App.Session;
using Keypaste.App.Tests.Clipboard;
using Keypaste.App.ViewModels;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.ViewModels;

/// <summary>
/// A project's folder on this computer: chosen from the line under its title, saved with its stage and any command saved
/// before, and a plain <c>.env</c> found in it offered once, then moved into keypaste only when asked.
/// </summary>
public sealed class ProjectFolderTests : IDisposable
{
    private const string _folderValue = "folder-value-sentinel-0b7e";

    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _countdown = new(new FakeClipboard(), new ManualClock(AppClock.Start));
    private readonly FakeVaultFilePicker _picker = new();
    private readonly string _folder;

    public ProjectFolderTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", "dev-db");
            vault.Save();
        }

        _folder = Directory.CreateDirectory(Path.Combine(_fixture.Home, "acme-api")).FullName;
        _session = new AppVaultSession(new ManualClock(AppClock.Start), home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _countdown.Dispose();
        _fixture.Dispose();
    }

    private string MappingsPath => KeypasteHome.ProjectsPath(_fixture.Home);

    [Fact]
    public async Task Choose_folder_saves_the_folder_with_the_default_stage()
    {
        _picker.FolderPath = _folder;
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker);
        var folder = Open(screen).Folder;
        Assert.False(folder.IsMapped);

        await folder.ChooseFolderCommand.ExecuteAsync(null);

        Assert.Null(screen.Error);
        Assert.True(folder.IsMapped);
        Assert.Equal("dev", folder.StageLine);
        Assert.StartsWith(_folder + "\n", folder.FolderTip, StringComparison.Ordinal);
        Assert.True(ProjectMappings.TryLoad(MappingsPath, out var saved));
        var mapping = Assert.Single(saved);
        Assert.Equal((_folder, "dev", (string?)null), (mapping.Directory, mapping.Stage, mapping.Command));
    }

    /// <summary>A command saved by an earlier keypaste stays when the folder or stage changes, so its keypaste run still finds the project.</summary>
    [Fact]
    public void Changing_the_folder_or_stage_keeps_a_command_saved_before()
    {
        Assert.True(ProjectMappings.Save(MappingsPath, [new ProjectMapping(Path.GetFullPath(_fixture.Path_), "acme-api", _fixture.Home, "npm start")]));
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker);
        var project = Open(screen);
        Assert.EndsWith("-p dev acme-api -- npm start", project.Copy.RunCommand, StringComparison.Ordinal);

        project.Folder.SetUpCommand.Press();
        project.Folder.Directory = _folder;
        project.Folder.Stage = "prod";
        project.Folder.SaveCommand.Press();

        Assert.Null(screen.Error);
        Assert.True(ProjectMappings.TryLoad(MappingsPath, out var saved));
        var mapping = Assert.Single(saved);
        Assert.Equal((_folder, "prod", "npm start"), (mapping.Directory, mapping.Stage, mapping.Command));
    }

    [Fact]
    public void A_folder_that_is_not_there_or_a_stage_name_that_cannot_be_is_refused_and_nothing_is_saved()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker);
        var folder = Open(screen).Folder;

        folder.SetUpCommand.Press();
        folder.Directory = Path.Combine(_folder, "missing");
        folder.SaveCommand.Press();
        Assert.Contains("There is no folder at", screen.Error, StringComparison.Ordinal);
        Assert.True(folder.IsSettingUp);

        folder.Directory = _folder;
        folder.Stage = "Not A Stage";
        folder.SaveCommand.Press();
        Assert.NotNull(screen.Error);
        Assert.False(folder.IsMapped);
        Assert.False(File.Exists(MappingsPath));
    }

    [Fact]
    public void A_plain_dotenv_with_names_the_stage_lacks_is_offered_and_Not_now_hides_it()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), $"DATABASE_URL=dev-db\nFOLDER_KEY={_folderValue}\n");
        var folder = Mapped(out var screen).Folder;

        Assert.True(folder.OffersMove);
        Assert.Equal("Found a .env in this folder with 1 variable that isn't in dev yet.", folder.BannerText);
        Assert.DoesNotContain(_folderValue, folder.BannerText, StringComparison.Ordinal);

        folder.DismissCommand.Execute(null);
        Assert.False(folder.OffersMove);
        screen.Dispose();
    }

    [Theory]
    [InlineData("DATABASE_URL=dev-db\n")]
    [InlineData("FOLDER_KEY=kp://acme-api/dev/FOLDER_KEY\n")]
    public void A_dotenv_holding_only_the_stages_names_or_references_is_not_offered(string text)
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), text);
        using var screen = MappedScreen();

        Assert.False(screen.OpenProject!.Folder.OffersMove);
    }

    [Fact]
    public void Move_into_keypaste_shows_names_only_and_moves_the_values_the_references_and_the_file()
    {
        var dotenv = Path.Combine(_folder, ".env");
        File.WriteAllText(dotenv, $"FOLDER_KEY={_folderValue}\n");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        var git = new AnsweringGit(tracked: false, ignored: false);
        var project = Mapped(out var screen, git);
        var before = File.ReadAllBytes(_fixture.Path_);

        project.Folder.BeginMoveCommand.Execute(null);

        Assert.True(project.Folder.IsReviewingMove);
        Assert.Equal([new EnvPastePreviewRow("FOLDER_KEY", "new", string.Empty, false)], project.Folder.MoveRows);
        Assert.Contains(Resources.Strings.MoveIgnoresDotEnv, project.Folder.MoveNotes);
        Assert.Contains("git history", project.Folder.DeleteWarning, StringComparison.Ordinal);
        Assert.True(project.Folder.DeleteAfterward);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        Assert.DoesNotContain(project.Folder.MoveNotes, note => note.Contains(_folderValue, StringComparison.Ordinal));

        project.Folder.ConfirmMoveCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.Equal("Moved .env into keypaste and deleted it.", screen.Notice);
        Assert.Equal(_folderValue, _session.Unlocked!.ReadField(EnvStore.HomeEntry("acme-api", "dev"), "FOLDER_KEY"));
        Assert.False(File.Exists(dotenv));
        Assert.Contains("FOLDER_KEY=kp://acme-api/dev/FOLDER_KEY", File.ReadAllText(Path.Combine(_folder, EnvReferenceFile.FileName)), StringComparison.Ordinal);
        Assert.Contains("/.env", File.ReadAllText(Path.Combine(_folder, ".gitignore")), StringComparison.Ordinal);
        Assert.Contains("FOLDER_KEY", project.Variables.Select(row => row.Key));
        Assert.False(project.Folder.OffersMove);
        screen.Dispose();
    }

    [Fact]
    public void Unticking_Delete_keeps_the_dotenv_byte_for_byte()
    {
        var dotenv = Path.Combine(_folder, ".env");
        var written = Encoding.UTF8.GetBytes($"FOLDER_KEY={_folderValue}\n");
        File.WriteAllBytes(dotenv, written);
        var project = Mapped(out var screen);

        project.Folder.BeginMoveCommand.Execute(null);
        project.Folder.DeleteAfterward = false;
        project.Folder.ConfirmMoveCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.Equal("Moved .env into keypaste.", screen.Notice);
        Assert.Equal(written, File.ReadAllBytes(dotenv));
        screen.Dispose();
    }

    [Fact]
    public void A_dotenv_git_tracks_is_warned_about_before_it_moves()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), $"FOLDER_KEY={_folderValue}\n");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        var project = Mapped(out var screen, new AnsweringGit(tracked: true, ignored: true));

        project.Folder.BeginMoveCommand.Execute(null);

        Assert.Contains(Resources.Strings.DotEnvIsTrackedByGit, project.Folder.MoveNotes);
        Assert.Contains(Resources.Strings.ReferenceFileIsIgnoredByGit, project.Folder.MoveNotes);
        screen.Dispose();
    }

    [Fact]
    public void A_different_reference_file_already_there_refuses_the_move_and_writes_nothing()
    {
        var dotenv = Path.Combine(_folder, ".env");
        File.WriteAllText(dotenv, $"FOLDER_KEY={_folderValue}\n");
        var references = Path.Combine(_folder, EnvReferenceFile.FileName);
        File.WriteAllText(references, "OTHER=kp://other/dev/OTHER\n");
        var project = Mapped(out var screen);
        var before = File.ReadAllBytes(_fixture.Path_);

        project.Folder.BeginMoveCommand.Execute(null);

        Assert.True(project.Folder.HasMoveRefusal);
        Assert.False(project.Folder.ConfirmMoveCommand.CanExecute(null));
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        Assert.Equal("OTHER=kp://other/dev/OTHER\n", File.ReadAllText(references));
        Assert.True(File.Exists(dotenv));
        screen.Dispose();
    }

    private EnvSetsViewModel MappedScreen(IProcessRunner? git = null)
    {
        Assert.True(ProjectMappings.Save(MappingsPath, [new ProjectMapping(Path.GetFullPath(_fixture.Path_), "acme-api", _folder)]));
        var screen = new EnvSetsViewModel(_session, _countdown, _picker) { FolderGit = git };
        screen.OpenCommand.Press("acme-api");
        return screen;
    }

    private EnvProjectViewModel Mapped(out EnvSetsViewModel screen, IProcessRunner? git = null)
    {
        screen = MappedScreen(git);
        return screen.OpenProject!;
    }

    private static EnvProjectViewModel Open(EnvSetsViewModel screen)
    {
        screen.OpenCommand.Press("acme-api");
        return screen.OpenProject!;
    }

    /// <summary>git as a test answers it: whether it tracks <c>.env</c> and ignores <c>.env.keypaste</c>; nothing else is asked.</summary>
    private sealed class AnsweringGit(bool tracked, bool ignored) : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            var file = arguments[^1];
            var yes = arguments.Contains("ls-files") ? tracked && file == ".env"
                : arguments.Contains("check-ignore") && ignored && file == EnvReferenceFile.FileName;
            return new ProcessResult(true, yes ? 0 : 1, string.Empty, string.Empty);
        }
    }
}
