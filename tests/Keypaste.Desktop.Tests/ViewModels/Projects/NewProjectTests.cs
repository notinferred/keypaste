using Keypaste.Core;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;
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
        Assert.True(screen.OpenProject!.Setup.IsVisible);
        Assert.Null(screen.OpenProject.Setup.Link);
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
        Assert.False(opened.Setup.IsVisible);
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
        Assert.Contains(Strings.MoveWritesReferences, screen.OpenProject!.Folder.MoveNotes);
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

    private async Task<EnvProjectViewModel> ChooseAsync(EnvSetsViewModel screen, string folder)
    {
        screen.NewProject = "billing-api";
        screen.StartBlankCommand.Execute(null);
        var project = screen.OpenProject!;
        _picker.DotEnvFolder = folder;
        await project.Setup.ChooseCommand.ExecuteAsync(null);
        return project;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_first_variable_links_only_the_chosen_folder_and_the_setting_survives_hide_and_reopen(bool automatic)
    {
        var folder = FolderWithFile();
        var path = Path.Combine(folder, EnvReferenceFile.FileName);
        var before = File.ReadAllBytes(_fixture.Path_);
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        var setup = project.Setup;

        Assert.True(setup.IsPending, screen.Error);
        Assert.Equal(PathIdentity.Canonical(folder), setup.Link!.Folder);
        Assert.False(setup.Link.AutomaticLoading);

        if (automatic)
        {
            await setup.Link.ToggleLoadingCommand.ExecuteAsync(null);
            Assert.True(setup.Link.HasInstructions);
            Assert.Contains("keypaste hook init", setup.Link.Instructions, StringComparison.Ordinal);
        }

        await setup.CopyCommand.ExecuteAsync(null);
        Assert.Equal("keypaste run -- npm run dev", _clipboard.Content);
        Assert.False(_clipboard.ContentWasSetAsASecret);
        setup.HideCommand.Execute(null);
        Assert.False(setup.IsVisible);
        Assert.True(setup.IsPending);
        Assert.NotNull(screen.UnsavedDraft);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));
        Assert.False(File.Exists(path));
        Assert.Empty(project.Seal.AllowedFolders);

        await EnvPasting.SaveAsync(project, "PORT=8080");
        Assert.Null(screen.Error);
        Assert.False(setup.IsPending);
        Assert.Equal(automatic, Assert.Single(project.Seal.AllowedFolders).AutomaticLoading);
        Assert.Equal("PORT=8080\n", File.ReadAllText(Path.Combine(folder, ".env")));
        Assert.DoesNotContain("8080", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(File.ReadAllBytes(path), out var file, out _));
        using (var read = _session.Read())
        {
            Assert.Equal(EnvSealCheck.Verified, file!.TryVerify(read.Vault!, out var verified, out _));
            Assert.Equal(automatic, _session.FoldersOf(read.Vault!)!.ForProject(folder, verified!.ProjectId)!.AutomaticLoading);
        }

        _session.Lock(VaultLockReason.Manual);
        screen.Reload();
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        screen.Reload();
        screen.OpenCommand.Execute("billing-api");
        var reopened = screen.OpenProject!;
        Assert.False(reopened.Setup.IsVisible);
        var row = Assert.Single(reopened.Seal.AllowedFolders);
        await row.ToggleLoadingCommand.ExecuteAsync(null);
        Assert.Null(screen.Error);
        using var after = _session.Read();
        Assert.Equal(!automatic, _session.FoldersOf(after.Vault!)!.ForProject(folder, file!.ProjectId)!.AutomaticLoading);
        Assert.Equal(!automatic, row.HasInstructions);
    }

    /// <summary>The project Projects shows on entry, which opens as the screen is made, reaches everything its window connects.</summary>
    [Fact]
    public void The_project_shown_on_entering_projects_opens_connected()
    {
        var preferences = new DesktopPreferences(_fixture.Home);
        var git = new NoMatches();
        Action copied = () => { };
        Func<string, string?, Action> grants = (_, _) => () => { };

        using var screen = new EnvSetsViewModel(_session, _countdown, _picker, connections: new()
        {
            GeneratorPreferences = preferences,
            RunCommandCopied = copied,
            ShellHookNeedsLink = () => true,
            TerminalGrantsOf = grants,
            FolderGit = git,
        });

        var project = screen.OpenProject!;
        Assert.Equal("acme-api", project.Name);
        Assert.Equal(
            (grants, copied, preferences, true, git),
            (project.TerminalGrantsOf, project.RunCommandCopied, project.GeneratorPreferences, project.ShellHookNeedsLink(), project.Folder.Git));
    }

    [Fact]
    public async Task Pasting_the_first_variables_links_after_confirmation_and_offers_setup_if_the_command_is_missing()
    {
        var folder = FolderWithFile();
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker, connections: new() { ShellHookNeedsLink = () => true });
        screen.BeginAddCommand.Execute(null);
        var project = await ChooseAsync(screen, folder);
        await project.Setup.Link!.ToggleLoadingCommand.ExecuteAsync(null);
        Assert.Equal(Strings.HookNeedsSettingsLink, project.Setup.Link.Instructions);
        _clipboard.Plant("PORT=8080\nLOG_LEVEL=debug\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        Assert.True(project.Paste.IsPreviewing);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        await project.Paste.ConfirmCommand.ExecuteAsync(null);
        Assert.Null(screen.Error);
        Assert.True(Assert.Single(project.Seal.AllowedFolders).AutomaticLoading);
        Assert.True(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
    }

    [Fact]
    public async Task A_choice_can_be_cancelled_or_discarded_without_a_file_or_an_allow_for_a_later_project_of_the_same_name()
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var first = await ChooseAsync(screen, folder);
        Assert.True(first.Setup.IsPending);
        screen.OpenCommand.Execute("acme-api");
        Assert.False(first.Setup.IsPending);
        Assert.Null(first.Setup.Link);
        screen.BeginAddCommand.Execute(null);
        var second = await ChooseAsync(screen, folder);
        second.Setup.CancelCommand.Execute(null);
        await EnvPasting.SaveAsync(second, "PORT=8080");
        Assert.Empty(second.Seal.AllowedFolders);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));

        await second.Setup.ChooseCommand.ExecuteAsync(null);
        Assert.Null(screen.Error);
        Assert.False(second.Setup.IsPending);
        Assert.False(Assert.Single(second.Seal.AllowedFolders).AutomaticLoading);
    }

    [Fact]
    public async Task A_lock_ends_the_choice_even_if_the_same_vault_reopens()
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var old = await ChooseAsync(screen, folder);
        await old.Setup.Link!.ToggleLoadingCommand.ExecuteAsync(null);
        var pending = old.Setup.PrepareSave();
        _session.Lock(VaultLockReason.Manual);
        screen.Reload();
        Assert.Null(old.Setup.Link);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        await old.Setup.SavedAsync(pending);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        using var read = _session.Read();
        Assert.Empty(_session.FoldersOf(read.Vault!)!.All());
    }

    [Fact]
    public async Task A_variable_save_refused_by_the_vault_writes_no_link()
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        using (var elsewhere = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            elsewhere.AddEntry(new VaultEntry { Title = "Elsewhere" });
            elsewhere.Save();
        }

        EnvPasting.Fill(project, "PORT=8080");
        await project.Paste.SaveNewCommand.ExecuteAsync(null);
        Assert.NotNull(screen.Error);
        Assert.True(project.Setup.IsPending);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        using var read = _session.Read();
        Assert.Empty(_session.FoldersOf(read.Vault!)!.All());
    }

    [Fact]
    public async Task Closing_the_project_while_a_link_waits_behind_another_write_cancels_it()
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        screen.NewProject = "billing-api";
        screen.StartBlankCommand.Execute(null);
        var project = screen.OpenProject!;
        await EnvPasting.SaveAsync(project, "PORT=8080");
        using var release = new ManualResetEventSlim();
        var queued = _session.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        _picker.DotEnvFolder = folder;
        var link = project.Setup.ChooseCommand.ExecuteAsync(null);
        try
        {
            Assert.True(project.Setup.IsLinking);
            screen.OpenCommand.Execute("acme-api");
            Assert.Null(project.Setup.Link);
        }
        finally
        {
            release.Set();
            Assert.True(await queued);
            await link;
        }

        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        using var read = _session.Read();
        Assert.Empty(_session.FoldersOf(read.Vault!)!.All());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pending_folders_drop_does_not_survive_a_lock_or_a_different_project_appearing(bool locked)
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        var draft = Assert.IsType<ProjectFolderChoice>(project.PendingDrop);
        if (locked)
        {
            _session.Lock(VaultLockReason.Manual);
            using var master = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        }
        else
        {
            ProjectVariables.Set(_session.Unlocked!, project.Name, "LOG_LEVEL", "debug");
        }

        project.ReviewDrop(draft, Path.Combine(folder, ".env"));
        Assert.False(project.Folder.IsReviewingMove);
        Assert.Null(project.Folder.ReviewFileName);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
    }

    [Fact]
    public async Task A_project_added_under_the_draft_name_by_another_write_never_gets_its_folder()
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        ProjectVariables.Set(_session.Unlocked!, project.Name, "LOG_LEVEL", "debug");
        await EnvPasting.SaveAsync(project, "PORT=8080");
        Assert.Equal(Strings.FolderLinkChanged, screen.Error);
        Assert.Empty(project.Seal.AllowedFolders);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
    }

    [Fact]
    public async Task Choosing_a_stage_does_not_link_until_a_variable_in_that_stage_is_saved()
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        project.BeginAddProfileCommand.Press();
        project.NewProfile = "staging";
        project.ConfirmAddProfileCommand.Press();
        Assert.Equal("staging", project.SelectedProfile);
        Assert.False(project.ShowsSetup);
        Assert.True(project.Setup.IsPending);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        await EnvPasting.SaveAsync(project, "PORT=8080");
        Assert.Null(screen.Error);
        Assert.False(Assert.Single(project.Seal.AllowedFolders).AutomaticLoading);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Adding_an_item_links_only_when_it_brings_a_variable(bool variable)
    {
        var folder = FolderWithFile();
        var vault = _session.Unlocked!;
        vault.AddEntry(new VaultEntry { Title = "Web" });
        if (variable)
        {
            Assert.True(vault.SetFields(new EntryName("", "Web"), [new FieldWrite("PORT", "8080")]));
        }

        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        project.BeginAddEntryToStageCommand.Press();
        var web = Assert.Single(project.EntryCandidates, candidate => candidate.Entry.Title == "Web");
        Assert.True(project.Setup.IsPending);
        await project.AddItemCommand.ExecuteAsync(web);
        Assert.Null(screen.Error);
        Assert.Equal(!variable, project.Setup.IsPending);
        Assert.Equal(variable, File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));

        if (!variable)
        {
            project.ShowKeysCommand.Press();
            await EnvPasting.SaveAsync(project, "PORT=8080");
        }

        Assert.False(Assert.Single(project.Seal.AllowedFolders).AutomaticLoading);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task Conversion_names_and_preserves_the_loading_choice_for_each_folder(bool same, bool automatic, bool keep)
    {
        var source = FolderWithFile();
        var picked = same ? source : Directory.CreateDirectory(Path.Combine(_fixture.Home, "picked")).FullName;
        var original = Path.Combine(source, ".env");
        using var screen = Adding();
        var project = await ChooseAsync(screen, picked);
        var folder = project.Folder;
        folder.ReviewFile(original);
        var selected = project.Setup.Link!;
        Assert.Contains(UseText.ImportLinksFolder(selected.Shown, false), folder.MoveNotes);
        if (automatic)
        {
            await selected.ToggleLoadingCommand.ExecuteAsync(null);
            Assert.Contains(UseText.ImportLinksFolder(selected.Shown, true), folder.MoveNotes);
        }

        Assert.Equal(!same, folder.MoveNotes.Contains(UseText.ConversionLinksFolder(ProjectFolderViewModel.ShownPath(PathIdentity.Canonical(source)), true)));
        Assert.DoesNotContain(folder.MoveNotes, note => note.Contains("8080", StringComparison.Ordinal));
        Assert.Empty(project.Seal.AllowedFolders);
        Assert.True(folder.ConfirmMoveCommand.CanExecute(null), screen.Error);
        await (keep ? folder.ImportKeepCommand : folder.ConfirmMoveCommand).ExecuteAsync(null);
        Assert.Null(screen.Error);
        Assert.False(project.Setup.IsPending);
        Assert.Equal(keep, File.Exists(original));
        Assert.Equal(!keep, File.Exists(Path.Combine(source, EnvReferenceFile.FileName)));
        var allowed = project.Seal.AllowedFolders;
        Assert.Equal(automatic, Assert.Single(allowed, row => row.Folder == PathIdentity.Canonical(picked)).AutomaticLoading);
        Assert.Equal(same || keep ? 1 : 2, allowed.Count);
        if (!same && !keep)
        {
            Assert.True(Assert.Single(allowed, row => row.Folder == PathIdentity.Canonical(source)).AutomaticLoading);
        }
    }

    [Fact]
    public async Task Converting_a_second_previously_linked_folder_keeps_automatic_loading_off()
    {
        var source = FolderWithFile();
        var file = Path.Combine(source, EnvReferenceFile.FileName);
        using var screen = Adding();
        var original = await ChooseAsync(screen, source);
        await EnvPasting.SaveAsync(original, "PORT=8080");
        var sealedFile = File.ReadAllBytes(file);
        screen.OpenCommand.Execute("acme-api");
        Empty("billing-api");
        screen.Reload();
        screen.BeginAddCommand.Press();
        var picked = Directory.CreateDirectory(Path.Combine(_fixture.Home, "picked")).FullName;
        var project = await ChooseAsync(screen, picked);
        await project.Setup.Link!.ToggleLoadingCommand.ExecuteAsync(null);
        project.Folder.ReviewFile(Path.Combine(source, ".env"));
        Assert.Contains(Strings.MoveKeepsReferences, project.Folder.MoveNotes);
        Assert.Contains(UseText.ConversionLinksFolder(ProjectFolderViewModel.ShownPath(PathIdentity.Canonical(source)), false), project.Folder.MoveNotes);
        await project.Folder.ConfirmMoveCommand.ExecuteAsync(null);
        Assert.Null(screen.Error);
        Assert.Equal(sealedFile, File.ReadAllBytes(file));
        Assert.False(Assert.Single(project.Seal.AllowedFolders, row => row.Folder == PathIdentity.Canonical(source)).AutomaticLoading);
        Assert.True(Assert.Single(project.Seal.AllowedFolders, row => row.Folder == PathIdentity.Canonical(picked)).AutomaticLoading);
    }

    [Fact]
    public async Task A_folder_replaced_after_review_stops_conversion_without_redirecting_either_permission()
    {
        var source = FolderWithFile();
        var picked = Directory.CreateDirectory(Path.Combine(_fixture.Home, "picked")).FullName;
        var file = Path.Combine(source, ".env");
        using var screen = Adding();
        var project = await ChooseAsync(screen, picked);
        project.Folder.ReviewFile(file);
        Directory.Move(picked, picked + "-old");
        await project.Folder.ConfirmMoveCommand.ExecuteAsync(null);
        Assert.Contains(Strings.FolderLinkChanged, screen.Error, StringComparison.Ordinal);
        Assert.True(File.Exists(file));
        Assert.Empty(project.Seal.AllowedFolders);
        Assert.False(File.Exists(Path.Combine(source, EnvReferenceFile.FileName)));
        Assert.False(File.Exists(Path.Combine(picked + "-old", EnvReferenceFile.FileName)));
        using var read = _session.Read();
        Assert.Null(ProjectCatalog.Read(read.Vault!).Find(project.Name));
    }

    [Fact]
    public async Task Cancelling_conversion_or_changing_the_reviewed_file_grants_neither_folder_permission()
    {
        var source = FolderWithFile();
        var picked = Directory.CreateDirectory(Path.Combine(_fixture.Home, "picked")).FullName;
        var original = Path.Combine(source, ".env");
        using var screen = Adding();
        var project = await ChooseAsync(screen, picked);
        project.Folder.ReviewFile(original);
        project.Folder.CancelMoveCommand.Press();
        Assert.True(project.Setup.IsPending);
        Assert.Empty(project.Seal.AllowedFolders);
        project.Folder.ReviewFile(original);
        File.WriteAllText(original, "PORT=8081\n");
        await project.Folder.ConfirmMoveCommand.ExecuteAsync(null);
        Assert.NotNull(screen.Error);
        Assert.True(project.Setup.IsPending);
        Assert.False(File.Exists(Path.Combine(picked, EnvReferenceFile.FileName)));
        Assert.False(File.Exists(Path.Combine(source, EnvReferenceFile.FileName)));
        using var read = _session.Read();
        Assert.Empty(_session.FoldersOf(read.Vault!)!.All());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_partial_conversion_reports_the_file_problem_and_each_folders_permission(bool same)
    {
        var source = FolderWithFile();
        var picked = same ? source : Directory.CreateDirectory(Path.Combine(_fixture.Home, "picked")).FullName;
        Directory.CreateDirectory(Path.Combine(source, ".git"));
        Directory.CreateDirectory(Path.Combine(source, ".gitignore"));
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker, connections: new() { FolderGit = new NoMatches() });
        screen.BeginAddCommand.Press();
        var project = await ChooseAsync(screen, picked);
        project.Folder.ReviewFile(Path.Combine(source, ".env"));
        await project.Folder.ConfirmMoveCommand.ExecuteAsync(null);
        Assert.Contains(".gitignore", screen.Error, StringComparison.Ordinal);
        Assert.Contains(UseText.FolderLinkStatus(ProjectFolderViewModel.ShownPath(PathIdentity.Canonical(source)), false), screen.Error, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(source, ".env")));
        Assert.True(File.Exists(Path.Combine(source, EnvReferenceFile.FileName)));
        Assert.False(project.Setup.IsPending);
        Assert.Contains(project.Variables, variable => variable.Key == "PORT");
        Assert.Equal(same ? 0 : 1, project.Seal.AllowedFolders.Count);
        if (!same)
        {
            Assert.Contains(UseText.FolderLinkStatus(ProjectFolderViewModel.ShownPath(PathIdentity.Canonical(picked)), true), screen.Error, StringComparison.Ordinal);
            Assert.False(Assert.Single(project.Seal.AllowedFolders).AutomaticLoading);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_changed_folder_or_a_file_that_appeared_before_save_never_gets_the_link(bool moved)
    {
        var folder = FolderWithFile();
        var path = Path.Combine(folder, EnvReferenceFile.FileName);
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);

        if (moved)
        {
            Directory.Move(folder, folder + "-moved");
        }
        else
        {
            File.WriteAllText(path, "existing");
        }

        await EnvPasting.SaveAsync(project, "PORT=8080");
        Assert.Equal(Strings.FolderLinkChanged, screen.Error);
        Assert.Empty(project.Seal.AllowedFolders);
        Assert.False(project.Setup.IsPending);
        Assert.Equal(moved ? null : "existing", File.Exists(path) ? File.ReadAllText(path) : null);
    }

    [Fact]
    public async Task Files_added_to_the_chosen_folder_before_the_first_save_leave_it_linked()
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        var before = Directory.GetLastWriteTimeUtc(folder);
        Eventually.Holds(() =>
        {
            File.WriteAllText(Path.Combine(folder, $"{Guid.NewGuid()}.txt"), "made up");
            Directory.CreateDirectory(Path.Combine(folder, $"{Guid.NewGuid()}"));
            return Directory.GetLastWriteTimeUtc(folder) > before;
        }, TimeSpan.FromSeconds(10), "the file system's clock did not move");

        await EnvPasting.SaveAsync(project, "PORT=8080");
        Assert.Null(screen.Error);
        Assert.Equal(PathIdentity.Canonical(folder), Assert.Single(project.Seal.AllowedFolders).Folder);
        Assert.True(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
    }

    [Fact]
    public async Task Deleting_and_remaking_the_selected_directory_cannot_link_the_new_one()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows can hand a deleted folder's creation time to the next one of its name");
        var folder = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        var before = Directory.GetLastWriteTimeUtc(folder);
        Eventually.Holds(() =>
        {
            Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(folder);
            return Directory.GetLastWriteTimeUtc(folder) > before;
        }, TimeSpan.FromSeconds(10), "the file system's clock did not move");

        await EnvPasting.SaveAsync(project, "PORT=8080");
        Assert.Equal(Strings.FolderLinkChanged, screen.Error);
        Assert.Empty(project.Seal.AllowedFolders);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
    }

    [Fact]
    public async Task Replacing_the_selected_directory_cannot_redirect_the_draft_to_another_folder()
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        Directory.Move(folder, folder + "-moved");
        var replacement = Directory.CreateDirectory(Path.Combine(_fixture.Home, "replacement")).FullName;

        if (OperatingSystem.IsWindows())
        {
            Directory.Move(replacement, folder);
            Directory.SetCreationTimeUtc(folder, DateTime.UnixEpoch);
        }
        else
        {
            Directory.CreateSymbolicLink(folder, replacement);
        }

        await EnvPasting.SaveAsync(project, "PORT=8080");
        Assert.Equal(Strings.FolderLinkChanged, screen.Error);
        Assert.Empty(project.Seal.AllowedFolders);
        Assert.False(File.Exists(Path.Combine(folder, EnvReferenceFile.FileName)));
        Assert.False(File.Exists(Path.Combine(folder + "-moved", EnvReferenceFile.FileName)));
    }

    /// <summary>The link was allowed for the deleted project, and a name used again brings nothing that was allowed along.</summary>
    [Fact]
    public async Task A_deleted_projects_folder_link_is_not_the_next_ones_of_its_name()
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var original = await ChooseAsync(screen, folder);
        await EnvPasting.SaveAsync(original, "PORT=8080");
        screen.OpenCommand.Execute("acme-api");
        Assert.Equal(WriteOutcome.Saved, _session.Write(vault => ProjectDeletion.Preview(vault, "billing-api").TryApply(vault, out _), changed => changed).Outcome);
        screen.Reload();
        screen.BeginAddCommand.Execute(null);

        var again = await ChooseAsync(screen, folder);

        Assert.False(again.Setup.AlreadyLinked);
        Assert.Equal(Strings.FolderLinkExists, screen.Error);
    }

    [Fact]
    public async Task Selecting_an_existing_verified_link_keeps_its_mode_and_file_when_the_draft_reuses_the_name()
    {
        var folder = FolderWithFile();
        var path = Path.Combine(folder, EnvReferenceFile.FileName);
        using var screen = Adding();
        var original = await ChooseAsync(screen, folder);
        await original.Setup.Link!.ToggleLoadingCommand.ExecuteAsync(null);
        await EnvPasting.SaveAsync(original, "PORT=8080");
        var before = File.ReadAllBytes(path);
        screen.OpenCommand.Execute("acme-api");
        Empty("billing-api");
        screen.Reload();
        screen.BeginAddCommand.Execute(null);
        var again = await ChooseAsync(screen, folder);
        Assert.True(again.Setup.AlreadyLinked, screen.Error);
        Assert.False(again.Setup.IsPending);
        Assert.True(again.Setup.Link!.AutomaticLoading);
        Assert.Equal(before, File.ReadAllBytes(path));

        File.Delete(path);
        await again.Setup.ChooseCommand.ExecuteAsync(null);
        Assert.Equal(Strings.FolderLinkExists, screen.Error);
        Assert.False(again.Setup.IsPending);
        await EnvPasting.SaveAsync(again, "PORT=8080");
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_a_verified_reference_before_cleanup_keeps_the_source_and_reports_each_completed_step(bool late)
    {
        var source = FolderWithFile();
        Directory.CreateDirectory(Path.Combine(source, ".git"));
        var file = Path.Combine(source, EnvReferenceFile.FileName);
        var git = new NoMatches();
        using var screen = new EnvSetsViewModel(_session, _countdown, _picker, connections: new() { FolderGit = git });
        screen.BeginAddCommand.Press();
        var original = await ChooseAsync(screen, source);
        await EnvPasting.SaveAsync(original, "PORT=8080");
        screen.OpenCommand.Execute("acme-api");
        Empty("billing-api");
        screen.Reload();
        screen.BeginAddCommand.Press();
        var picked = Directory.CreateDirectory(Path.Combine(_fixture.Home, "picked")).FullName;
        var project = await ChooseAsync(screen, picked);
        var plain = Path.Combine(source, ".env");
        project.Folder.ReviewFile(plain);
        Assert.Contains(Strings.MoveKeepsReferences, project.Folder.MoveNotes);
        Assert.True(project.Folder.CanConvert);
        if (late)
        {
            git.BeforeQuery = () => File.Delete(file);
        }
        else
        {
            File.Delete(file);
        }

        await project.Folder.ConfirmMoveCommand.ExecuteAsync(null);
        Assert.Equal("PORT=8080\n", File.ReadAllText(plain));
        Assert.False(File.Exists(file));
        Assert.Equal(late, File.Exists(Path.Combine(picked, EnvReferenceFile.FileName)));
        Assert.Equal(!late, project.Setup.IsPending);
        Assert.Contains(EnvReferenceFile.FileName, screen.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Saved .env.keypaste", screen.Error, StringComparison.Ordinal);
        Assert.Null(screen.Notice);
        if (late)
        {
            Assert.Contains(project.Variables, variable => variable.Key == "PORT");
            Assert.Contains(UseText.FolderLinkStatus(ProjectFolderViewModel.ShownPath(PathIdentity.Canonical(source)), false), screen.Error, StringComparison.Ordinal);
            Assert.Contains(UseText.FolderLinkStatus(ProjectFolderViewModel.ShownPath(PathIdentity.Canonical(picked)), true), screen.Error, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(project.Variables);
            Assert.DoesNotContain("is linked on this computer", screen.Error, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("dev")]
    [InlineData("qa")]
    public async Task A_failed_link_after_Hide_offers_Choose_again_without_redirecting_the_link(string stage)
    {
        var folder = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        project.Setup.HideCommand.Execute(null);
        project.SelectedProfile = stage;
        Directory.Move(folder, folder + "-renamed");
        await EnvPasting.SaveAsync(project, "PORT=8080");
        Assert.Equal(Strings.FolderLinkChanged, screen.Error);
        Assert.Empty(project.Seal.AllowedFolders);
        Assert.True(project.ShowsSetup && project.Setup.ChooseCommand.CanExecute(null), screen.Error);
        Assert.Equal(stage, project.SelectedProfile);
        Assert.False(File.Exists(Path.Combine(folder + "-renamed", EnvReferenceFile.FileName)));

        _picker.DotEnvFolder = null;
        await project.Setup.ChooseCommand.ExecuteAsync(null);
        Assert.Empty(project.Seal.AllowedFolders);
        _picker.DotEnvFolder = folder + "-renamed";
        await project.Setup.ChooseCommand.ExecuteAsync(null);
        Assert.Null(screen.Error);
        var linked = Assert.Single(project.Seal.AllowedFolders);
        Assert.Equal(PathIdentity.Canonical(_picker.DotEnvFolder), linked.Folder);
        Assert.False(linked.AutomaticLoading);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_file_selected_while_the_first_import_is_queued_keeps_its_own_review(bool convert)
    {
        var folder = FolderWithFile();
        var first = Path.Combine(folder, ".env");
        var second = Path.Combine(folder, ".env.local");
        File.WriteAllText(second, "CURRENT_PORT=8001\n");
        using var screen = Adding();
        var project = await ChooseAsync(screen, folder);
        var review = project.Folder;
        review.ReviewFolder(folder, [first, second]);
        using var release = new ManualResetEventSlim();
        var queued = _session.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        var move = (convert ? review.ConfirmMoveCommand : review.ImportKeepCommand).ExecuteAsync(null);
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
        Assert.Empty(project.Seal.AllowedFolders);
        Assert.Null(screen.Error);
        Assert.True(review.ImportKeepCommand.CanExecute(null));
        Assert.True(review.ConfirmMoveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Removing_a_folder_after_it_moves_only_removes_the_selected_permission()
    {
        var first = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, first);
        await EnvPasting.SaveAsync(project, "PORT=8080");
        var second = Directory.CreateDirectory(Path.Combine(_fixture.Home, "another")).FullName;
        _picker.DotEnvFolder = second;
        await project.Setup.ChooseCommand.ExecuteAsync(null);
        Assert.Equal(2, project.Seal.AllowedFolders.Count);
        var row = Assert.Single(project.Seal.AllowedFolders, candidate => candidate.Folder == PathIdentity.Canonical(first));
        var untouched = PathIdentity.Canonical(second);
        Directory.Move(first, first + "-old");
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(first, second);
        }

        row.RemoveCommand.Execute(null);

        Assert.Null(screen.Error);
        Assert.Equal(untouched, Assert.Single(project.Seal.AllowedFolders).Folder);
        using var read = _session.Read();
        var kept = Assert.Single(_session.FoldersOf(read.Vault!)!.All());
        Assert.Equal(untouched, kept.Folder);
        Assert.False(kept.AutomaticLoading);
        Assert.NotEqual(row.Folder, kept.Folder);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task An_unwritable_settings_folder_preserves_both_switches_and_the_previous_list()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a read-only folder needs Unix file modes");

        var first = FolderWithFile();
        using var screen = Adding();
        var project = await ChooseAsync(screen, first);
        await EnvPasting.SaveAsync(project, "PORT=8080");
        var second = Directory.CreateDirectory(Path.Combine(_fixture.Home, "another")).FullName;
        _picker.DotEnvFolder = second;
        await project.Setup.ChooseCommand.ExecuteAsync(null);
        var row = Assert.Single(project.Seal.AllowedFolders, candidate => candidate.Folder == PathIdentity.Canonical(first));
        var folders = _session.FoldersOf(_session.Unlocked!)!;
        var directory = Path.GetDirectoryName(folders.Path)!;
        Assert.StartsWith(PathIdentity.Canonical(_fixture.Home) + Path.DirectorySeparatorChar, PathIdentity.Canonical(directory), PathIdentity.Comparison);
        Assert.False(folders.Of(second)!.AutomaticLoading);
        var before = File.ReadAllBytes(folders.Path);
        var mode = File.GetUnixFileMode(directory);
        try
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            await row.ToggleLoadingCommand.ExecuteAsync(null);
        }
        finally
        {
            File.SetUnixFileMode(directory, mode);
        }

        Assert.NotNull(screen.Error);
        Assert.Equal(before, File.ReadAllBytes(folders.Path));
        Assert.False(folders.Of(first)!.AutomaticLoading);
        Assert.False(folders.Of(second)!.AutomaticLoading);
        Assert.Null(folders.Ignored);
        Assert.False(row.AutomaticLoading);
        Assert.Equal(2, project.Seal.AllowedFolders.Count);
        Assert.All(project.Seal.AllowedFolders, link => Assert.False(link.AutomaticLoading));
    }

    /// <summary>Takes the project's keys away without deleting it, so a new project of the name is the same one.</summary>
    private void Empty(string project)
    {
        var emptied = _session.Write(
            vault => ProjectCatalog.Read(vault).Find(project)!.Environments.SelectMany(stage => stage.Items).ToList().TrueForAll(item => vault.RemoveEntry(item) == DeletionOutcome.Recycled),
            changed => changed);
        Assert.Equal(WriteOutcome.Saved, emptied.Outcome);
    }

    private string FolderWithFile()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_fixture.Home, "billing-api")).FullName;
        File.WriteAllText(Path.Combine(folder, ".env"), "PORT=8080\n");
        return folder;
    }

    private sealed class NoMatches : IProcessRunner
    {
        internal Action? BeforeQuery { get; set; }

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, System.Text.Encoding stdinEncoding, TimeSpan timeout)
        {
            BeforeQuery?.Invoke();
            return new(true, 1, string.Empty, string.Empty);
        }
    }
}
