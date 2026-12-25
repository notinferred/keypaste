using Keypaste.Core;
using Keypaste.Core.Processes;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>
/// New project: the name typed in place, refused in place by the rule <c>keypaste project set</c> keeps or when a project has it, and three
/// starts that wait for a name nothing refuses: Blank opens the project's first stage, a <c>.env</c> opens the review of the clipboard's lines, a
/// folder is read and its files reviewed. Nothing is written until a variable is saved.
/// </summary>
[Trait("Level", "Integration")]
public sealed class NewProjectTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session;
    private readonly FakeClipboard _clipboard = new();
    private readonly ClipboardCountdown _countdown;
    private readonly FakeVaultFilePicker _picker = new();

    public NewProjectTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", "dev-db");
            vault.Save();
        }

        _countdown = new(_clipboard, new ManualClock(AppClock.Start));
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

    private EnvSetsViewModel Adding()
    {
        var screen = new EnvSetsViewModel(_session, _countdown, _picker);
        screen.BeginAddCommand.Execute(null);
        Assert.True(screen.IsAdding);
        return screen;
    }

    private static bool[] Starts(EnvSetsViewModel screen) =>
        [screen.StartBlankCommand.CanExecute(null), screen.StartDotEnvCommand.CanExecute(null), screen.StartFolderCommand.CanExecute(null)];

    [Fact]
    public void The_starts_wait_dimmed_until_a_name_nothing_refuses_and_the_vault_names_the_line()
    {
        using var screen = Adding();

        Assert.Equal([false, false, false], Starts(screen));
        Assert.Null(screen.NewProjectProblem);
        Assert.Equal(UseText.NewProjectIn(Path.GetFileNameWithoutExtension(_fixture.Path_)), screen.NewProjectLine);

        screen.NewProject = "billing-api";

        Assert.Equal([true, true, true], Starts(screen));
        Assert.Null(screen.NewProjectProblem);

        screen.NewProject = "   ";

        Assert.Equal([false, false, false], Starts(screen));
        Assert.Null(screen.NewProjectProblem);
    }

    [Theory]
    [InlineData("billing/api", "A project name can’t contain /")]
    [InlineData("billing\\api", "A project name can’t contain \\")]
    [InlineData("billing\u0007api", "A project name can’t contain control characters")]
    [InlineData(" billing-api ", "The project name cannot begin or end with whitespace")]
    [InlineData("acme-api ", "The project name cannot begin or end with whitespace")]
    public void A_name_core_refuses_is_refused_in_place_and_the_starts_wait(string name, string refusal)
    {
        using var screen = Adding();
        Assert.False(EnvConvention.IsValidProject(name, out _));

        screen.NewProject = name;

        Assert.Equal(refusal, screen.NewProjectProblem);
        Assert.True(screen.HasNewProjectProblem);
        Assert.False(screen.IsNameTaken);
        Assert.Equal([false, false, false], Starts(screen));

        // Return in the name presses Blank, which refuses as the line says and opens no project of that name.
        var before = screen.OpenProject;
        screen.ConfirmAddCommand.Execute(null);
        Assert.True(screen.IsAdding);
        Assert.Same(before, screen.OpenProject);
    }

    [Fact]
    public void A_name_the_vault_holds_is_taken_and_Open_it_opens_that_project()
    {
        using var screen = Adding();

        screen.NewProject = "acme-api";

        Assert.Equal("acme-api already exists.", screen.NewProjectProblem);
        Assert.True(screen.IsNameTaken);
        Assert.Equal([false, false, false], Starts(screen));

        screen.OpenTakenCommand.Execute(null);

        Assert.False(screen.IsAdding);
        Assert.Equal("acme-api", screen.OpenProject?.Name);
    }

    [Fact]
    public void Blank_opens_the_new_projects_first_stage_and_writes_nothing()
    {
        var written = File.GetLastWriteTimeUtc(_fixture.Path_);
        using var screen = Adding();
        screen.NewProject = "billing-api";

        screen.StartBlankCommand.Execute(null);

        Assert.False(screen.IsAdding);
        Assert.Equal("billing-api", screen.OpenProject?.Name);
        Assert.Equal(EnvProfileNames.Default, screen.OpenProject?.SelectedProfile);
        Assert.True(screen.ShowsStages);
        Assert.Equal(written, File.GetLastWriteTimeUtc(_fixture.Path_));

        using var read = _session.Read();
        Assert.Null(ProjectCatalog.Read(read.Vault!).Find("billing-api"));
    }

    [Fact]
    public async Task The_dotenv_start_opens_the_project_on_the_review_of_the_clipboards_lines()
    {
        _clipboard.Plant("STRIPE_KEY=sk_test_new-project-0c1d\nPORT=8080\n");
        using var screen = Adding();
        screen.NewProject = "billing-api";

        screen.StartDotEnvCommand.Execute(null);
        var opened = screen.OpenProject!;
        await (opened.Paste.PasteCommand.ExecutionTask ?? Task.CompletedTask);

        Assert.Equal("billing-api", opened.Name);
        Assert.True(opened.Paste.IsPreviewing);
    }

    [Fact]
    public async Task The_folder_start_reads_the_folder_with_the_starts_waiting_then_reviews_its_files()
    {
        var folder = FolderWithFile();
        _picker.DotEnvFolder = folder;
        using var screen = Adding();
        screen.NewProject = "billing-api";
        List<(string? Reading, bool Ready, string Line)> seen = [];
        screen.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EnvSetsViewModel.ReadingFolder))
            {
                seen.Add((screen.ReadingFolder, screen.StartsReady, screen.FolderLine));
            }
        };

        await screen.StartFolderCommand.ExecuteAsync(null);

        Assert.Equal(folder, seen[0].Reading);
        Assert.False(seen[0].Ready);
        Assert.Equal(UseText.ReadingFolder("~/billing-api"), seen[0].Line.Replace(_fixture.Home, "~", StringComparison.Ordinal));
        Assert.Null(screen.ReadingFolder);
        Assert.Equal(Strings.StartFolderLine, screen.FolderLine);
        Assert.Equal("billing-api", screen.OpenProject?.Name);
        Assert.Equal(".env", screen.OpenProject?.Folder.ReviewFileName);
    }

    [Fact]
    public async Task A_cancelled_folder_picker_leaves_New_project_as_it_was()
    {
        using var screen = Adding();
        screen.NewProject = "billing-api";

        await screen.StartFolderCommand.ExecuteAsync(null);

        Assert.True(screen.IsAdding);
        Assert.Null(screen.ReadingFolder);
        Assert.Equal([true, true, true], Starts(screen));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Cancelling_a_scan_never_reviews_in_the_previous_project_or_a_fresh_draft_of_the_same_name(bool duringRead, bool beginAgain)
    {
        using var screen = Adding();
        var previous = Assert.IsType<EnvProjectViewModel>(screen.OpenProject);
        screen.NewProject = "billing-api";
        _picker.DotEnvFolder = FolderWithFile();
        var cancelled = false;
        screen.PropertyChanged += (_, e) =>
        {
            if (!cancelled && e.PropertyName == nameof(screen.ReadingFolder) && screen.IsReadingFolder == duringRead)
            {
                cancelled = true;
                screen.CancelAddCommand.Press();
                if (beginAgain)
                {
                    screen.BeginAddCommand.Press();
                    screen.NewProject = "billing-api";
                }
            }
        };

        await screen.StartFolderCommand.ExecuteAsync(null);

        Assert.True(cancelled);
        Assert.Equal(beginAgain, screen.IsAdding);
        Assert.Equal(beginAgain, screen.StartsReady);
        Assert.Null(screen.ReadingFolder);
        Assert.Same(previous, screen.OpenProject);
        Assert.Null(previous.Folder.ReviewFileName);
    }

    [Fact]
    public async Task A_scan_cannot_follow_the_session_into_a_different_vault()
    {
        using var other = new TempVault();
        using var screen = Adding();
        screen.NewProject = "billing-api";
        _picker.DotEnvFolder = FolderWithFile();
        screen.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(screen.ReadingFolder) && screen.IsReadingFolder)
            {
                _session.Lock(VaultLockReason.Manual);
                using var master = TempVault.Secret(TempVault.Password);
                Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(other.Path_, master.Value));
            }
        };

        try
        {
            await screen.StartFolderCommand.ExecuteAsync(null);
            Assert.Equal(other.Path_, _session.VaultPath);
            Assert.False(screen.StartsReady);
            Assert.Null(screen.OpenProject?.Folder.ReviewFileName);
        }
        finally
        {
            _session.Lock(VaultLockReason.Manual);
        }
    }

    [Fact]
    public void A_project_created_since_the_form_opened_does_not_redirect_a_paste_to_the_previous_project()
    {
        _clipboard.Plant("PORT=8080\n");
        using var screen = Adding();
        var previous = Assert.IsType<EnvProjectViewModel>(screen.OpenProject);
        screen.NewProject = "billing-api";
        ProjectVariables.Set(_session.Unlocked!, "billing-api", "PORT", "8081");

        screen.StartDotEnvCommand.Press();

        Assert.True(screen.IsAdding);
        Assert.Equal("billing-api already exists.", screen.NewProjectProblem);
        Assert.Same(previous, screen.OpenProject);
        Assert.Null(previous.Paste.PasteCommand.ExecutionTask);
    }

    /// <summary>The project Projects shows on entry, which opens as the screen is made, reaches everything its window connects.</summary>
    [Fact]
    public void The_project_shown_on_entering_projects_opens_connected()
    {
        var preferences = new DesktopPreferences(_fixture.Home);
        var git = new NoMatches();

        using var screen = new EnvSetsViewModel(_session, _countdown, _picker, connections: new()
        {
            GeneratorPreferences = preferences,
            FolderGit = git,
        });

        var project = screen.OpenProject!;
        Assert.Equal("acme-api", project.Name);
        Assert.Equal((preferences, git), (project.GeneratorPreferences, project.Folder.Git));
    }

    [Fact]
    public async Task A_new_file_selected_while_the_first_import_is_queued_keeps_its_own_review()
    {
        var folder = FolderWithFile();
        var first = Path.Combine(folder, ".env");
        var second = Path.Combine(folder, ".env.local");
        File.WriteAllText(second, "CURRENT_PORT=8001\n");
        using var screen = Adding();
        screen.NewProject = "billing-api";
        screen.StartBlankCommand.Execute(null);
        var project = screen.OpenProject!;
        var review = project.Folder;
        review.ReviewFolder(folder, [first, second]);
        using var release = new ManualResetEventSlim();
        var queued = _session.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        var move = review.ImportKeepCommand.ExecuteAsync(null);
        try
        {
            review.ReviewFileName = ".env.local";
            Assert.Equal("CURRENT_PORT", Assert.Single(review.MoveRows).Key);
        }
        finally
        {
            release.Set();
            Assert.True(await queued);
            await move;
        }

        Assert.True(File.Exists(first) && File.Exists(second));
        Assert.True(review.IsReviewingMove, screen.Error);
        Assert.Equal("CURRENT_PORT", Assert.Single(review.MoveRows).Key);
        Assert.Empty(project.Variables);
        Assert.Null(screen.Error);
        Assert.True(review.ImportKeepCommand.CanExecute(null));
    }

    private string FolderWithFile()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_fixture.Home, "billing-api")).FullName;
        File.WriteAllText(Path.Combine(folder, ".env"), "PORT=8080\n");
        return folder;
    }

    private sealed class NoMatches : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, System.Text.Encoding stdinEncoding, TimeSpan timeout) =>
            new(true, 1, string.Empty, string.Empty);
    }
}
