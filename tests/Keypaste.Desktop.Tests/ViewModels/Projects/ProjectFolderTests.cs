using System.Text;
using Keypaste.Core;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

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

        _folder = PathIdentity.Canonical(Directory.CreateDirectory(Path.Combine(_fixture.Home, "acme-api")).FullName);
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

    /// <summary>A project's folder is the first one this computer allowed through its sealed file; nothing writes projects.json.</summary>
    [Fact]
    public void The_projects_folder_is_the_first_one_this_computer_allowed_and_nothing_writes_projects_json()
    {
        using (var before = new EnvSetsViewModel(_session, _countdown, _picker))
        {
            var unlinked = Open(before);
            Assert.Null(unlinked.Folder.Folder);
            Assert.Null(unlinked.Folder.ReferencePath);
        }

        using var screen = MappedScreen();
        var folder = screen.OpenProject!.Folder;

        Assert.Equal(_folder, folder.Folder);
        Assert.Equal(Path.Combine(_folder, EnvReferenceFile.FileName), folder.ReferencePath);
        Assert.False(File.Exists(Path.Combine(_fixture.Home, "projects.json")));
    }

    [Fact]
    public void A_plain_dotenv_with_names_the_stage_lacks_is_offered_and_Not_now_hides_it()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), $"DATABASE_URL=dev-db\nFOLDER_KEY={_folderValue}\n");
        var folder = Mapped(out var screen).Folder;

        Assert.True(folder.OffersMove);
        Assert.Equal("Found a .env in this folder with 1 variable that isn't in dev yet.", folder.BannerText);
        Assert.DoesNotContain(_folderValue, folder.BannerText, StringComparison.Ordinal);

        folder.DismissCommand.Press();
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
        var row = Assert.Single(project.Folder.MoveRows);
        Assert.Equal(("FOLDER_KEY", "new", "FOLDER_KEY, field on acme-api, stage dev", FieldType.Secret, true), (row.Key, row.Status, row.Spoken, row.Type, row.TypeGuessed));
        Assert.Contains(Resources.Strings.MoveWritesReferences, project.Folder.MoveNotes);
        Assert.Contains(Resources.UseText.MoveIgnoresFile(".env"), project.Folder.MoveNotes);
        Assert.Contains("git history", project.Folder.DeleteWarning, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        Assert.DoesNotContain(project.Folder.MoveNotes, note => note.Contains(_folderValue, StringComparison.Ordinal));

        project.Folder.ConfirmMoveCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("Imported .env and converted it to references in .env.keypaste.", screen.Notice);
        Assert.Equal(_folderValue, _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "FOLDER_KEY"), "FOLDER_KEY"));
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
        AllowFolder();
        List<(string Message, ToastAction Offer)> offered = [];
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker, connections: new() { FolderGit = new AnsweringGit(tracked: false, ignored: false), Offer = (message, offer) => offered.Add((message, offer)) });
        var project = Open(screen);

        project.Folder.BeginMoveCommand.Execute(null);
        project.Folder.ConfirmMoveCommand.Press();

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
        project.Folder.ConfirmUndoCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("Undid importing .env.", screen.Notice);
        Assert.Equal(original, File.ReadAllBytes(dotenv));
        Assert.False(File.Exists(Path.Combine(_folder, EnvReferenceFile.FileName)));
        Assert.False(File.Exists(Path.Combine(_folder, ".gitignore")));
        Assert.Null(_session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "FOLDER_KEY"), "FOLDER_KEY"));
        Assert.Equal("dev-db", _session.Unlocked!.ReadField(ProjectVariables.Home("acme-api"), "DATABASE_URL"));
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
        project.Folder.ConfirmMoveCommand.Press();
        var references = Path.Combine(_folder, EnvReferenceFile.FileName);
        File.AppendAllText(references, "# edited\n");
        var edited = File.ReadAllBytes(references);

        project.Folder.BeginUndoCommand.Execute(null);

        Assert.Contains(Resources.Strings.UndoReferencesChanged, project.Folder.UndoNotes);
        project.Folder.ConfirmUndoCommand.Press();

        Assert.Null(screen.Error);
        Assert.True(File.Exists(dotenv));
        Assert.Equal(edited, File.ReadAllBytes(references));
        Assert.Equal(_folderValue, _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "FOLDER_KEY"), "FOLDER_KEY"));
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
        project.Folder.ImportKeepCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("Imported .env. The file is as it was.", screen.Notice);
        Assert.Equal(_folderValue, _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "FOLDER_KEY"), "FOLDER_KEY"));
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
        project.Folder.ConfirmMoveCommand.Press();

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

        Assert.Equal(Resources.UseText.GitTracksFile(".env"), project.Folder.GitWarning);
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
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        var project = Mapped(out var screen, new AnsweringGit(tracked: true, ignored: false));
        var before = File.ReadAllBytes(_fixture.Path_);

        project.Folder.BeginMoveCommand.Execute(null);

        Assert.False(project.Folder.HasMoveRefusal);
        Assert.Contains("keypaste never writes over it, so it can only be imported", project.Folder.MoveOnlyRefusal, StringComparison.Ordinal);
        Assert.DoesNotContain(Resources.Strings.MoveKeepsReferences, project.Folder.MoveNotes);
        Assert.DoesNotContain(Resources.UseText.MoveIgnoresFile(".env"), project.Folder.MoveNotes);
        Assert.Equal(Resources.UseText.GitTracksFile(".env"), project.Folder.GitWarning);
        Assert.False(project.Folder.ConfirmMoveCommand.CanExecute(null));
        Assert.True(project.Folder.ImportKeepCommand.CanExecute(null));
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        Assert.Equal("OTHER=kp://other/dev/OTHER\n", File.ReadAllText(references));
        Assert.True(File.Exists(dotenv));
        project.Folder.ImportKeepCommand.Press();
        Assert.Null(screen.Error);
        Assert.Equal(_folderValue, _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "FOLDER_KEY"), "FOLDER_KEY"));
        Assert.Equal("OTHER=kp://other/dev/OTHER\n", File.ReadAllText(references));
        Assert.Equal($"FOLDER_KEY={_folderValue}\n", File.ReadAllText(dotenv));
        screen.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void The_git_notes_name_the_selected_source_and_distinguish_tracking_from_history(bool? tracked)
    {
        const string selected = ".env.local";
        var file = Path.Combine(_folder, selected);
        File.WriteAllText(file, "SELECTED_PORT=8001\n");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        using var screen = MappedScreen(new AnsweringGit(tracked, ignored: false, source: selected));
        var review = screen.OpenProject!.Folder;

        review.ReviewFile(file);

        Assert.Contains($"If {selected} was committed", review.DeleteWarning, StringComparison.Ordinal);
        Assert.Contains("git history", review.DeleteWarning, StringComparison.Ordinal);
        Assert.Contains(_folder, review.DeleteWarning, StringComparison.Ordinal);
        Assert.Contains("rotate", review.DeleteWarning, StringComparison.Ordinal);
        var ignore = Assert.Single(review.MoveNotes, note => note.Contains(".gitignore", StringComparison.Ordinal));
        Assert.Contains(selected, ignore, StringComparison.Ordinal);
        Assert.Contains("if needed", ignore, StringComparison.Ordinal);
        Assert.Equal([ignore, Resources.Strings.MoveWritesReferences], review.MoveNotes);
        var warning = review.GitWarning;
        if (tracked == false)
        {
            Assert.Empty(warning);
            return;
        }

        Assert.Contains(selected, warning, StringComparison.Ordinal);
        if (tracked == true)
        {
            Assert.Contains("may be in the repository", warning, StringComparison.Ordinal);
            Assert.Contains("rotate", warning, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("couldn’t check", warning, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_conversion_tooltip_shows_the_chosen_file_and_its_repository_without_direction_changes()
    {
        var repository = Directory.CreateDirectory(Path.Combine(_folder, "repo\u202esitory")).FullName;
        Directory.CreateDirectory(Path.Combine(repository, ".git"));
        const string selected = ".env\u202e.local";
        var file = Path.Combine(repository, selected);
        var other = Path.Combine(_folder, ".env");
        File.WriteAllText(file, $"TOKEN={_folderValue}\n");
        File.WriteAllText(other, "PORT=8001\n");
        using var screen = MappedScreen(new AnsweringGit(tracked: false, ignored: false));
        var review = screen.OpenProject!.Folder;
        review.ReviewFile(file);

        Assert.DoesNotContain("\u202e", review.DeleteWarning, StringComparison.Ordinal);
        Assert.DoesNotContain(_folderValue, review.DeleteWarning, StringComparison.Ordinal);
        Assert.Contains(DisplayTextSanitizer.SanitizeLine(repository), review.DeleteWarning, StringComparison.Ordinal);
        Assert.Contains(DisplayTextSanitizer.SanitizeLine(selected), review.DeleteWarning, StringComparison.Ordinal);

        review.ReviewFile(other);
        Assert.Contains(".env", review.DeleteWarning, StringComparison.Ordinal);
        Assert.Contains("rotate", review.DeleteWarning, StringComparison.Ordinal);
        Assert.DoesNotContain("git history", review.DeleteWarning, StringComparison.Ordinal);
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

        _picker.DotEnvPath = Path.Combine(_folder, ".env");
        await project.Folder.ChooseFileCommand.ExecuteAsync(null);
        Assert.Contains(Resources.Strings.MoveWritesReferences, project.Folder.MoveNotes);
        project.Folder.CancelMoveCommand.Press();

        _picker.DotEnvPath = _folder;
        await project.Folder.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal([".env", ".env.staging"], project.Folder.ReviewFiles);
        Assert.Contains(Resources.Strings.MoveWritesReferences, project.Folder.MoveNotes);
        project.Folder.CancelMoveCommand.Press();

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
        Assert.Contains(Resources.Strings.MoveWritesReferences, project.Folder.MoveNotes);
        screen.Dispose();
    }

    [Fact]
    public void The_banner_reviews_dev_while_choosing_the_file_starts_in_the_open_stage()
    {
        var source = Path.Combine(_folder, ".env");
        File.WriteAllText(source, "SERVICE_PORT=8001\n");
        ProjectVariables.Set(_session.Unlocked!, "acme-api", "qa", "SERVICE_PORT", "8000");
        using var screen = MappedScreen();
        var project = screen.OpenProject!;
        project.SelectedProfile = "qa";

        Assert.True(project.Folder.OffersMove);
        Assert.Contains("dev", project.Folder.BannerText, StringComparison.Ordinal);
        project.Folder.BeginMoveCommand.Press();
        Assert.Equal("dev", project.Folder.ReviewStage);
        project.Folder.CancelMoveCommand.Press();

        project.Folder.ReviewFile(source);
        Assert.Equal("qa", project.Folder.ReviewStage);
        Assert.Equal("qa", project.SelectedProfile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Choosing_another_file_for_the_same_stage_uses_only_the_selected_file(bool convert)
    {
        var first = Path.Combine(_folder, ".env");
        var chosen = Path.Combine(_folder, ".env.local");
        File.WriteAllText(first, "ORIGINAL_PORT=8000\n");
        File.WriteAllText(chosen, "SELECTED_PORT=8001\n");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        using var screen = MappedScreen(new AnsweringGit(tracked: false, ignored: false));
        var review = screen.OpenProject!.Folder;
        review.ReviewFolder(_folder, FolderEnvScan.Candidates(_folder));
        Assert.Equal(".env", review.ReviewFileName);
        Assert.Equal("dev", review.ReviewStage);
        Assert.Equal("ORIGINAL_PORT", Assert.Single(review.MoveRows).Key);

        review.ReviewFileName = ".env.local";
        Assert.Equal(".env.local", review.ReviewFileName);
        Assert.Equal(Resources.UseText.ImportFile(".env.local"), review.ReviewTitle);
        Assert.Equal("dev", review.ReviewStage);
        Assert.Equal("SELECTED_PORT", Assert.Single(review.MoveRows).Key);
        (convert ? review.ConfirmMoveCommand : review.ImportKeepCommand).Press();

        Assert.Null(screen.Error);
        Assert.Equal("ORIGINAL_PORT=8000\n", File.ReadAllText(first));
        Assert.Equal(!convert, File.Exists(chosen));
        Assert.Equal(convert, File.Exists(Path.Combine(_folder, EnvReferenceFile.FileName)));
        var ignore = Path.Combine(_folder, ".gitignore");
        if (convert)
        {
            Assert.Equal("/.env.local\n", File.ReadAllText(ignore));
        }
        else
        {
            Assert.False(File.Exists(ignore));
            Assert.Equal("SELECTED_PORT=8001\n", File.ReadAllText(chosen));
        }

        var variables = EnvResolution.List(_session.Unlocked!, "acme-api", "dev").Variables;
        Assert.DoesNotContain(variables, variable => variable.Key == "ORIGINAL_PORT");
        Assert.Contains(variables, variable => variable.Key == "SELECTED_PORT");
    }

    [Fact]
    public async Task Only_a_file_and_stage_offered_in_the_review_can_be_imported()
    {
        var source = Path.Combine(_folder, ".env");
        var second = Path.Combine(_folder, ".env.qa");
        File.WriteAllText(source, "ORIGINAL_PORT=8000\n");
        File.WriteAllText(second, "QA_PORT=8001\n");
        using var screen = MappedScreen();
        var before = File.ReadAllBytes(_fixture.Path_);
        var review = screen.OpenProject!.Folder;
        review.ReviewFolder(_folder, [source, second]);

        review.ReviewFileName = ".env.missing";
        await AssertUnavailable(Resources.Strings.ChooseReviewFile);
        review.ReviewFileName = ".env.qa";
        Assert.Equal("qa", review.ReviewStage);
        review.ReviewStage = "prod";
        await AssertUnavailable(Resources.Strings.ChooseReviewStage);
        review.ReviewStage = Resources.Strings.NewStageLabel;
        review.NewReviewStage = "qa";
        Assert.True(review.CanConvert);
        review.NewReviewStage = new string('q', EnvProfileNames.MaximumLength + 1);
        Assert.Equal(Resources.UseText.ReviewStageRule, review.NewReviewStageProblem);
        await AssertUnavailable(string.Empty);
        review.ReviewStage = "qa";
        Assert.Equal("QA_PORT", Assert.Single(review.MoveRows).Key);
        Assert.True(review.CanConvert);
        Assert.True(review.ImportKeepCommand.CanExecute(null));

        async Task AssertUnavailable(string problem)
        {
            Assert.Equal(problem, review.MoveRefusal);
            Assert.False(review.ImportKeepCommand.CanExecute(null));
            Assert.False(review.ConfirmMoveCommand.CanExecute(null));
            Assert.Empty(review.MoveRows);
            await review.ImportKeepCommand.ExecuteAsync(null);
            await review.ConfirmMoveCommand.ExecuteAsync(null);
            Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
            Assert.Equal("ORIGINAL_PORT=8000\n", File.ReadAllText(source));
            Assert.Equal("QA_PORT=8001\n", File.ReadAllText(second));
            Assert.False(File.Exists(Path.Combine(_folder, EnvReferenceFile.FileName)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Finishing_an_import_keeps_the_newer_review_and_names_the_file_and_stage_that_were_saved(bool convert)
    {
        var source = Path.Combine(_folder, ".env");
        var second = Path.Combine(_folder, ".env.qa");
        File.WriteAllText(source, "ORIGINAL_PORT=8000\n");
        File.WriteAllText(second, "QA_PORT=8001\n");
        using var screen = MappedScreen();
        var review = screen.OpenProject!.Folder;
        review.ReviewFolder(_folder, [source, second]);
        _session.WritingChanged += OnWriting;

        await (convert ? review.ConfirmMoveCommand : review.ImportKeepCommand).ExecuteAsync(null);

        Assert.Null(screen.Error);
        Assert.Equal(Resources.UseText.ImportedIntoStage(".env", "dev"), screen.Notice);
        Assert.Equal(!convert, File.Exists(source));
        Assert.Equal("QA_PORT=8001\n", File.ReadAllText(second));
        Assert.Contains(EnvResolution.List(_session.Unlocked!, "acme-api", "dev").Variables, variable => variable.Key == "ORIGINAL_PORT");
        Assert.True(review.IsReviewingMove);
        Assert.Equal(".env.qa", review.ReviewFileName);
        Assert.Equal("qa", review.ReviewStage);
        Assert.Equal("QA_PORT", Assert.Single(review.MoveRows).Key);
        Assert.True(review.ImportKeepCommand.CanExecute(null));

        void OnWriting(object? sender, EventArgs args)
        {
            if (!_session.IsWriting)
            {
                _session.WritingChanged -= OnWriting;
                review.ReviewFileName = ".env.qa";
            }
        }
    }

    [Fact]
    public async Task A_new_stage_waits_for_a_valid_name_and_clearing_it_withdraws_the_previous_plan()
    {
        var source = Path.Combine(_folder, ".env");
        File.WriteAllText(source, "SELECTED_PORT=8001\n");
        using var screen = MappedScreen();
        var before = File.ReadAllBytes(_fixture.Path_);
        var review = screen.OpenProject!.Folder;
        review.ReviewFile(source);
        review.ReviewStage = Resources.Strings.NewStageLabel;
        AssertNoPlan();

        review.NewReviewStage = "qa";
        Assert.False(review.HasNewReviewStageProblem);
        Assert.True(review.ConfirmMoveCommand.CanExecute(null));
        Assert.True(review.ImportKeepCommand.CanExecute(null));
        review.NewReviewStage = string.Empty;
        AssertNoPlan();
        review.NewReviewStage = "qa";
        review.NewReviewStage = "?!";
        AssertNoPlan(invalid: true);

        // A stale invocation of either action has no plan to apply, even if the caller skips CanExecute.
        await review.ImportKeepCommand.ExecuteAsync(null);
        await review.ConfirmMoveCommand.ExecuteAsync(null);
        AssertNoPlan(invalid: true);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        Assert.Equal("SELECTED_PORT=8001\n", File.ReadAllText(source));
        Assert.False(File.Exists(Path.Combine(_folder, EnvReferenceFile.FileName)));

        review.ReviewStage = "dev";
        Assert.False(review.HasNewReviewStageProblem);
        Assert.True(review.ConfirmMoveCommand.CanExecute(null));
        Assert.True(review.ImportKeepCommand.CanExecute(null));
        Assert.Equal("SELECTED_PORT", Assert.Single(review.MoveRows).Key);

        void AssertNoPlan(bool invalid = false)
        {
            Assert.True(review.IsReviewingMove);
            Assert.Equal(invalid ? Resources.UseText.ReviewStageRule : null, review.NewReviewStageProblem);
            Assert.False(review.HasMoveRefusal);
            Assert.False(review.ConfirmMoveCommand.CanExecute(null));
            Assert.False(review.ImportKeepCommand.CanExecute(null));
            Assert.False(review.CanConvert);
            Assert.Empty(review.MoveRows);
            Assert.Empty(review.MoveNotes);
        }
    }

    /// <summary>
    /// A line left out is saved nowhere and stays only in the file, so the file can be imported and kept but not converted, which deletes it; the type
    /// chosen is the one saved, and with every change left out there is nothing to import.
    /// </summary>
    [Fact]
    public void A_line_left_out_keeps_the_file_and_a_type_chosen_is_the_one_saved()
    {
        var dotenv = Path.Combine(_folder, ".env");
        var text = $"FOLDER_KEY={_folderValue}\nPORT=8001\n";
        File.WriteAllText(dotenv, text);
        var project = Mapped(out var screen);
        var review = project.Folder;
        var before = File.ReadAllBytes(_fixture.Path_);
        review.BeginMoveCommand.Execute(null);
        var line = review.MoveLines[1];

        review.MoveRows[0].Toggle!.Execute(null);

        Assert.Equal([("FOLDER_KEY", false), ("PORT", true)], review.MoveRows.Select(row => (row.Key, row.IsTicked)));
        Assert.Same(line, review.MoveLines[1]);
        Assert.Contains("holds lines you left out, so it can only be imported and kept.", review.MoveOnlyRefusal, StringComparison.Ordinal);
        Assert.False(review.HasMoveRefusal);
        Assert.False(review.CanConvert);
        Assert.DoesNotContain(Resources.Strings.MoveWritesReferences, review.MoveNotes);
        Assert.False(review.ConfirmMoveCommand.CanExecute(null));
        Assert.True(review.ImportKeepCommand.CanExecute(null));

        review.MoveRows[1].Toggle!.Execute(null);
        Assert.False(review.ImportKeepCommand.CanExecute(null));
        review.MoveRows[1].Toggle!.Execute(null);
        review.MoveRows[1].TypeMenu!.Options[0].Command.Execute(review.MoveRows[1].TypeMenu!.Options.Single(option => option.Type == FieldType.Secret));
        Assert.Equal((FieldType.Secret, false), (review.MoveRows[1].Type, review.MoveRows[1].TypeGuessed));
        Assert.DoesNotContain(review.MoveRows[1].TypeMenu!.Options, option => option.Type == FieldType.Reference && option.IsOffered);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));

        review.ImportKeepCommand.Press();

        Assert.Null(screen.Error);
        var held = EnvResolution.List(_session.Unlocked!, "acme-api", "dev").Variables.Select(variable => variable.Key).ToList();
        Assert.Contains("PORT", held);
        Assert.DoesNotContain("FOLDER_KEY", held);
        Assert.Equal(FieldType.Secret, _session.Unlocked!.TypeOfCustom(EnvStore.VariableItem("acme-api", "PORT"), "PORT"));
        Assert.Equal(text, File.ReadAllText(dotenv));

        // The next review starts from the file as it is, not from what was chosen for the last one.
        review.BeginMoveCommand.Execute(null);
        Assert.True(review.MoveRows[0].IsTicked);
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
        Assert.Contains(Resources.Strings.MoveWritesReferences, project.Folder.MoveNotes);
        var row = Assert.Single(project.Folder.MoveRows);
        Assert.Equal(("API_KEY", "new", "API_KEY, field on acme-api, stage live-eu", FieldType.Secret, true), (row.Key, row.Status, row.Spoken, row.Type, row.TypeGuessed));

        project.Folder.ConfirmMoveCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("prod-value", _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "API_KEY"), "API_KEY"));
        Assert.Contains("live-eu", project.Profiles.Select(profile => profile.Name));
        var lines = File.ReadAllLines(Path.Combine(_folder, EnvReferenceFile.FileName));
        Assert.StartsWith("[acme-api id=", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("# keypaste-seal: 1 ", lines[^1], StringComparison.Ordinal);
        Assert.False(File.Exists(production));
        screen.Dispose();
    }

    /// <summary>
    /// Renaming a stage in place moves its tags and home and, when asked, the folder's references,
    /// says when protection changes, and tells the approver so a terminal allowed the old stage asks again.
    /// </summary>
    [Fact]
    public void Renaming_a_stage_moves_the_folders_references_and_ends_its_terminal_grants()
    {
        ProjectVariables.Set(_session.Unlocked!, "acme-api", "prod", "API_KEY", "prod-value");
        _session.Unlocked!.Save();
        AllowFolder();
        File.WriteAllText(Path.Combine(_folder, EnvReferenceFile.FileName), "API_KEY=kp://acme-api/prod/API_KEY\n");
        List<(string Project, string Stage)> ended = [];
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker, connections: new() { StageRenamed = (project, stage) => ended.Add((project, stage)) });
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

        project.ConfirmRenameStageCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("q-a", project.SelectedProfile);
        Assert.Equal(["dev", "q-a"], project.Columns.Select(column => column.Name));
        Assert.Equal("API_KEY=kp://acme-api/q-a/API_KEY\n", File.ReadAllText(Path.Combine(_folder, EnvReferenceFile.FileName)));
        Assert.Equal([("acme-api", "prod")], ended);
    }

    /// <summary>Allows the project's folder on this computer, as its sealed file's first use or Move into keypaste does.</summary>
    private void AllowFolder()
    {
        _session.Write(vault => ProjectSealKey.Ensure(vault, "acme-api").Changed, changed => changed);
        using var read = _session.Read();
        var id = ProjectRecords.Find(read.Vault!, "acme-api")!.Id;
        Assert.True(_session.FoldersOf(read.Vault!)!.TryAllow(_folder, id, string.Empty, DateTimeOffset.UnixEpoch, out var problem), problem);
    }

    private EnvSetsViewModel MappedScreen(IProcessRunner? git = null)
    {
        AllowFolder();
        var screen = new EnvSetsViewModel(_session, _countdown, _picker, connections: new() { FolderGit = git });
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

    /// <summary>git as a test answers it: whether it tracks the source file and ignores <c>.env.keypaste</c>; nothing else is asked.</summary>
    private sealed class AnsweringGit(bool? tracked, bool ignored, string source = ".env") : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            if (tracked is null)
            {
                return new ProcessResult(false, -1, string.Empty, string.Empty);
            }

            var file = arguments[^1];
            var yes = arguments.Contains("ls-files") ? tracked.Value && file == source
                : arguments.Contains("check-ignore") && ignored && file == EnvReferenceFile.FileName;
            return new ProcessResult(true, yes ? 0 : 1, string.Empty, string.Empty);
        }
    }
}
