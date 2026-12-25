using System.Text;
using Keypaste.Core;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>
/// A <c>.env</c> chosen for a project: reviewed by name first, its stage chosen there, then imported with the file left as it is.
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

    [Fact]
    public void Importing_leaves_the_dotenv_byte_for_byte_and_shows_names_only()
    {
        var dotenv = Path.Combine(_folder, ".env");
        var written = Encoding.UTF8.GetBytes($"FOLDER_KEY={_folderValue}\n");
        File.WriteAllBytes(dotenv, written);
        var project = Opened(out var screen);

        project.Folder.ReviewFile(dotenv);
        Assert.True(project.Folder.IsReviewingMove);
        var row = Assert.Single(project.Folder.MoveRows);
        Assert.Equal(("FOLDER_KEY", "new", "FOLDER_KEY, field on acme-api, stage dev", FieldType.Secret, true), (row.Key, row.Status, row.Spoken, row.Type, row.TypeGuessed));
        project.Folder.ImportKeepCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("Imported .env. The file is as it was.", screen.Notice);
        Assert.Equal(_folderValue, _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "FOLDER_KEY"), "FOLDER_KEY"));
        Assert.Equal(written, File.ReadAllBytes(dotenv));
        Assert.Equal([".env"], Directory.GetFileSystemEntries(_folder).Select(Path.GetFileName));
        Assert.Contains("FOLDER_KEY", project.Variables.Select(variable => variable.Key));
        screen.Dispose();
    }

    [Fact]
    public void A_dotenv_git_tracks_is_warned_about_before_it_is_imported()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), $"FOLDER_KEY={_folderValue}\n");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        var project = Opened(out var screen, new AnsweringGit(tracked: true));

        project.Folder.ReviewFile(Path.Combine(_folder, ".env"));

        Assert.Equal(Resources.UseText.GitTracksFile(".env"), project.Folder.GitWarning);
        screen.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void The_git_warning_names_the_selected_file(bool? tracked)
    {
        const string selected = ".env.local";
        var file = Path.Combine(_folder, selected);
        File.WriteAllText(file, "SELECTED_PORT=8001\n");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        using var screen = OpenedScreen(new AnsweringGit(tracked, source: selected));
        var review = screen.OpenProject!.Folder;

        review.ReviewFile(file);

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

    /// <summary>A dialog that offers folders too can be pointed at the folder itself, which offers the files it holds.</summary>
    [Fact]
    public async Task A_chosen_folder_offers_its_dotenv_files()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), $"FOLDER_KEY={_folderValue}\n");
        File.WriteAllText(Path.Combine(_folder, ".env.staging"), "STAGING_KEY=staging-value\n");
        var project = Opened(out var screen);

        _picker.DotEnvPath = Path.Combine(_folder, ".env");
        await project.Folder.ChooseFileCommand.ExecuteAsync(null);
        project.Folder.CancelMoveCommand.Press();

        _picker.DotEnvPath = _folder;
        await project.Folder.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal([".env", ".env.staging"], project.Folder.ReviewFiles);
        Assert.True(project.Folder.IsReviewingMove);
        Assert.Equal(".env", project.Folder.ReviewFileName);
        Assert.Equal("dev", project.Folder.ReviewStage);

        // Another file, whose name says its stage: the stage and the rows follow.
        project.Folder.ReviewFileName = ".env.staging";
        Assert.Equal("staging", project.Folder.ReviewStage);
        Assert.Equal(["STAGING_KEY"], project.Folder.MoveRows.Select(row => row.Key));
        screen.Dispose();
    }

    [Fact]
    public void Choosing_another_file_for_the_same_stage_uses_only_the_selected_file()
    {
        var first = Path.Combine(_folder, ".env");
        var chosen = Path.Combine(_folder, ".env.local");
        File.WriteAllText(first, "ORIGINAL_PORT=8000\n");
        File.WriteAllText(chosen, "SELECTED_PORT=8001\n");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        using var screen = OpenedScreen(new AnsweringGit(tracked: false));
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
        review.ImportKeepCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("ORIGINAL_PORT=8000\n", File.ReadAllText(first));
        Assert.Equal("SELECTED_PORT=8001\n", File.ReadAllText(chosen));
        Assert.False(File.Exists(Path.Combine(_folder, ".gitignore")));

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
        using var screen = OpenedScreen();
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
        Assert.True(review.ImportKeepCommand.CanExecute(null));
        review.NewReviewStage = new string('q', EnvProfileNames.MaximumLength + 1);
        Assert.Equal(Resources.UseText.ReviewStageRule, review.NewReviewStageProblem);
        await AssertUnavailable(string.Empty);
        review.ReviewStage = "qa";
        Assert.Equal("QA_PORT", Assert.Single(review.MoveRows).Key);
        Assert.True(review.ImportKeepCommand.CanExecute(null));

        async Task AssertUnavailable(string problem)
        {
            Assert.Equal(problem, review.MoveRefusal);
            Assert.False(review.ImportKeepCommand.CanExecute(null));
            Assert.Empty(review.MoveRows);
            await review.ImportKeepCommand.ExecuteAsync(null);
            Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
            Assert.Equal("ORIGINAL_PORT=8000\n", File.ReadAllText(source));
            Assert.Equal("QA_PORT=8001\n", File.ReadAllText(second));
        }
    }

    [Fact]
    public async Task Finishing_an_import_keeps_the_newer_review_and_names_the_file_and_stage_that_were_saved()
    {
        var source = Path.Combine(_folder, ".env");
        var second = Path.Combine(_folder, ".env.qa");
        File.WriteAllText(source, "ORIGINAL_PORT=8000\n");
        File.WriteAllText(second, "QA_PORT=8001\n");
        using var screen = OpenedScreen();
        var review = screen.OpenProject!.Folder;
        review.ReviewFolder(_folder, [source, second]);
        _session.WritingChanged += OnWriting;

        await review.ImportKeepCommand.ExecuteAsync(null);

        Assert.Null(screen.Error);
        Assert.Equal(Resources.UseText.ImportedIntoStage(".env", "dev"), screen.Notice);
        Assert.True(File.Exists(source));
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
        using var screen = OpenedScreen();
        var before = File.ReadAllBytes(_fixture.Path_);
        var review = screen.OpenProject!.Folder;
        review.ReviewFile(source);
        review.ReviewStage = Resources.Strings.NewStageLabel;
        AssertNoPlan();

        review.NewReviewStage = "qa";
        Assert.False(review.HasNewReviewStageProblem);
        Assert.True(review.ImportKeepCommand.CanExecute(null));
        review.NewReviewStage = string.Empty;
        AssertNoPlan();
        review.NewReviewStage = "qa";
        review.NewReviewStage = "?!";
        AssertNoPlan(invalid: true);

        // A stale invocation has no plan to apply, even if the caller skips CanExecute.
        await review.ImportKeepCommand.ExecuteAsync(null);
        AssertNoPlan(invalid: true);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        Assert.Equal("SELECTED_PORT=8001\n", File.ReadAllText(source));

        review.ReviewStage = "dev";
        Assert.False(review.HasNewReviewStageProblem);
        Assert.True(review.ImportKeepCommand.CanExecute(null));
        Assert.Equal("SELECTED_PORT", Assert.Single(review.MoveRows).Key);

        void AssertNoPlan(bool invalid = false)
        {
            Assert.True(review.IsReviewingMove);
            Assert.Equal(invalid ? Resources.UseText.ReviewStageRule : null, review.NewReviewStageProblem);
            Assert.False(review.HasMoveRefusal);
            Assert.False(review.ImportKeepCommand.CanExecute(null));
            Assert.Empty(review.MoveRows);
        }
    }

    /// <summary>
    /// A line left out is saved nowhere and stays only in the file; the type chosen is the one saved, and with every change left out
    /// there is nothing to import.
    /// </summary>
    [Fact]
    public void A_line_left_out_is_not_imported_and_a_type_chosen_is_the_one_saved()
    {
        var dotenv = Path.Combine(_folder, ".env");
        var text = $"FOLDER_KEY={_folderValue}\nPORT=8001\n";
        File.WriteAllText(dotenv, text);
        var project = Opened(out var screen);
        var review = project.Folder;
        var before = File.ReadAllBytes(_fixture.Path_);
        review.ReviewFile(dotenv);
        var line = review.MoveLines[1];

        review.MoveRows[0].Toggle!.Execute(null);

        Assert.Equal([("FOLDER_KEY", false), ("PORT", true)], review.MoveRows.Select(row => (row.Key, row.IsTicked)));
        Assert.Same(line, review.MoveLines[1]);
        Assert.False(review.HasMoveRefusal);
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
        review.ReviewFile(dotenv);
        Assert.True(review.MoveRows[0].IsTicked);
        screen.Dispose();
    }

    [Fact]
    public async Task A_folder_with_no_dotenv_says_so_and_reviews_nothing()
    {
        _picker.DotEnvPath = _folder;
        var project = Opened(out var screen);

        await project.Folder.ChooseFileCommand.ExecuteAsync(null);

        Assert.False(project.Folder.IsReviewingMove);
        Assert.StartsWith("There is no .env in", screen.Error, StringComparison.Ordinal);
        screen.Dispose();
    }

    /// <summary>
    /// The review chooses the stage: one a file's name says, .env.production as prod only where prod is already in use, or a new
    /// stage typed as stage names are, made by the import.
    /// </summary>
    [Fact]
    public void The_review_chooses_the_stage_the_values_go_to()
    {
        var production = Path.Combine(_folder, ".env.production");
        File.WriteAllText(production, "API_KEY=prod-value\n");
        var project = Opened(out var screen);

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
        var row = Assert.Single(project.Folder.MoveRows);
        Assert.Equal(("API_KEY", "new", "API_KEY, field on acme-api, stage live-eu", FieldType.Secret, true), (row.Key, row.Status, row.Spoken, row.Type, row.TypeGuessed));

        project.Folder.ImportKeepCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("prod-value", _session.Unlocked!.ReadField(EnvStore.VariableItem("acme-api", "API_KEY"), "API_KEY"));
        Assert.Contains("live-eu", project.Profiles.Select(profile => profile.Name));
        Assert.Equal("API_KEY=prod-value\n", File.ReadAllText(production));
        screen.Dispose();
    }

    /// <summary>
    /// Renaming a stage in place moves its tags and home and asks first when protection drops; a <c>.env.keypaste</c> an earlier
    /// version left in a folder is not touched.
    /// </summary>
    [Fact]
    public void Renaming_a_stage_moves_its_variables_and_asks_when_protection_drops()
    {
        ProjectVariables.Set(_session.Unlocked!, "acme-api", "prod", "API_KEY", "prod-value");
        _session.Unlocked!.Save();
        var earlier = Path.Combine(_folder, ".env.keypaste");
        File.WriteAllText(earlier, "API_KEY=kp://acme-api/prod/API_KEY\n");
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker);
        screen.OpenCommand.Press("acme-api");
        var project = screen.OpenProject!;
        var prod = project.Columns.Single(column => column.Name == "prod");
        Assert.False(project.Columns.Single(column => column.Name == "dev").CanRename);

        prod.Rename!.Execute(null);
        Assert.True(project.Columns.Single(column => column.Name == "prod").IsRenaming);
        project.StageRenameTo = "Q A";
        Assert.Equal("q-a", project.StageRenameTo);
        project.StageRenameTo = "dev";
        Assert.Equal("dev is already a stage of acme-api.", project.StageRenameProblem);
        Assert.False(project.ConfirmRenameStageCommand.CanExecute(null));
        project.StageRenameTo = "q-a";

        project.ConfirmRenameStageCommand.Press();
        Assert.Equal("q-a isn't protected: agents stop being asked.", project.Loosening?.Warning);
        project.ConfirmRenameStageCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("q-a", project.SelectedProfile);
        Assert.Equal(["dev", "q-a"], project.Columns.Select(column => column.Name));
        Assert.Equal("API_KEY=kp://acme-api/prod/API_KEY\n", File.ReadAllText(earlier));
        Assert.Equal("prod-value", EnvResolution.List(_session.Unlocked!, "acme-api", "q-a").Variables.Single(variable => variable.Key == "API_KEY").Value);
    }

    private EnvSetsViewModel OpenedScreen(IProcessRunner? git = null)
    {
        var screen = new EnvSetsViewModel(_session, _countdown, _picker, connections: new() { FolderGit = git });
        screen.OpenCommand.Press("acme-api");
        return screen;
    }

    private EnvProjectViewModel Opened(out EnvSetsViewModel screen, IProcessRunner? git = null)
    {
        screen = OpenedScreen(git);
        return screen.OpenProject!;
    }

    /// <summary>git as a test answers it: whether it tracks the source file; nothing else is asked.</summary>
    private sealed class AnsweringGit(bool? tracked, string source = ".env") : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            if (tracked is null)
            {
                return new ProcessResult(false, -1, string.Empty, string.Empty);
            }

            var file = arguments[^1];
            var yes = arguments.Contains("ls-files") && tracked.Value && file == source;
            return new ProcessResult(true, yes ? 0 : 1, string.Empty, string.Empty);
        }
    }
}
