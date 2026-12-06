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
[Trait("Level", "Integration")]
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
        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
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
        Assert.EndsWith("--stage dev acme-api -- npm start", project.Copy.RunCommand, StringComparison.Ordinal);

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
        Assert.Equal([new EnvPastePreviewRow("FOLDER_KEY", "new", string.Empty, false) { Destination = "→ field on acme-api · dev", Spoken = "FOLDER_KEY, field on acme-api, stage dev" }], project.Folder.MoveRows);
        Assert.Contains(Resources.Strings.MoveIgnoresDotEnv, project.Folder.MoveNotes);
        Assert.Contains("git history", project.Folder.DeleteWarning, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        Assert.DoesNotContain(project.Folder.MoveNotes, note => note.Contains(_folderValue, StringComparison.Ordinal));

        project.Folder.ConfirmMoveCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.Equal("Imported .env and converted it to references in .env.keypaste.", screen.Notice);
        Assert.Equal(_folderValue, _session.Unlocked!.ReadField(EnvStore.HomeEntry("acme-api", "dev"), "FOLDER_KEY"));
        Assert.False(File.Exists(dotenv));
        var written = File.ReadAllBytes(Path.Combine(_folder, EnvReferenceFile.FileName));
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(written, out var sealedFile, out _));
        Assert.Equal(EnvSealCheck.Verified, sealedFile!.TryVerify(_session.Unlocked!, out var verified, out _));
        Assert.StartsWith("[acme-api id=", Encoding.UTF8.GetString(written), StringComparison.Ordinal);
        Assert.True(_session.FoldersOf(_session.Unlocked!)!.Allows(_folder, verified!.ProjectId));
        Assert.Contains("/.env", File.ReadAllText(Path.Combine(_folder, ".gitignore")), StringComparison.Ordinal);
        Assert.Contains("FOLDER_KEY", project.Variables.Select(row => row.Key));
        Assert.False(project.Folder.OffersMove);
        screen.Dispose();
    }

    [Fact]
    public void The_conversions_toast_offers_undo_which_previews_then_puts_the_folder_back()
    {
        var dotenv = Path.Combine(_folder, ".env");
        var original = Encoding.UTF8.GetBytes($"# kept as typed\r\nFOLDER_KEY={_folderValue}\r\nDATABASE_URL=dev-db\r\n");
        File.WriteAllBytes(dotenv, original);
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        Assert.True(ProjectMappings.Save(MappingsPath, [new ProjectMapping(Path.GetFullPath(_fixture.Path_), "acme-api", _folder)]));
        List<(string Message, ToastAction Offer)> offered = [];
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker) { FolderGit = new AnsweringGit(tracked: false, ignored: false), Offer = (message, offer) => offered.Add((message, offer)) };
        var project = Open(screen);

        project.Folder.BeginMoveCommand.Execute(null);
        project.Folder.ConfirmMoveCommand.Execute(null);

        var (message, undo) = Assert.Single(offered);
        Assert.Equal("Imported .env and converted it to references in .env.keypaste.", message);
        Assert.Equal(Resources.Strings.UndoImport, undo.Label);
        Assert.True(project.Folder.OffersUndo);
        Assert.False(File.Exists(dotenv));
        var vaultBefore = File.ReadAllBytes(_fixture.Path_);

        undo.Run();

        Assert.True(project.Folder.IsReviewingUndo);
        Assert.True(project.IsFormOpen);
        Assert.Equal("Undo importing .env", project.Folder.UndoTitle);
        Assert.Equal(
            ["Puts .env back exactly as it was.", Resources.Strings.UndoRemovesReferences, Resources.Strings.UndoRemovesGitIgnoreLine],
            project.Folder.UndoNotes);
        Assert.Equal("Also remove the variables it added to dev: FOLDER_KEY", project.Folder.UndoRemovable);
        Assert.False(project.Folder.RemovesVariables);
        Assert.Equal(vaultBefore, File.ReadAllBytes(_fixture.Path_));
        Assert.False(File.Exists(dotenv));

        project.Folder.RemovesVariables = true;
        project.Folder.ConfirmUndoCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.Equal("Undid importing .env.", screen.Notice);
        Assert.Equal(original, File.ReadAllBytes(dotenv));
        Assert.False(File.Exists(Path.Combine(_folder, EnvReferenceFile.FileName)));
        Assert.False(File.Exists(Path.Combine(_folder, ".gitignore")));
        Assert.Null(_session.Unlocked!.ReadField(EnvStore.HomeEntry("acme-api", "dev"), "FOLDER_KEY"));
        Assert.Equal("dev-db", _session.Unlocked!.ReadField(EnvStore.HomeEntry("acme-api", "dev"), "DATABASE_URL"));
        Assert.DoesNotContain("FOLDER_KEY", project.Variables.Select(row => row.Key));
        Assert.False(project.Folder.OffersUndo);
        Assert.False(project.Folder.IsReviewingUndo);
    }

    /// <summary>A reference file edited since the import stays, and the preview names it before anything is undone.</summary>
    [Fact]
    public void Undo_import_names_a_file_changed_since_and_leaves_it()
    {
        var dotenv = Path.Combine(_folder, ".env");
        File.WriteAllText(dotenv, $"FOLDER_KEY={_folderValue}\n");
        var project = Mapped(out var screen);
        project.Folder.BeginMoveCommand.Execute(null);
        project.Folder.ConfirmMoveCommand.Execute(null);
        var references = Path.Combine(_folder, EnvReferenceFile.FileName);
        File.AppendAllText(references, "# edited\n");
        var edited = File.ReadAllBytes(references);

        project.Folder.BeginUndoCommand.Execute(null);

        Assert.Contains(Resources.Strings.UndoReferencesChanged, project.Folder.UndoNotes);
        project.Folder.ConfirmUndoCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.True(File.Exists(dotenv));
        Assert.Equal(edited, File.ReadAllBytes(references));
        Assert.Equal(_folderValue, _session.Unlocked!.ReadField(EnvStore.HomeEntry("acme-api", "dev"), "FOLDER_KEY"));
        screen.Dispose();
    }

    [Fact]
    public void Import_and_keep_the_file_leaves_the_dotenv_byte_for_byte_and_writes_no_references()
    {
        var dotenv = Path.Combine(_folder, ".env");
        var written = Encoding.UTF8.GetBytes($"FOLDER_KEY={_folderValue}\n");
        File.WriteAllBytes(dotenv, written);
        var project = Mapped(out var screen);

        project.Folder.BeginMoveCommand.Execute(null);
        project.Folder.ImportKeepCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.Equal("Imported .env. The file is as it was.", screen.Notice);
        Assert.Equal(_folderValue, _session.Unlocked!.ReadField(EnvStore.HomeEntry("acme-api", "dev"), "FOLDER_KEY"));
        Assert.Equal(written, File.ReadAllBytes(dotenv));
        Assert.False(File.Exists(Path.Combine(_folder, EnvReferenceFile.FileName)));
        screen.Dispose();
    }

    /// <summary>Converting removes the old file only while it holds what was read: one edited since stays, and the screen says so.</summary>
    [Fact]
    public void Converting_keeps_a_dotenv_edited_since_it_was_read_and_says_so()
    {
        var dotenv = Path.Combine(_folder, ".env");
        File.WriteAllText(dotenv, $"FOLDER_KEY={_folderValue}\n");
        var project = Mapped(out var screen);

        project.Folder.BeginMoveCommand.Execute(null);
        File.AppendAllText(dotenv, "# edited\n");
        project.Folder.ConfirmMoveCommand.Execute(null);

        Assert.Contains("changed after keypaste read it", screen.Error, StringComparison.Ordinal);
        Assert.True(File.Exists(dotenv));
        screen.Dispose();
    }

    [Fact]
    public void A_dotenv_git_tracks_is_warned_about_before_it_moves_and_an_ignored_sealed_file_is_not()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), $"FOLDER_KEY={_folderValue}\n");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        var project = Mapped(out var screen, new AnsweringGit(tracked: true, ignored: true));

        project.Folder.BeginMoveCommand.Execute(null);

        Assert.Contains(Resources.Strings.DotEnvIsTrackedByGit, project.Folder.MoveNotes);
        // T-64: a sealed .env.keypaste works whether git tracks or ignores it, so ignoring it is no warning.
        Assert.DoesNotContain(project.Folder.MoveNotes, note => note.Contains("ignores .env.keypaste", StringComparison.Ordinal));
        screen.Dispose();
    }

    [Fact]
    public void A_different_reference_file_already_there_refuses_the_move_but_not_an_import_that_keeps_the_file()
    {
        var dotenv = Path.Combine(_folder, ".env");
        File.WriteAllText(dotenv, $"FOLDER_KEY={_folderValue}\n");
        var references = Path.Combine(_folder, EnvReferenceFile.FileName);
        File.WriteAllText(references, "OTHER=kp://other/dev/OTHER\n");
        var project = Mapped(out var screen);
        var before = File.ReadAllBytes(_fixture.Path_);

        project.Folder.BeginMoveCommand.Execute(null);

        Assert.False(project.Folder.HasMoveRefusal);
        Assert.Contains("keypaste never writes over it, so it can only be imported", project.Folder.MoveOnlyRefusal, StringComparison.Ordinal);
        Assert.False(project.Folder.ConfirmMoveCommand.CanExecute(null));
        Assert.True(project.Folder.ImportKeepCommand.CanExecute(null));
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        Assert.Equal("OTHER=kp://other/dev/OTHER\n", File.ReadAllText(references));
        Assert.True(File.Exists(dotenv));
        screen.Dispose();
    }

    /// <summary>Import .env… opens in the environment's folder, where a dialog that hides dot-files can still be pointed at the folder itself.</summary>
    [Fact]
    public async Task The_pickers_open_in_the_linked_folder_and_a_folder_offers_its_dotenv_files()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), $"FOLDER_KEY={_folderValue}\n");
        File.WriteAllText(Path.Combine(_folder, ".env.staging"), "STAGING_KEY=staging-value\n");
        var project = Mapped(out var screen);

        await project.Folder.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(_folder, _picker.StartedIn);

        _picker.DotEnvFolder = _folder;
        await project.Folder.ChooseFolderOfFileCommand.ExecuteAsync(null);

        Assert.Equal(_folder, _picker.StartedIn);
        Assert.True(project.Folder.IsReviewingMove);
        Assert.Equal([".env", ".env.staging"], project.Folder.ReviewFiles);
        Assert.Equal(".env", project.Folder.ReviewFileName);
        Assert.Equal("dev", project.Folder.ReviewStage);

        // Another file, whose name says its stage: the stage and the rows follow.
        project.Folder.ReviewFileName = ".env.staging";
        Assert.Equal("staging", project.Folder.ReviewStage);
        Assert.Equal(["STAGING_KEY"], project.Folder.MoveRows.Select(row => row.Key));
        screen.Dispose();
    }

    [Fact]
    public async Task A_folder_with_no_dotenv_says_so_and_reviews_nothing()
    {
        _picker.DotEnvFolder = _folder;
        var project = Mapped(out var screen);

        await project.Folder.ChooseFolderOfFileCommand.ExecuteAsync(null);

        Assert.False(project.Folder.IsReviewingMove);
        Assert.StartsWith("There is no .env in", screen.Error, StringComparison.Ordinal);
        screen.Dispose();
    }

    /// <summary>
    /// The review chooses the stage: one a file's name says, .env.production as prod only where prod is already in use, or a new
    /// stage typed as stage names are, made by the import; converting writes references to the stage chosen.
    /// </summary>
    [Fact]
    public void The_review_chooses_the_stage_and_converting_writes_references_to_it()
    {
        var production = Path.Combine(_folder, ".env.production");
        File.WriteAllText(production, "API_KEY=prod-value\n");
        var project = Mapped(out var screen);

        project.Folder.ReviewFile(production);
        Assert.Equal("production", project.Folder.ReviewStage);

        ProjectVariables.Set(_session.Unlocked!, "acme-api", "prod", "OTHER", "x");
        project.Reload();
        project.Folder.ReviewFile(production);
        Assert.Equal("prod", project.Folder.ReviewStage);
        Assert.Contains("prod", project.Folder.ReviewStages);

        project.Folder.ReviewStage = Resources.Strings.NewStageLabel;
        Assert.True(project.Folder.IsNamingStage);
        project.Folder.NewReviewStage = "Live EU";
        Assert.Equal("live-eu", project.Folder.NewReviewStage);
        Assert.Equal([new EnvPastePreviewRow("API_KEY", "new", string.Empty, false) { Destination = "→ field on acme-api · live-eu", Spoken = "API_KEY, field on acme-api, stage live-eu" }], project.Folder.MoveRows);

        project.Folder.ConfirmMoveCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.Equal("prod-value", _session.Unlocked!.ReadField(EnvStore.HomeEntry("acme-api", "live-eu"), "API_KEY"));
        Assert.Contains("live-eu", project.Profiles.Select(profile => profile.Name));
        var lines = File.ReadAllLines(Path.Combine(_folder, EnvReferenceFile.FileName));
        Assert.StartsWith("[acme-api id=", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("# keypaste-seal: 1 ", lines[^1], StringComparison.Ordinal);
        Assert.False(File.Exists(production));
        screen.Dispose();
    }

    /// <summary>
    /// Renaming a stage in place moves its tags and home, the folder's saved stage and, when asked, the folder's references,
    /// says when protection changes, and tells the approver so a terminal allowed the old stage asks again.
    /// </summary>
    [Fact]
    public void Renaming_a_stage_moves_the_folders_stage_and_references_and_ends_its_terminal_grants()
    {
        ProjectVariables.Set(_session.Unlocked!, "acme-api", "prod", "API_KEY", "prod-value");
        _session.Unlocked!.Save();
        Assert.True(ProjectMappings.Save(MappingsPath, [new ProjectMapping(Path.GetFullPath(_fixture.Path_), "acme-api", _folder) { Stage = "prod" }]));
        File.WriteAllText(Path.Combine(_folder, EnvReferenceFile.FileName), "API_KEY=kp://acme-api/prod/API_KEY\n");
        List<(string Project, string Stage)> ended = [];
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker) { StageRenamed = (project, stage) => ended.Add((project, stage)) };
        screen.OpenCommand.Press("acme-api");
        var project = screen.OpenProject!;
        var prod = project.Columns.Single(column => column.Name == "prod");
        Assert.False(project.Columns.Single(column => column.Name == "dev").CanRename);

        prod.Rename!.Execute(null);
        Assert.True(project.Columns.Single(column => column.Name == "prod").IsRenaming);
        project.StageRenameTo = "Q A";
        Assert.Equal("q-a", project.StageRenameTo);
        Assert.Contains("q-a is not a protected name: prod's values stop being asked about every time.", project.StageRenameLines);
        Assert.Equal("Update the reference in " + ProjectFolderViewModel.ShownPath(Path.Combine(_folder, EnvReferenceFile.FileName)), project.StageReferenceUpdate);
        project.StageRenameTo = "dev";
        Assert.Equal("dev is already a stage of acme-api.", project.StageRenameProblem);
        Assert.False(project.ConfirmRenameStageCommand.CanExecute(null));
        project.StageRenameTo = "q-a";

        project.ConfirmRenameStageCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.Equal("q-a", project.SelectedProfile);
        Assert.Equal(["dev", "q-a"], project.Columns.Select(column => column.Name));
        Assert.Equal("q-a", project.Folder.StageLine);
        Assert.True(ProjectMappings.TryLoad(MappingsPath, out var saved));
        Assert.Equal("q-a", Assert.Single(saved).Stage);
        Assert.Equal("API_KEY=kp://acme-api/q-a/API_KEY\n", File.ReadAllText(Path.Combine(_folder, EnvReferenceFile.FileName)));
        Assert.Equal([("acme-api", "prod")], ended);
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
