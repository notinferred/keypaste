using Avalonia.Controls;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>The app's own screens over a real <c>.env</c> in a folder: what they say is what is on the disk, never earlier and never kinder.</summary>
[Trait("Level", "UI")]
public sealed class EnvFilesOnScreenTests : IDisposable
{
    private readonly string _place = Directory.CreateTempSubdirectory("keypaste-env-screens-").FullName;
    private readonly FakeVaultFilePicker _picker = new();

    public EnvFilesOnScreenTests()
    {
        Directory.CreateDirectory(Folder);
        _picker.DotEnvFolder = Folder;
    }

    private string Folder => Path.Combine(_place, "shop");

    private string EnvPath => Path.Combine(Folder, ".env");

    public void Dispose()
    {
        if (File.Exists(EnvPath))
        {
            File.SetAttributes(EnvPath, FileAttributes.Normal);
        }

        Directory.Delete(_place, recursive: true);
    }

    [Fact]
    public Task An_imported_file_follows_each_change_and_swap_until_its_folder_is_unlinked() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        File.WriteAllText(EnvPath, "# mine\nPORT=8080\nAPI_KEY=typed-dev\nNEW=whole # with this\n");

        Wait(project.CheckFileAsync(Folder));
        project.Import!.Lines.Single(line => line.Name == "NEW").Cut!.Switch.Execute(null);
        Wait(project.Import.ImportCommand.ExecuteAsync(null));

        Assert.Equal(Strings.KeypasteKeepsEnvUpToDate, shell.Shell.Toasts.Shown[^1].Details);
        Assert.StartsWith("# mine\nPORT=8080\nAPI_KEY=typed-dev\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Assert.DoesNotContain("NEW=whole #", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Assert.Contains("whole # with this", File.ReadAllText(EnvPath), StringComparison.Ordinal);

        Assert.True(Wait(project.SaveAsync("dev", "PORT", "9090")));
        Assert.Contains("PORT=9090\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Assert.Equal($"{Strings.EnvUpdated} {Strings.RestartYourApp}", shell.Shell.Toasts.Shown[^1].Details);

        project.ShowPage(ProjectPage.Here);
        Row(project).Choices.Single(choice => choice.Name == "prod").Choose.Execute(null);
        Until(() => Row(project).Environment == "prod" && Row(project).IsUpToDate);
        Assert.Contains("API_KEY=made-up-prod\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Assert.DoesNotContain("typed-dev", File.ReadAllText(EnvPath), StringComparison.Ordinal);

        Row(project).Unlink.Execute(null);
        Wait(Assert.IsType<StopFileViewModel>(project.Files.Question).Leave.ExecuteAsync(null));
        Assert.Empty(project.Files.Rows);
        var left = File.ReadAllText(EnvPath);
        Assert.True(Wait(project.SaveAsync("prod", "API_KEY", "after-unlinking")));
        Assert.Equal(left, File.ReadAllText(EnvPath));
        Assert.Null(shell.Shell.Toasts.Shown[^1].Details);
    });

    [Fact]
    public Task A_refused_line_says_why_before_anything_is_pressed_and_corrected_in_the_file_the_rest_is_taken() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Keep(project);
        var kept = File.ReadAllText(EnvPath);
        File.WriteAllText(EnvPath, kept.Replace("PORT=8080", "PORT=9090", StringComparison.Ordinal) + "LINKED={PASSWORD}\n");
        Look(shell);
        Until(() => Row(project).State == Strings.ChangedByHand);

        Row(project).Act!.Execute(null);
        Until(() => project.Files.Question is HandEditsViewModel);
        shell.Settle();
        var asked = (HandEditsViewModel)project.Files.Question!;
        Assert.Equal([("LINKED", true), ("PORT", false)], asked.Rows.OrderBy(row => row.Name, StringComparer.Ordinal).Select(row => (row.Name, row.IsRefused)));
        Assert.False(shell.Named<Button>("TakeTheirs").IsEffectivelyEnabled);
        Assert.Equal(Strings.CorrectThenTake, shell.Named<TextBlock>("WhyNotTaken").Text);
        Assert.True(shell.Named<Button>("PutOursBack").IsEffectivelyEnabled);
        Assert.Contains(ShownText.Runs(shell.Window), run => run == Strings.PutBackReplacesAll);

        File.WriteAllText(EnvPath, kept.Replace("PORT=8080", "PORT=9090", StringComparison.Ordinal));
        Look(shell);
        Until(() => asked.CanTake);
        shell.Settle();
        Assert.False(shell.Named<TextBlock>("WhyNotTaken").IsVisible);
        Wait(asked.Take.ExecuteAsync(null));

        Assert.Null(project.Files.Question);
        Assert.True(Row(project).IsUpToDate);
        Assert.Equal("9090", project.Table.ReadSaved(project.Table.SavedCell("PORT", "dev")!));
    });

    [Fact]
    public Task A_file_that_cannot_be_read_says_why_and_can_only_be_put_back() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Keep(project);
        var kept = File.ReadAllText(EnvPath);
        File.WriteAllText(EnvPath, kept + "BROKEN=\"made-up\n");
        Look(shell);
        Until(() => Row(project).State == Strings.CantReadIt);

        Row(project).Act!.Execute(null);
        Until(() => project.Files.Question is HandEditsViewModel);
        var asked = (HandEditsViewModel)project.Files.Question!;
        Assert.False(asked.CanTake);
        Assert.Contains(Strings.CorrectOrPutBack, asked.Stands, StringComparison.Ordinal);
        Wait(asked.PutBack.ExecuteAsync(null));

        Assert.True(Row(project).IsUpToDate);
        Assert.DoesNotContain("BROKEN", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    });

    [Fact]
    public Task A_lock_on_the_way_leaves_one_whole_environment_and_says_nothing_more() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Keep(project);
        var said = shell.Shell.Toasts.Shown;
        var dev = File.ReadAllText(EnvPath);

        var swapping = project.Files.HoldAsync(project.Files.Folders[0], "prod");
        shell.Session.Lock(VaultLockReason.Manual);
        Wait(swapping);
        Wait(shell.Session.LockFinished);

        var held = File.ReadAllText(EnvPath);
        Assert.True(held == dev || (held.Contains("made-up-prod", StringComparison.Ordinal) && !held.Contains("made-up-dev", StringComparison.Ordinal)), "the file holds a mix");
        Assert.True(held != dev || !said.Any(toast => toast.Message == UseText.EnvNowHolds("prod")), "the swap was said and the file still holds dev");
    });

    [Fact]
    public Task A_save_the_file_could_not_follow_says_so_and_so_does_its_folder_until_it_can() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Keep(project);
        var before = File.ReadAllText(EnvPath);
        File.SetAttributes(EnvPath, FileAttributes.ReadOnly);

        Assert.True(Wait(project.SaveAsync("dev", "PORT", "9090")));

        Assert.Equal(before, File.ReadAllText(EnvPath));
        var said = shell.Shell.Toasts.Shown[^1];
        Assert.True(said.IsWarning);
        Assert.Equal(UseText.EnvWasntUpdatedIn("shop", Strings.CantWriteIt), said.Details);
        var row = Row(project);
        Assert.Equal((Strings.CantWriteIt, true, false), (row.State, row.NeedsYou, row.IsUpToDate));
        Assert.Contains(row.Notes, note => note.Text == "The file is read-only.");

        File.SetAttributes(EnvPath, FileAttributes.Normal);
        row.Act!.Execute(null);
        Until(() => Row(project).IsUpToDate);
        Assert.Contains("PORT=9090\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    });

    [Fact]
    public Task A_folder_with_a_file_of_its_own_goes_through_the_import_check_first() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        File.WriteAllText(EnvPath, "PORT=1\nMINE=made-up\n");
        project.ShowPage(ProjectPage.Here);
        Wait(project.Files.LinkCommand.ExecuteAsync(null));
        Assert.Equal((Strings.EnvIsntKept, false), (Row(project).State, Row(project).IsUpToDate));

        Wait(((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)Assert.IsType<KeepFileViewModel>(project.Files.Question).Keep).ExecuteAsync(null));

        Assert.Equal("PORT=1\nMINE=made-up\n", File.ReadAllText(EnvPath));
        Assert.Equal(["dev"], project.Import!.Environments);
        Wait(project.Import.ImportCommand.ExecuteAsync(null));
        Assert.True(Row(project).IsUpToDate);
        Assert.Equal("made-up", project.Table.ReadSaved(project.Table.SavedCell("MINE", "dev")!));
    });

    [Fact]
    public Task An_imported_file_changed_since_stays_and_one_that_did_not_goes() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        File.WriteAllText(EnvPath, "LATER=x\n");
        Wait(project.CheckFileAsync(Folder));
        project.Import!.RemovesFile = true;
        File.AppendAllText(EnvPath, "WRITTEN_SINCE=y\n");
        Wait(project.Import.ImportCommand.ExecuteAsync(null));

        Assert.True(File.Exists(EnvPath));
        Assert.Equal(Strings.EnvChangedSoItStays, ((EnvSetsViewModel)shell.Shell.Content!).Error);
        Assert.Empty(project.Files.Rows);

        Wait(project.CheckFileAsync(Folder));
        project.Import!.RemovesFile = true;
        Wait(project.Import.ImportCommand.ExecuteAsync(null));
        Assert.False(File.Exists(EnvPath));
        Assert.Equal(Strings.EnvIsntKept, Row(project).State);
    });

    [Fact]
    public Task What_the_file_leaves_out_is_asked_once_and_then_said_in_its_line() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Assert.True(Wait(project.SaveAsync("dev", "ODD", "it's \"both\" \\")));
        File.WriteAllText(Path.Combine(Folder, ".env.local"), "PORT=1\n");
        project.ShowPage(ProjectPage.Here);
        Wait(project.Files.LinkCommand.ExecuteAsync(null));
        Wait(((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)Assert.IsType<KeepFileViewModel>(project.Files.Question).Keep).ExecuteAsync(null));

        var asked = Assert.IsType<AskAboutFileViewModel>(project.Files.Question);
        Assert.Contains("ODD", asked.Lines[0].Text, StringComparison.Ordinal);
        Assert.Equal(Strings.SomeKeysLeftOut, Row(project).State);
        Wait(asked.Answers.Single(answer => answer.Words == Strings.LeaveThemOut).Give.ExecuteAsync(null));

        Assert.True(Row(project).IsUpToDate);
        Assert.Contains(Row(project).Notes, note => note.Text.StartsWith("ODD is left out:", StringComparison.Ordinal));
        Assert.Contains(Row(project).Notes, note => note.Text == UseText.OverridesEnv(".env.local", "PORT"));
        Assert.True(Wait(project.SaveAsync("dev", "PORT", "9090")));
        Assert.False(project.Files.IsAsking);
        Assert.Contains("PORT=9090\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    });

    [Fact]
    public Task What_reads_the_file_is_asked_once_and_nothing_is_written_for_it_before() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        File.WriteAllText(Path.Combine(Folder, "package.json"), """{"devDependencies":{"vite":"8.4.6"}}""");
        Assert.True(Wait(project.SaveAsync("dev", "PRICE", "a$bc")));
        project.ShowPage(ProjectPage.Here);
        Wait(project.Files.LinkCommand.ExecuteAsync(null));
        Wait(((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)Assert.IsType<KeepFileViewModel>(project.Files.Question).Keep).ExecuteAsync(null));

        var asked = Assert.IsType<AskAboutFileViewModel>(project.Files.Question);
        Assert.StartsWith("Vite", Assert.Single(asked.Readers, reader => reader.IsChosen).Name, StringComparison.Ordinal);
        Assert.DoesNotContain("PRICE", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Wait(asked.Answers[^1].Give.ExecuteAsync(null));

        Assert.True(Row(project).IsUpToDate);
        Assert.Contains("PRICE=", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Assert.True(Wait(project.SaveAsync("dev", "OTHER", "d$ef")));
        Assert.Contains("OTHER=", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Assert.False(project.Files.IsAsking);
    });

    [Fact]
    public Task Git_is_told_to_ignore_the_file_first_and_a_file_it_saves_anyway_waits_for_the_person() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        using var repository = new GitFolder().Init();
        _picker.DotEnvFolder = repository.Path_;
        Keep(project);
        Assert.Contains(".env", File.ReadAllText(repository.File_(".gitignore")), StringComparison.Ordinal);
        Assert.True(repository.Git("add", "-f", ".env").Succeeded);

        Assert.True(Wait(project.SaveAsync("dev", "PORT", "9090")));

        Assert.Equal(Strings.GitSavesIt, Row(project).State);
        Assert.Contains("PORT=8080\n", File.ReadAllText(repository.File_(".env")), StringComparison.Ordinal);
        Assert.True(shell.Shell.Toasts.Shown[^1].IsWarning);
        Row(project).Act!.Execute(null);
        Wait(Assert.IsType<AskAboutFileViewModel>(project.Files.Question).Answers.Single(answer => answer.Words == Strings.WriteItAnyway).Give.ExecuteAsync(null));
        Assert.True(Row(project).IsUpToDate);
        Assert.Contains("PORT=9090\n", File.ReadAllText(repository.File_(".env")), StringComparison.Ordinal);

        // The answer is saved in the vault, and the pass after a save asks git, which holds the folder on Windows while it runs.
        Wait(project.Files.UpdateAsync([]));
    });

    [Fact]
    public Task A_folder_that_moved_is_found_again_with_its_file_kept() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Keep(project);
        var moved = Path.Combine(_place, "moved");
        Directory.Move(Folder, moved);
        Look(shell);
        Until(() => Row(project).State == Strings.FolderNotFound);
        _picker.DotEnvFolder = moved;

        Row(project).Act!.Execute(null);

        Until(() => Row(project).IsUpToDate);
        Assert.True(Wait(project.SaveAsync("dev", "PORT", "9090")));
        Assert.Contains("PORT=9090\n", File.ReadAllText(Path.Combine(moved, ".env")), StringComparison.Ordinal);
    });

    [Fact]
    public Task A_private_key_is_told_until_the_page_is_left_and_then_no_more() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project, vault =>
        {
            Assert.True(ProjectTag.TryFor("shop", "dev", out var tag, out _));
            vault.CreateVariableItem(new EntryName(EnvConvention.GroupPath("shop"), "SIGNING_KEY"), tag, new FieldWrite("SIGNING_KEY", "made-up-key", Protect: true, FieldType.PrivateKey));
        });
        Keep(project);
        Assert.Contains(Row(project).Notes, note => note.Text == UseText.PrivateKeyInIt("SIGNING_KEY"));

        project.ShowPage(ProjectPage.Values);
        Until(() => Row(project).Notes.Count == 0);
    });

    [Fact]
    public Task A_new_project_is_in_the_vault_before_its_folder_is_linked() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);
        var projects = (EnvSetsViewModel)shell.Shell.Content!;
        projects.BeginAddCommand.Press();
        projects.NewProject = "fresh";
        projects.StartBlankCommand.Press();
        var fresh = projects.OpenProject!;

        fresh.ShowPage(ProjectPage.Here);
        Wait(fresh.Files.LinkCommand.ExecuteAsync(null));

        Assert.Equal("shop", ProjectFilesViewModel.NameOf(Assert.Single(fresh.Files.Folders).Path));
        Assert.Contains("fresh", projects.Projects);
        Assert.False(File.Exists(EnvPath));
    });

    private RenderedShell Open(out EnvProjectViewModel project, Action<Vault>? more = null)
    {
        var shell = new RenderedShell("keypaste-env-screens-", vault =>
        {
            ProjectVariables.Set(vault, "shop", "PORT", "8080");
            ProjectVariables.Set(vault, "shop", "API_KEY", "made-up-dev");
            ProjectVariables.Set(vault, "shop", "prod", "API_KEY", "made-up-prod");
            more?.Invoke(vault);
        }, secondVault: "Other", picker: _picker, keepsFiles: true);
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Press("shop");
        RenderedShell.Drain();
        project = projects.OpenProject!;
        return shell;
    }

    /// <summary>Links the folder and keeps its file, as its page does.</summary>
    private static void Keep(EnvProjectViewModel project)
    {
        project.ShowPage(ProjectPage.Here);
        Wait(project.Files.LinkCommand.ExecuteAsync(null));
        Wait(((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)Assert.IsType<KeepFileViewModel>(project.Files.Question).Keep).ExecuteAsync(null));
        Assert.Equal(Strings.UpToDate, Row(project).State);
    }

    private static ProjectFolderRow Row(EnvProjectViewModel project) => Assert.Single(project.Files.Rows);

    /// <summary>Lets the time pass after which the app looks at the files again.</summary>
    private static void Look(RenderedShell shell) => shell.SessionClock.Advance(EnvFileKeeper.Poll);

    private static void Until(Func<bool> holds) => Eventually.Holds(
        () =>
        {
            RenderedShell.Drain();
            return holds();
        },
        TimeSpan.FromSeconds(20),
        "the screen never said it");

    private static void Wait(Task done)
    {
        Until(() => done.IsCompleted);
        done.GetAwaiter().GetResult();
        RenderedShell.Drain();
    }

    private static T Wait<T>(Task<T> done)
    {
        Wait((Task)done);
        return done.GetAwaiter().GetResult();
    }
}
